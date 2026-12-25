using System.Net;
using System.Runtime.CompilerServices;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Transfer;

namespace S3Explorer.Core;

public sealed record ObjectEntry(string Key, bool IsFolder, long Size, DateTime? Modified, string StorageClass);
public sealed record ObjectPage(IReadOnlyList<ObjectEntry> Entries, string? NextToken);
public sealed record VersionEntry(string Key, string VersionId, bool IsLatest, bool IsDeleteMarker, long Size, DateTime? Modified, string ETag, string StorageClass, string Owner);
public sealed record GrantEntry(string Grantee, string Permission);

/// <summary>S3 operations for one account. Methods that only read never write to the server.</summary>
public sealed partial class S3Session
{
    private readonly AmazonS3Client _client;
    public Account Account { get; }

    private readonly Settings _settings;
    private readonly ConnectionFactory _connection;

    public S3Session(Account account, Settings? settings = null)
    {
        Account = account;
        _settings = settings ?? new Settings();
        _connection = new ConnectionFactory(_settings);
        var config = new AmazonS3Config
        {
            // Ceph RGW and older MinIO releases can reject the newer always-on checksums.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = _settings.VerifyDownloads ? ResponseChecksumValidation.WHEN_SUPPORTED : ResponseChecksumValidation.WHEN_REQUIRED,
            HttpClientFactory = _connection,
        };
        if (string.IsNullOrWhiteSpace(account.Endpoint))
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(account.Region);
        else
        {
            config.ServiceURL = account.Endpoint;
            config.AuthenticationRegion = account.Region;
            config.ForcePathStyle = account.PathStyle;
        }
        _client = new AmazonS3Client(new BasicAWSCredentials(account.AccessKey, account.SecretKey), config);
    }

    public async Task<IReadOnlyList<string>> ListBucketsAsync(CancellationToken ct = default)
    {
        var response = await _client.ListBucketsAsync(ct);
        return (response.Buckets ?? []).Select(b => b.BucketName).Union(Account.ExternalBuckets)
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<ObjectPage> ListAsync(string bucket, string prefix, string? token = null, CancellationToken ct = default)
    {
        var r = await _client.ListObjectsV2Async(new ListObjectsV2Request
            { BucketName = bucket, Prefix = prefix, Delimiter = "/", ContinuationToken = token, MaxKeys = Math.Clamp(_settings.PageSize, 1, 1000) }, ct);
        var entries = (r.CommonPrefixes ?? []).Select(p => new ObjectEntry(p, true, 0, null, ""))
            .Concat((r.S3Objects ?? []).Where(o => o.Key != prefix).Select(ToEntry)).ToList();
        return new ObjectPage(entries, r.IsTruncated == true ? r.NextContinuationToken : null);
    }

    /// <summary>Every object below a prefix, including folder markers.</summary>
    public async IAsyncEnumerable<ObjectEntry> ListRecursiveAsync(string bucket, string prefix, [EnumeratorCancellation] CancellationToken ct = default)
    {
        string? token = null;
        do
        {
            var r = await _client.ListObjectsV2Async(new ListObjectsV2Request
                { BucketName = bucket, Prefix = prefix, ContinuationToken = token }, ct);
            foreach (var o in r.S3Objects ?? []) yield return ToEntry(o);
            token = r.IsTruncated == true ? r.NextContinuationToken : null;
        } while (token is not null);
    }

    private static ObjectEntry ToEntry(S3Object o) =>
        new(o.Key, o.Key.EndsWith('/'), o.Size ?? 0, o.LastModified, o.StorageClass?.Value ?? "");

    /// <summary>Object Lock can only be chosen when a bucket is created.</summary>
    public Task CreateBucketAsync(string bucket, string region = "", bool objectLock = false, CancellationToken ct = default)
    {
        var request = new PutBucketRequest { BucketName = bucket };
        if (region != "") request.BucketRegionName = region;
        if (objectLock) request.ObjectLockEnabledForBucket = true;
        return _client.PutBucketAsync(request, ct);
    }

    /// <summary>The server refuses to delete a bucket that is not empty.</summary>
    public Task DeleteBucketAsync(string bucket, CancellationToken ct = default) =>
        _client.DeleteBucketAsync(new DeleteBucketRequest { BucketName = bucket }, ct);

    public Task CreateFolderAsync(string bucket, string key, CancellationToken ct = default) =>
        _client.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key.TrimEnd('/') + "/", ContentBody = "" }, ct);

    public Task DeleteAsync(string bucket, IEnumerable<string> keys, CancellationToken ct = default) =>
        DeleteObjectsAsync(bucket, keys.Distinct().Select(k => new KeyVersion { Key = k }).ToList(), ct);

    private async Task DeleteObjectsAsync(string bucket, List<KeyVersion> items, CancellationToken ct)
    {
        foreach (var batch in items.Chunk(1000))
        {
            try
            {
                await _client.DeleteObjectsAsync(new DeleteObjectsRequest { BucketName = bucket, Quiet = true, Objects = [.. batch] }, ct);
            }
            catch (AmazonS3Exception e) when (e is not DeleteObjectsException
                && (e.StatusCode == HttpStatusCode.NotImplemented || e.ErrorCode is "InvalidRequest" or "MissingContentMD5"))
            {
                // Some servers do not accept the checksum used for bulk deletes.
                await Parallel.ForEachAsync(batch, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
                    async (o, t) => await _client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = o.Key, VersionId = o.VersionId }, t));
            }
        }
    }

    public async Task<bool> ExistsAsync(string bucket, string key, CancellationToken ct = default)
    {
        try { await _client.GetObjectMetadataAsync(bucket, key, ct); return true; }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound) { return false; }
    }

    public Task<string> GetWebUrlAsync(string bucket, string key, TimeSpan lifetime) =>
        _client.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = bucket, Key = key, Expires = DateTime.UtcNow + lifetime,
            Protocol = Account.EndpointUri.Scheme == "http" ? Protocol.HTTP : Protocol.HTTPS,
        });

    public async Task UploadAsync(string bucket, string key, string file, IProgress<long> progress, CancellationToken ct, UploadDefaults? defaults = null)
    {
        defaults ??= new UploadDefaults();
        var partSize = Math.Clamp(defaults.PartSizeMb, 5, 5000) * 1024L * 1024;
        using var transfer = new TransferUtility(_client, new TransferUtilityConfig { MinSizeBeforePartUpload = defaults.Multipart ? partSize : long.MaxValue });
        var request = new TransferUtilityUploadRequest { BucketName = bucket, Key = key, FilePath = file, PartSize = partSize };
        defaults.ApplyTo(request, Account.Provider);
        request.UploadProgressEvent += (_, e) => progress.Report(e.TransferredBytes);
        await transfer.UploadAsync(request, ct);
    }

    /// <summary>Downloads to a temporary file first, so a failed download never damages an existing file.</summary>
    public async Task<string> DownloadAsync(string bucket, string key, string target, IProgress<long> progress, CancellationToken ct, string? versionId = null, ExistingFile existing = ExistingFile.KeepBoth)
    {
        if (existing == ExistingFile.Skip && File.Exists(target)) return target;
        var folder = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, $".{Guid.NewGuid():N}.part");
        try
        {
            using (var response = await _client.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key, VersionId = versionId, ChecksumMode = _settings.VerifyDownloads ? ChecksumMode.ENABLED : null }, ct))
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                if (_settings.CheckFreeSpace) CheckSpace(folder, response.ContentLength);
                var buffer = new byte[_settings.LimitDownloads ? 16 * 1024 : 128 * 1024];
                var watch = System.Diagnostics.Stopwatch.StartNew();
                long done = 0;
                int read;
                while ((read = await response.ResponseStream.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    progress.Report(done += read);
                    if (!_settings.LimitDownloads) continue;
                    var wait = done / (Math.Max(1, _settings.DownloadKbPerSecond) * 1.024) - watch.ElapsedMilliseconds;
                    if (wait > 5) await Task.Delay((int)Math.Min(wait, 5000), ct);
                }
                if (done != response.ContentLength)
                    throw new IOException($"Incomplete download: {done} of {response.ContentLength} bytes.");
            }
            if (existing != ExistingFile.Replace) return LocalPaths.MoveWithoutOverwrite(temp, target);
            File.Move(temp, target, overwrite: true);
            return target;
        }
        finally { File.Delete(temp); }
    }

    private static void CheckSpace(string folder, long needed)
    {
        long free;
        try { free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return; } // network folders cannot be checked
        if (free < needed) throw new InvalidOperationException($"Not enough free space: {Format.Bytes(needed)} needed, {Format.Bytes(free)} free.");
    }

    public async Task<IReadOnlyList<KeyValuePair<string, string>>> GetHeadersAsync(string bucket, string key, CancellationToken ct = default)
    {
        var r = await _client.GetObjectMetadataAsync(bucket, key, ct);
        return r.Headers.Keys.Select(k => KeyValuePair.Create(k, r.Headers[k]))
            .Concat(r.Metadata.Keys.Select(k => KeyValuePair.Create(k, r.Metadata[k])))
            .Append(KeyValuePair.Create("Content-Length", r.ContentLength.ToString()))
            .DistinctBy(p => p.Key, StringComparer.OrdinalIgnoreCase).OrderBy(p => p.Key).ToList();
    }

    public async Task<IReadOnlyList<KeyValuePair<string, string>>> GetTagsAsync(string bucket, string key, CancellationToken ct = default)
    {
        var r = await _client.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = key }, ct);
        return (r.Tagging ?? []).Select(t => KeyValuePair.Create(t.Key, t.Value)).ToList();
    }

    public async Task<IReadOnlyList<GrantEntry>> GetPermissionsAsync(string bucket, string key, CancellationToken ct = default)
    {
        var r = await _client.GetObjectAclAsync(new GetObjectAclRequest { BucketName = bucket, Key = key }, ct);
        return (r.Grants ?? []).Select(g => new GrantEntry(
            g.Grantee?.URI switch
            {
                null or "" => string.IsNullOrEmpty(g.Grantee?.CanonicalUser) || g.Grantee.CanonicalUser == r.Owner?.Id
                    ? "Owner" : g.Grantee.DisplayName ?? g.Grantee.CanonicalUser,
                var u when u.EndsWith("/AllUsers") => "All Users",
                var u when u.EndsWith("/AuthenticatedUsers") => "Any AWS Users",
                var u => u,
            }, g.Permission?.Value ?? "")).ToList();
    }

    /// <summary>Versions of one object, or of everything below a folder, up to the limit in Options.</summary>
    public async Task<(IReadOnlyList<VersionEntry> Versions, bool More)> GetVersionsAsync(string bucket, string key, CancellationToken ct = default)
    {
        var limit = Math.Max(1, _settings.MaxVersions);
        var versions = new List<VersionEntry>();
        string? nextKey = null, nextId = null;
        while (true)
        {
            var r = await _client.ListVersionsAsync(new ListVersionsRequest
                { BucketName = bucket, Prefix = key, MaxKeys = Math.Min(1000, limit - versions.Count), KeyMarker = nextKey, VersionIdMarker = nextId }, ct);
            var page = r.Versions ?? [];
            var wanted = page.Where(v => key == "" || key.EndsWith('/') || v.Key == key).ToList();
            versions.AddRange(wanted.Select(v => new VersionEntry(v.Key, v.VersionId, v.IsLatest == true, v.IsDeleteMarker == true, v.Size ?? 0,
                v.LastModified, v.ETag ?? "", v.StorageClass?.Value ?? "", v.Owner?.DisplayName ?? v.Owner?.Id ?? "")));
            // For a single object, its versions come first; anything else means they are complete.
            if (r.IsTruncated != true || wanted.Count < page.Count) return (versions, false);
            if (versions.Count >= limit) return (versions, true);
            (nextKey, nextId) = (r.NextKeyMarker, r.NextVersionIdMarker);
        }
    }

    /// <summary>Reads at most <paramref name="limit"/> bytes from the start of an object.</summary>
    public async Task<byte[]> ReadStartAsync(string bucket, string key, int limit, CancellationToken ct = default)
    {
        using var r = await _client.GetObjectAsync(bucket, key, ct);
        var buffer = new byte[(int)Math.Min(limit, r.ContentLength)];
        var read = await r.ResponseStream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        return buffer[..read];
    }

    /// <summary>A short explanation that separates missing features from real failures.</summary>
    public static string Describe(Exception e) => e switch
    {
        DeleteObjectsException { Response.DeleteErrors: { Count: > 0 } d } => $"{d.Count} items could not be deleted. The first is {d[0].Key}: {d[0].Message}",
        AmazonS3Exception { StatusCode: HttpStatusCode.NotImplemented } => "Not supported by this server.",
        BucketConfigException b => b.Message,
        AmazonS3Exception { StatusCode: HttpStatusCode.NotFound } s => $"Not found ({s.ErrorCode}).",
        AmazonS3Exception { StatusCode: HttpStatusCode.Forbidden } s => $"Access denied ({s.ErrorCode}).",
        _ => e.Message,
    };
}
