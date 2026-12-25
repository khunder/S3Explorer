using System.Security.Cryptography;
using S3Explorer.Core;
using S3Explorer.Plugin.Minio;
using Xunit;

namespace S3Explorer.Tests;

public class ServerTests
{
    private sealed class Ignore : IProgress<long> { public void Report(long value) { } }

    private static async Task<List<string>> KeysAsync(S3Session s, string bucket)
    {
        var keys = new List<string>();
        await foreach (var e in s.ListRecursiveAsync(bucket, "")) keys.Add(e.Key);
        return keys;
    }

    [ServerFact]
    public async Task Objects_round_trip_and_viewing_never_writes()
    {
        using var t = new TempFolder();
        var s = new S3Session(TestServer.Account);
        var bucket = TestServer.NewName();
        await s.CreateBucketAsync(bucket);
        try
        {
            Assert.Contains(bucket, await s.ListBucketsAsync());
            var data = RandomNumberGenerator.GetBytes(20 * 1024 * 1024); // large enough for a multipart upload
            await File.WriteAllBytesAsync(t.File("in.bin"), data);
            await s.UploadAsync(bucket, "folder/sub/in.bin", t.File("in.bin"), new Ignore(), default);

            var root = Assert.Single((await s.ListAsync(bucket, "")).Entries);
            Assert.True(root.IsFolder);
            Assert.Equal("folder/", root.Key);

            // The folder has no marker object. Reading its details may fail, but must not create one.
            await Record.ExceptionAsync(() => s.GetPermissionsAsync(bucket, "folder/"));
            await Record.ExceptionAsync(() => s.GetHeadersAsync(bucket, "folder/"));
            await Record.ExceptionAsync(() => s.GetTagsAsync(bucket, "folder/"));
            await s.GetVersionsAsync(bucket, "folder/");
            Assert.Equal(["folder/sub/in.bin"], await KeysAsync(s, bucket));

            Assert.NotEmpty(await s.GetPermissionsAsync(bucket, "folder/sub/in.bin"));
            Assert.Contains(await s.GetHeadersAsync(bucket, "folder/sub/in.bin"), h => h.Key == "Content-Length" && h.Value == data.Length.ToString());
            Assert.Equal(data[..1000], await s.ReadStartAsync(bucket, "folder/sub/in.bin", 1000));

            await s.DownloadAsync(bucket, "folder/sub/in.bin", t.File("out.bin"), new Ignore(), default);
            Assert.Equal(data, await File.ReadAllBytesAsync(t.File("out.bin")));
            Assert.Empty(Directory.GetFiles(t.Path, "*.part"));

            using var http = new HttpClient();
            Assert.Equal(data, await http.GetByteArrayAsync(await s.GetWebUrlAsync(bucket, "folder/sub/in.bin", TimeSpan.FromMinutes(5))));

            await s.CreateFolderAsync(bucket, "empty");
            Assert.Contains("empty/", await KeysAsync(s, bucket));
        }
        finally
        {
            await s.DeleteAsync(bucket, await KeysAsync(s, bucket));
            await s.DeleteBucketAsync(bucket);
        }
        Assert.DoesNotContain(bucket, await s.ListBucketsAsync());
    }

    [ServerFact]
    public async Task Minio_plugin_manages_users_and_access_keys()
    {
        var admin = new MinioAdminClient(TestServer.Connection);
        Assert.NotNull((await admin.GetInfoAsync())["mode"]);
        Assert.Contains("readwrite", await admin.GetPoliciesAsync());
        await admin.GetGroupsAsync();

        var user = TestServer.NewName();
        await admin.CreateUserAsync(user, "test-secret-" + user);
        try
        {
            await admin.AttachPolicyAsync(user, "readonly");
            await admin.SetUserEnabledAsync(user, false);
            var created = (await admin.GetUsersAsync()).Single(u => u.Name == user);
            Assert.Equal(("disabled", "readonly"), (created.Status, created.Policy));
        }
        finally { await admin.DeleteUserAsync(user); }
        Assert.DoesNotContain(await admin.GetUsersAsync(), u => u.Name == user);

        var key = await admin.CreateAccessKeyAsync("s3explorer test");
        try
        {
            var asKey = TestServer.Account;
            (asKey.AccessKey, asKey.SecretKey) = (key.Id, key.Secret);
            await new S3Session(asKey).ListBucketsAsync(); // the new key works
            await admin.SetAccessKeyEnabledAsync(key.Id, false);
            Assert.Equal("off", (await admin.GetAccessKeysAsync()).Single(k => k.Id == key.Id).Status);
        }
        finally { await admin.DeleteAccessKeyAsync(key.Id); }
        Assert.DoesNotContain(await admin.GetAccessKeysAsync(), k => k.Id == key.Id);
    }
}
