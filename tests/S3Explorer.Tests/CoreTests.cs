using System.Security.Cryptography;
using S3Explorer.Core;
using S3Explorer.Plugin.Minio;
using Xunit;

namespace S3Explorer.Tests;

public class CoreTests
{
    [Theory]
    [InlineData("a/b.txt")]
    [InlineData("../../evil.txt")]
    [InlineData("C:/windows/x")]
    [InlineData("..\\..\\evil.txt")]
    [InlineData("a/../../../b")]
    [InlineData("/etc/passwd")]
    [InlineData("nul.txt")]
    public void Keys_never_escape_the_download_folder(string key)
    {
        using var t = new TempFolder();
        var path = LocalPaths.ForKey(t.Path, key);
        Assert.StartsWith(t.Path + Path.DirectorySeparatorChar, path);
        Assert.DoesNotContain("..", Path.GetRelativePath(t.Path, path).Split(Path.DirectorySeparatorChar));
    }

    [Fact]
    public void Works_at_a_drive_root() => Assert.EndsWith("x.txt", LocalPaths.ForKey(Path.GetPathRoot(Path.GetTempPath())!, "x.txt"));

    [Fact]
    public void Existing_files_are_kept()
    {
        using var t = new TempFolder();
        File.WriteAllText(t.File("a.txt"), "old");
        File.WriteAllText(t.File("tmp"), "new");
        var result = LocalPaths.MoveWithoutOverwrite(t.File("tmp"), t.File("a.txt"));
        Assert.Equal("old", File.ReadAllText(t.File("a.txt")));
        Assert.Equal("a (1).txt", Path.GetFileName(result));
    }

    [Fact]
    public void Secrets_are_not_stored_in_plain_text()
    {
        using var t = new TempFolder();
        new AccountStore(t.Path).Save([new Account { Name = "a", AccessKey = "id", SecretKey = "very-secret-value" }]);
        Assert.DoesNotContain("very-secret-value", File.ReadAllText(t.File("accounts.json")));
        Assert.Equal(OperatingSystem.IsWindows() ? "very-secret-value" : "", new AccountStore(t.Path).Load().Single().SecretKey);
    }

    [Theory]
    [InlineData("""{"Statement":[{"Effect":"Allow","Principal":"*"}]}""", true)]
    [InlineData("""{"Statement":{"Effect":"Allow","Principal":{"AWS":["*"]}}}""", true)]
    [InlineData("""{"Statement":[{"Effect":"Deny","Principal":"*"}]}""", false)]
    [InlineData("""{"Statement":[{"Effect":"Allow","Principal":{"AWS":"arn:aws:iam::1:root"},"Action":"*"}]}""", false)]
    public void Public_policies_are_recognised(string policy, bool expected) => Assert.Equal(expected, App.MainWindow.AllowsEveryone(policy));

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(16384)]
    [InlineData(40000)]
    public void Admin_encryption_round_trips(int size)
    {
        var data = RandomNumberGenerator.GetBytes(size);
        Assert.Equal(data, AdminCrypto.Decrypt("secret", AdminCrypto.Encrypt("secret", data)));
    }

    [Fact]
    public void Tables_handle_quotes_and_separators()
    {
        var rows = PreviewText.Table("a;b\r\n\"x;1\";\"say \"\"hi\"\"\nthere\"\r\n3;4");
        Assert.Equal([["a", "b"], ["x;1", "say \"hi\"\nthere"], ["3", "4"]], rows);
    }

    [Fact]
    public void Text_is_formatted_only_when_valid()
    {
        Assert.Contains("\n", PreviewText.Pretty("{\"a\":[1,2]}"));
        Assert.Contains("<b>1</b>", PreviewText.Pretty("<a><b>1</b></a>"));
        Assert.Equal("{broken", PreviewText.Pretty("{broken"));
        const string dtd = "<!DOCTYPE a [<!ENTITY x \"y\">]><a>&x;</a>";
        Assert.Equal(dtd, PreviewText.Pretty(dtd));
        Assert.True(PreviewText.LooksBinary([1, 0, 2]));
        Assert.StartsWith("00000000  41 42", PreviewText.Hex([0x41, 0x42]));
    }

    [Fact]
    public void Upload_rules_match_bucket_and_mask()
    {
        var s = new Settings
        {
            HeaderRules = [new(true, "*", "*", "Cache-Control", "a"), new(true, "web*", "*.html", "Cache-Control", "b"), new(false, "*", "*", "Expires", "x")],
            StorageRules = [new(true, "web1", "old/*", "GLACIER", "")],
            RetentionRules = [new(true, "locked", "*", "GOVERNANCE", "7")],
        };
        Assert.Equal("b", s.For("web1", "x/index.html").Headers["Cache-Control"]);
        Assert.Equal("a", s.For("other", "x/index.html").Headers["Cache-Control"]);
        Assert.Single(s.For("web1", "a").Headers);
        Assert.Equal(("GLACIER", ""), (s.For("web1", "old/a").StorageClass, s.For("web1", "new/a").StorageClass));
        Assert.Equal(7, s.For("locked", "a").RetentionDays);
    }

    [Fact]
    public void Providers_decide_what_is_offered()
    {
        Assert.Equal(["aws", "minio", "ceph", "rustfs", "garage", "other"], Providers.All.Select(p => p.Id));
        Assert.All(Providers.All, p => Assert.Contains(p.Icon, App.Icons.Names));
        Assert.Empty(Providers.All.SelectMany(p => p.Features).Except(Providers.Features.Select(f => f.Id)));
        Assert.Equal("aws", new Account().Provider.Id);
        Assert.Equal("other", new Account { Endpoint = "http://x" }.Provider.Id);
        Assert.False(Providers.Get("garage").Has("versioning"));
        Assert.True(Providers.Get("ceph").Has("acl"));
        using var t = new TempFolder();
        try
        {
            File.WriteAllText(t.File("providers.json"), """[{ "id": "garage", "name": "My Garage", "icon": "p-garage", "features": ["versioning"] }, { "id": "mine", "name": "Mine" }]""");
            Providers.Load(t.Path);
            Assert.True(Providers.Get("garage").Has("versioning"));
            Assert.Equal("Mine", Providers.Get("mine").Name);

            // Saving changes only what was given, and forgets providers that are as shipped again.
            Providers.Save(t.Path, new Dictionary<string, string[]> { ["minio"] = ["acl"], ["mine"] = ["cors"] });
            Assert.Equal(["acl"], Providers.Get("minio").Features);
            Assert.Equal("127.0.0.1:9000", Providers.Get("minio").Endpoint);
            Assert.Equal(["cors"], Providers.Get("mine").Features);
            Assert.Equal("My Garage", Providers.Get("garage").Name);
            Providers.Save(t.Path, new Dictionary<string, string[]> { ["minio"] = [.. Providers.Default("minio")!.Features.Reverse()] });
            Assert.True(Providers.Get("minio").Has("policy"));
            Assert.DoesNotContain("minio", File.ReadAllText(t.File("providers.json")));

            File.WriteAllText(t.File("providers.json"), "broken");
            Assert.ThrowsAny<System.Text.Json.JsonException>(() => Providers.Save(t.Path, new Dictionary<string, string[]> { ["minio"] = [] }));
            Assert.Equal("broken", File.ReadAllText(t.File("providers.json")));
        }
        finally { Providers.Load(Path.Combine(t.Path, "none")); }
        Assert.False(Providers.Get("garage").Has("versioning"));
    }

    [Fact]
    public void Exclusion_filters_win()
    {
        var s = new Settings { Include = [new(true, "File name", "Wildcard", "*.txt")], Exclude = [new(true, "Folder name", "Equals", "tmp")] };
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        Assert.True(s.Uploads(Path.Combine(root, "a", "b.txt")));
        Assert.False(s.Uploads(Path.Combine(root, "a", "b.jpg")));
        Assert.False(s.Uploads(Path.Combine(root, "tmp", "b.txt")));
        Assert.True(new Settings().Uploads("anything"));
    }

    [Fact]
    public void Proxy_password_is_not_stored_in_plain_text()
    {
        var s = new Settings { ProxyPassword = "hunter2" };
        s.Protect();
        var json = System.Text.Json.JsonSerializer.Serialize(s);
        Assert.DoesNotContain("hunter2", json);
        var back = System.Text.Json.JsonSerializer.Deserialize<Settings>(json)!;
        back.Unprotect();
        if (OperatingSystem.IsWindows()) Assert.Equal("hunter2", back.ProxyPassword);
    }

    [Theory]
    [InlineData(2, true, TransferState.Completed, 3)]
    [InlineData(1, true, TransferState.Failed, 2)]
    [InlineData(5, false, TransferState.Failed, 1)]
    public async Task Only_temporary_errors_are_retried(int retries, bool temporary, TransferState expected, int attempts)
    {
        var (count, done) = (0, new TaskCompletionSource());
        var m = new TransferManager { Settings = new Settings { Retries = retries, RetryDelaySeconds = 0 } };
        m.Changed += i => { if (i.State is TransferState.Completed or TransferState.Failed) done.TrySetResult(); };
        var item = new TransferItem("x", 1, (_, _) => ++count < 3 ? throw (temporary ? new HttpRequestException("net") : new InvalidOperationException("no")) : Task.CompletedTask);
        m.Add([item]);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((expected, attempts), (item.State, count));
    }
}
