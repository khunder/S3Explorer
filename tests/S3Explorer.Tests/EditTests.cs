using Amazon.S3;
using S3Explorer.Core;
using Xunit;

namespace S3Explorer.Tests;

public class EditTests
{
    private sealed class Ignore : IProgress<long> { public void Report(long value) { } }

    private static async Task WithBucketAsync(Func<S3Session, string, TempFolder, Task> test)
    {
        using var t = new TempFolder();
        var s = new S3Session(TestServer.Account);
        var bucket = TestServer.NewName();
        await s.CreateBucketAsync(bucket);
        try { await test(s, bucket, t); }
        finally
        {
            foreach (var u in await s.ListPendingUploadsAsync(bucket)) await s.AbortUploadAsync(u);
            foreach (var v in (await s.GetVersionsAsync(bucket, "")).Versions) await s.DeleteVersionAsync(bucket, v.Key, v.VersionId);
            await foreach (var e in s.ListRecursiveAsync(bucket, "")) await s.DeleteAsync(bucket, [e.Key]);
            await s.DeleteBucketAsync(bucket);
        }
    }

    private static async Task PutAsync(S3Session s, string bucket, string key, string text, TempFolder t, UploadDefaults? d = null)
    {
        await File.WriteAllTextAsync(t.File("in"), text);
        await s.UploadAsync(bucket, key, t.File("in"), new Ignore(), default, d);
    }

    private static async Task<string> TextAsync(S3Session s, string bucket, string key) => System.Text.Encoding.UTF8.GetString(await s.ReadStartAsync(bucket, key, 1000));

    [ServerFact]
    public async Task A_bucket_is_deleted_with_everything_in_it()
    {
        using var t = new TempFolder();
        var s = new S3Session(TestServer.Account);
        var bucket = TestServer.NewName();
        await s.CreateBucketAsync(bucket, "", true); // Object Lock also turns on versioning
        Assert.True((await s.GetContentsAsync(bucket)).IsEmpty);
        await PutAsync(s, bucket, "a.txt", "one", t);
        await PutAsync(s, bucket, "a.txt", "three", t);
        await PutAsync(s, bucket, "gone é+.txt", "x", t);
        await s.DeleteAsync(bucket, ["gone é+.txt"]);
        Assert.Equal(new BucketContents(1, 5, 2, 1, 0, false), await s.GetContentsAsync(bucket));

        // Protected files are never forced, and the bucket stays.
        await s.SetLegalHoldAsync(bucket, "a.txt", true);
        var e = await Assert.ThrowsAnyAsync<Exception>(() => s.DeleteBucketWithContentsAsync(bucket));
        Assert.Contains("a.txt", S3Session.Describe(e));
        Assert.True(await s.ExistsAsync(bucket, "a.txt"));
        await s.SetLegalHoldAsync(bucket, "a.txt", false);
        await s.DeleteBucketWithContentsAsync(bucket);
        Assert.DoesNotContain(bucket, await s.ListBucketsAsync());
    }

    [ServerFact]
    public async Task A_large_bucket_is_deleted_page_by_page()
    {
        using var t = new TempFolder();
        var s = new S3Session(TestServer.Account);
        var bucket = TestServer.NewName();
        await s.CreateBucketAsync(bucket);
        await Parallel.ForEachAsync(Enumerable.Range(0, 1050), new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (i, ct) => await s.CreateFolderAsync(bucket, $"f{i}", ct));
        Assert.Equal(1050, (await s.GetContentsAsync(bucket)).Files);
        var counted = await s.GetContentsAsync(bucket, 1000);
        Assert.Equal((1000, true), (counted.Files, counted.More));
        await s.DeleteBucketWithContentsAsync(bucket);
        Assert.DoesNotContain(bucket, await s.ListBucketsAsync());
    }

    [ServerFact]
    public Task Copy_move_headers_and_tags() => WithBucketAsync(async (s, bucket, t) =>
    {
        var defaults = new UploadDefaults { Headers = { ["Content-Type"] = "text/plain", ["Cache-Control"] = "max-age=5", ["x-amz-meta-owner"] = "me" }, Tags = { ["a"] = "1" } };
        await PutAsync(s, bucket, "a b/é+1.txt", "hello", t, defaults);
        async Task<Dictionary<string, string>> Headers(string key) => (await s.GetHeadersAsync(bucket, key)).ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase);

        await s.CopyAsync(bucket, "a b/é+1.txt", bucket, "copy.txt");
        var h = await Headers("copy.txt");
        Assert.Equal(("text/plain", "max-age=5", "me"), (h["Content-Type"], h["Cache-Control"], h["x-amz-meta-owner"]));
        Assert.Equal("1", Assert.Single(await s.GetTagsAsync(bucket, "copy.txt")).Value);

        await s.UpdateObjectAsync(bucket, "copy.txt", new Dictionary<string, string?> { ["Cache-Control"] = null, ["x-amz-meta-new"] = "x" });
        h = await Headers("copy.txt");
        Assert.Equal(("text/plain", "me", "x", false), (h["Content-Type"], h["x-amz-meta-owner"], h["x-amz-meta-new"], h.ContainsKey("Cache-Control")));
        Assert.Single(await s.GetTagsAsync(bucket, "copy.txt"));
        Assert.Equal("hello", await TextAsync(s, bucket, "copy.txt"));

        await s.UpdateTagsAsync(bucket, "copy.txt", new Dictionary<string, string?> { ["a"] = null, ["b"] = "2" });
        Assert.Equal("b", Assert.Single(await s.GetTagsAsync(bucket, "copy.txt")).Key);

        await s.MoveAsync(bucket, "copy.txt", bucket, "moved.txt");
        Assert.False(await s.ExistsAsync(bucket, "copy.txt"));
        Assert.Equal("hello", await TextAsync(s, bucket, "moved.txt"));

        // A failed copy must leave the source alone, and moving onto itself must not delete it.
        await Assert.ThrowsAnyAsync<Exception>(() => s.MoveAsync(bucket, "moved.txt", "no-such-bucket-" + bucket, "x"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.MoveAsync(bucket, "moved.txt", bucket, "moved.txt"));
        Assert.True(await s.ExistsAsync(bucket, "moved.txt"));
    });

    [ServerFact]
    public Task Bucket_configuration_round_trips() => WithBucketAsync(async (s, bucket, t) =>
    {
        foreach (var c in new[] { BucketConfig.Tags, BucketConfig.Lifecycle })
        {
            Assert.Null(await s.GetConfigAsync(bucket, c));
            await s.PutConfigAsync(bucket, c, c.Template);
            Assert.NotNull(await s.GetConfigAsync(bucket, c));
            await s.DeleteConfigAsync(bucket, c);
            Assert.Null(await s.GetConfigAsync(bucket, c));
        }
        await s.PutConfigAsync(bucket, BucketConfig.Policy, $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":["*"]},"Action":["s3:GetObject"],"Resource":["arn:aws:s3:::{{bucket}}/public/*"]}]}""");
        Assert.Contains("s3:GetObject", await s.GetConfigAsync(bucket, BucketConfig.Policy));
        await Assert.ThrowsAsync<FormatException>(() => s.PutConfigAsync(bucket, BucketConfig.Policy, "{ nope"));
        var error = await Assert.ThrowsAsync<BucketConfigException>(() => s.PutConfigAsync(bucket, BucketConfig.Website, BucketConfig.Website.Template));
        Assert.NotEmpty(error.Message);
        await Assert.ThrowsAsync<BucketConfigException>(() => s.PutConfigAsync("missing-" + bucket, BucketConfig.Tags, BucketConfig.Tags.Template));
    });

    [ServerFact]
    public Task Old_versions_can_be_restored_and_deleted() => WithBucketAsync(async (s, bucket, t) =>
    {
        await s.PutConfigAsync(bucket, BucketConfig.Versioning, BucketConfig.Versioning.Template.Replace("></", "><Status>Enabled</Status></"));
        await PutAsync(s, bucket, "f.txt", "one", t);
        await PutAsync(s, bucket, "f.txt", "two", t);
        var old = (await s.GetVersionsAsync(bucket, "f.txt")).Versions.Single(v => !v.IsLatest);
        await s.DownloadAsync(bucket, "f.txt", t.File("old.txt"), new Ignore(), default, old.VersionId);
        Assert.Equal("one", File.ReadAllText(t.File("old.txt")));
        await s.CopyAsync(bucket, "f.txt", bucket, "f.txt", versionId: old.VersionId);
        Assert.Equal("one", await TextAsync(s, bucket, "f.txt"));
        await s.DeleteVersionAsync(bucket, "f.txt", old.VersionId);
        Assert.Equal(2, (await s.GetVersionsAsync(bucket, "f.txt")).Versions.Count);
        Assert.Empty(await s.ListPendingUploadsAsync(bucket));
    });

    [ServerFact]
    public Task Checksums_limits_and_existing_files() => WithBucketAsync(async (plain, bucket, t) =>
    {
        var settings = new Settings { ChecksumUploads = true, VerifyDownloads = true, LimitDownloads = true, DownloadKbPerSecond = 100, PageSize = 10, MaxVersions = 1 };
        var s = new S3Session(TestServer.Account, settings);
        await PutAsync(s, bucket, "f", new string('x', 100 * 1024), t, settings.For(bucket, "f"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await s.DownloadAsync(bucket, "f", t.File("out"), new Ignore(), default);
        Assert.InRange(watch.ElapsedMilliseconds, 700, 10_000); // 100 KB at 100 KB/s
        Assert.Equal(100 * 1024, new FileInfo(t.File("out")).Length);

        File.WriteAllText(t.File("out"), "mine");
        Assert.Equal(t.File("out"), await s.DownloadAsync(bucket, "f", t.File("out"), new Ignore(), default, null, ExistingFile.Skip));
        Assert.Equal("mine", File.ReadAllText(t.File("out")));
        Assert.NotEqual(t.File("out"), await plain.DownloadAsync(bucket, "f", t.File("out"), new Ignore(), default));
        Assert.Equal("mine", File.ReadAllText(t.File("out")));
        await plain.DownloadAsync(bucket, "f", t.File("out"), new Ignore(), default, null, ExistingFile.Replace);
        Assert.Equal(100 * 1024, new FileInfo(t.File("out")).Length);

        await PutAsync(plain, bucket, "g", "g", t);
        var (versions, more) = await s.GetVersionsAsync(bucket, "");
        Assert.Equal((1, true), (versions.Count, more));
    });

    [ServerFact]
    public async Task Object_lock_can_be_chosen_for_a_new_bucket()
    {
        var s = new S3Session(TestServer.Account);
        var bucket = TestServer.NewName();
        await s.CreateBucketAsync(bucket, objectLock: true);
        try
        {
            Assert.Contains("Enabled", await s.GetConfigAsync(bucket, BucketConfig.ObjectLock));
            await s.PutConfigAsync(bucket, BucketConfig.ObjectLock, BucketConfig.ObjectLock.Template);
            Assert.Contains("GOVERNANCE", await s.GetConfigAsync(bucket, BucketConfig.ObjectLock));
        }
        finally { await s.DeleteBucketAsync(bucket); }
    }

    [ServerFact]
    public Task Copies_and_moves_between_accounts() => WithBucketAsync(async (s, bucket, t) =>
    {
        Assert.Equal("minio", (await Providers.DetectAsync(new Uri(TestServer.Endpoint), new Settings()))?.Id);
        Assert.Null(await Providers.DetectAsync(new Uri("http://127.0.0.1:1"), new Settings()));
        var other = new S3Session(TestServer.Second);
        await other.CreateBucketAsync(bucket);
        try
        {
            var text = new string('x', 6 * 1024 * 1024);
            await PutAsync(s, bucket, "a b/é.txt", text, t, new UploadDefaults { Headers = { ["Content-Type"] = "text/plain", ["x-amz-meta-owner"] = "me" }, Tags = { ["k"] = "v" } });
            await s.CopyToAsync(bucket, "a b/é.txt", other, bucket, "new/é.txt", false, new Ignore(), default);
            var h = (await other.GetHeadersAsync(bucket, "new/é.txt")).ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(("text/plain", "me", text.Length.ToString()), (h["Content-Type"], h["x-amz-meta-owner"], h["Content-Length"]));
            Assert.Equal("v", Assert.Single(await other.GetTagsAsync(bucket, "new/é.txt")).Value);
            Assert.True(await s.ExistsAsync(bucket, "a b/é.txt"));

            await s.CopyToAsync(bucket, "a b/é.txt", other, bucket, "moved.txt", true, new Ignore(), default);
            Assert.False(await s.ExistsAsync(bucket, "a b/é.txt"));
            Assert.True(await other.ExistsAsync(bucket, "moved.txt"));

            await s.CreateFolderAsync(bucket, "empty");
            await s.CopyToAsync(bucket, "empty/", other, bucket, "empty/", false, new Ignore(), default);
            Assert.True(await other.ExistsAsync(bucket, "empty/"));

            // A failed copy keeps the source.
            await PutAsync(s, bucket, "keep", "keep", t);
            await Assert.ThrowsAnyAsync<Exception>(() => s.CopyToAsync(bucket, "keep", other, "missing-" + bucket, "keep", true, new Ignore(), default));
            Assert.True(await s.ExistsAsync(bucket, "keep"));

            // Tags and storage classes that a provider lacks are left out instead of failing the upload.
            var garage = TestServer.Account;
            garage.Type = "garage";
            await PutAsync(new S3Session(garage), bucket, "plain", "x", t, new UploadDefaults { Tags = { ["k"] = "v" }, StorageClass = "NOPE" });
            Assert.Empty(await s.GetTagsAsync(bucket, "plain"));
        }
        finally
        {
            await foreach (var e in other.ListRecursiveAsync(bucket, "")) await other.DeleteAsync(bucket, [e.Key]);
            await other.DeleteBucketAsync(bucket);
        }
    });
}
