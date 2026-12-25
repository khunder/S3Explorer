using System.Net;
using System.Runtime.CompilerServices;
using Amazon.S3;
using Amazon.S3.Model;

namespace S3Explorer.Core;

/// <summary>What a bucket holds. More means that counting stopped at the limit.</summary>
public sealed record BucketContents(int Files, long Bytes, int OldVersions, int DeleteMarkers, int Uploads, bool More)
{
    public bool IsEmpty => Files + OldVersions + DeleteMarkers + Uploads == 0;
}

/// <summary>Emptying a bucket, which S3 requires before it can be deleted.</summary>
public sealed partial class S3Session
{
    /// <summary>Everything that keeps a bucket from being deleted, page by page, including old versions and delete markers.</summary>
    private async IAsyncEnumerable<List<VersionEntry>> PagesAsync(string bucket, [EnumeratorCancellation] CancellationToken ct)
    {
        string? key = null, id = null;
        while (true)
        {
            ListVersionsResponse r;
            try { r = await _client.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket, KeyMarker = key, VersionIdMarker = id }, ct); }
            catch (AmazonS3Exception e) when (key is null && e.StatusCode is HttpStatusCode.NotImplemented or HttpStatusCode.MethodNotAllowed) { break; }
            yield return (r.Versions ?? []).Select(v => new VersionEntry(v.Key, v.VersionId, v.IsLatest == true, v.IsDeleteMarker == true, v.Size ?? 0, v.LastModified, "", "", "")).ToList();
            if (r.IsTruncated != true) yield break;
            (key, id) = (r.NextKeyMarker, r.NextVersionIdMarker);
        }
        // Servers without versions, such as Garage.
        var page = new List<VersionEntry>();
        await foreach (var e in ListRecursiveAsync(bucket, "", ct))
        {
            page.Add(new VersionEntry(e.Key, "", true, false, e.Size, e.Modified, "", "", ""));
            if (page.Count < 1000) continue;
            yield return page;
            page = [];
        }
        yield return page;
    }

    public async Task<BucketContents> GetContentsAsync(string bucket, int limit = 10_000, CancellationToken ct = default)
    {
        var c = new BucketContents(0, 0, 0, 0, 0, false);
        await foreach (var page in PagesAsync(bucket, ct))
        {
            if (c.Files + c.OldVersions + c.DeleteMarkers >= limit) { c = c with { More = true }; break; }
            var files = page.Where(v => v is { IsLatest: true, IsDeleteMarker: false }).ToList();
            var markers = page.Count(v => v.IsDeleteMarker);
            c = c with { Files = c.Files + files.Count, Bytes = c.Bytes + files.Sum(f => f.Size), DeleteMarkers = c.DeleteMarkers + markers, OldVersions = c.OldVersions + page.Count - files.Count - markers };
        }
        return c with { Uploads = (await UploadsOrNoneAsync(bucket, ct)).Count };
    }

    private async Task<List<PendingUpload>> UploadsOrNoneAsync(string bucket, CancellationToken ct)
    {
        try { return await ListPendingUploadsAsync(bucket, ct); }
        catch (AmazonS3Exception) { return []; } // not every server lists them, and most delete them with the bucket
    }

    /// <summary>
    /// Deletes everything in the bucket for good, then the bucket. Files protected by Object Lock are not forced:
    /// the server refuses them, and the bucket stays. Progress is the number of items deleted.
    /// </summary>
    public async Task DeleteBucketWithContentsAsync(string bucket, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var done = 0;
        await foreach (var page in PagesAsync(bucket, ct))
        {
            if (page.Count == 0) continue;
            await DeleteObjectsAsync(bucket, page.Select(v => new KeyVersion { Key = v.Key, VersionId = v.VersionId is "" ? null : v.VersionId }).ToList(), ct);
            progress?.Report(done += page.Count);
        }
        foreach (var u in await UploadsOrNoneAsync(bucket, ct)) await AbortUploadAsync(u, ct);
        ct.ThrowIfCancellationRequested();
        await DeleteBucketAsync(bucket, ct);
    }
}
