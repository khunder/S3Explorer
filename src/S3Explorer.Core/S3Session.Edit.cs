using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Transfer;

namespace S3Explorer.Core;

/// <summary>Settings applied to every new upload.</summary>
public sealed class UploadDefaults
{
    public bool Multipart { get; set; } = true;
    public int PartSizeMb { get; set; } = 16;
    public string Checksum { get; set; } = "";
    public string Encryption { get; set; } = "";
    public string KmsKey { get; set; } = "";
    public string RetentionMode { get; set; } = "";
    public int RetentionDays { get; set; }
    public string StorageClass { get; set; } = "";
    public Dictionary<string, string> Headers { get; set; } = [];
    public Dictionary<string, string> Tags { get; set; } = [];

    /// <summary>Leaves out what the provider does not support, because it would refuse the upload.</summary>
    internal void ApplyTo(TransferUtilityUploadRequest request, Provider provider)
    {
        if (StorageClass != "" && provider.Has("storageClass")) request.StorageClass = S3StorageClass.FindValue(StorageClass);
        if (Checksum != "") request.ChecksumAlgorithm = Amazon.S3.ChecksumAlgorithm.FindValue(Checksum);
        if (Encryption != "" && provider.Has("encryption")) request.ServerSideEncryptionMethod = ServerSideEncryptionMethod.FindValue(Encryption);
        if (Encryption == "aws:kms" && provider.Has("encryption") && KmsKey != "") request.ServerSideEncryptionKeyManagementServiceKeyId = KmsKey;
        if (RetentionMode != "" && RetentionDays > 0 && provider.Has("objectLock"))
        {
            request.ObjectLockMode = ObjectLockMode.FindValue(RetentionMode);
            request.ObjectLockRetainUntilDate = DateTime.UtcNow.AddDays(RetentionDays);
        }
        foreach (var (name, value) in Headers) S3Session.SetHeader(request.Headers, request.Metadata, name, value);
        if (Tags.Count > 0 && provider.Has("tags")) request.TagSet = Tags.Select(t => new Tag { Key = t.Key, Value = t.Value }).ToList();
    }
}

public sealed record PendingUpload(string Bucket, string Key, string UploadId, DateTime? Started);

public sealed partial class S3Session
{
    /// <summary>The largest object S3 can copy in one request.</summary>
    private const long CopyLimit = 5L * 1024 * 1024 * 1024;
    private const string MetaPrefix = "x-amz-meta-";
    private static readonly string[] Editable = ["Content-Type", "Cache-Control", "Content-Disposition", "Content-Encoding", "Content-Language", "Expires"];

    public static bool IsEditableHeader(string name) =>
        Editable.Contains(name, StringComparer.OrdinalIgnoreCase) || name.StartsWith(MetaPrefix, StringComparison.OrdinalIgnoreCase);

    internal static void SetHeader(HeadersCollection headers, MetadataCollection metadata, string name, string value)
    {
        if (name.StartsWith(MetaPrefix, StringComparison.OrdinalIgnoreCase)) metadata[name] = value;
        else if (Editable.FirstOrDefault(e => e.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } known) headers[known] = value;
        else throw new ArgumentException($"{name} cannot be set. Use a standard content header or {MetaPrefix}name.");
    }

    public async Task CopyAsync(string bucket, string key, string targetBucket, string targetKey, CancellationToken ct = default, string? versionId = null)
    {
        var head = await _client.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = key, VersionId = versionId }, ct);
        CheckCopySize(key, head.ContentLength);
        await _client.CopyObjectAsync(new CopyObjectRequest
        {
            SourceBucket = bucket, SourceKey = key, SourceVersionId = versionId, DestinationBucket = targetBucket, DestinationKey = targetKey,
            StorageClass = head.StorageClass, ETagToMatch = head.ETag,
        }, ct);
    }

    /// <summary>Copies first, and deletes the source only when the copy succeeded.</summary>
    public async Task MoveAsync(string bucket, string key, string targetBucket, string targetKey, CancellationToken ct = default)
    {
        if (bucket == targetBucket && key == targetKey) throw new InvalidOperationException("The source and target are the same.");
        await CopyAsync(bucket, key, targetBucket, targetKey, ct);
        await _client.DeleteObjectAsync(bucket, key, ct);
    }

    private sealed class Part(IProgress<long> all, long start) : IProgress<long> { public void Report(long value) => all.Report(start + value / 2); }

    /// <summary>
    /// Copies an object to another account by way of a temporary file. Content headers, metadata and tags are kept;
    /// permissions, storage class and old versions are not. A move deletes the source only after checking the copy.
    /// </summary>
    public async Task CopyToAsync(string bucket, string key, S3Session target, string targetBucket, string targetKey, bool move, IProgress<long> progress, CancellationToken ct)
    {
        var head = await _client.GetObjectMetadataAsync(bucket, key, ct);
        if (key.EndsWith('/') && head.ContentLength == 0) await target.CreateFolderAsync(targetBucket, targetKey, ct);
        else
        {
            var s = target._settings;
            var upload = new UploadDefaults { Multipart = s.MultipartUploads, PartSizeMb = s.PartSizeMb, Checksum = s.ChecksumUploads ? s.ChecksumAlgorithm : "" };
            foreach (var name in head.Headers.Keys.Where(IsEditableHeader)) if (head.Headers[name] is { Length: > 0 } value) upload.Headers[name] = value;
            foreach (var name in head.Metadata.Keys) upload.Headers[name] = head.Metadata[name];
            if (Account.Provider.Has("tags") && target.Account.Provider.Has("tags"))
                upload.Tags = (await GetTagsAsync(bucket, key, ct)).ToDictionary(t => t.Key, t => t.Value);
            var temp = Path.Combine(Path.GetTempPath(), $"s3explorer-{Guid.NewGuid():N}");
            try
            {
                await DownloadAsync(bucket, key, temp, new Part(progress, 0), ct, null, ExistingFile.Replace);
                await target.UploadAsync(targetBucket, targetKey, temp, new Part(progress, head.ContentLength / 2), ct, upload);
            }
            finally { File.Delete(temp); }
        }
        if (!move) return;
        var copy = await target._client.GetObjectMetadataAsync(targetBucket, targetKey, ct);
        if (copy.ContentLength != head.ContentLength) throw new InvalidOperationException($"{key} was not moved: the copy has a different size. The original is kept.");
        if ((await _client.GetObjectMetadataAsync(bucket, key, ct)).ETag != head.ETag) throw new InvalidOperationException($"{key} changed while it was being moved. The original is kept.");
        await _client.DeleteObjectAsync(bucket, key, ct);
    }

    /// <summary>
    /// Changes headers, storage class or encryption by copying an object onto itself, which is how S3 does it.
    /// A null header value removes that header. Everything not mentioned is kept, including permissions.
    /// </summary>
    public async Task UpdateObjectAsync(string bucket, string key, IReadOnlyDictionary<string, string?>? headers = null,
        string? storageClass = null, bool? encrypt = null, CancellationToken ct = default)
    {
        var head = await _client.GetObjectMetadataAsync(bucket, key, ct);
        CheckCopySize(key, head.ContentLength);
        List<S3Grant> grants = [];
        Owner? owner = null;
        if (Account.Provider.Has("acl")) try
        {
            var acl = await _client.GetObjectAclAsync(new GetObjectAclRequest { BucketName = bucket, Key = key }, ct);
            (grants, owner) = (acl.Grants ?? [], acl.Owner);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == System.Net.HttpStatusCode.NotImplemented) { }

        var request = new CopyObjectRequest
        {
            SourceBucket = bucket, SourceKey = key, DestinationBucket = bucket, DestinationKey = key, ETagToMatch = head.ETag,
            MetadataDirective = S3MetadataDirective.REPLACE,
            StorageClass = storageClass is null ? head.StorageClass : S3StorageClass.FindValue(storageClass),
        };
        var values = head.Headers.Keys.Where(IsEditableHeader).ToDictionary(k => k, k => (string?)head.Headers[k], StringComparer.OrdinalIgnoreCase);
        foreach (var k in head.Metadata.Keys) values[k] = head.Metadata[k];
        foreach (var (name, value) in headers ?? new Dictionary<string, string?>()) values[name] = value;
        foreach (var (name, value) in values) if (!string.IsNullOrEmpty(value)) SetHeader(request.Headers, request.Metadata, name, value);

        if (encrypt == true) request.ServerSideEncryptionMethod = ServerSideEncryptionMethod.AES256;
        else if (encrypt is null && head.ServerSideEncryptionMethod is { } method && method != ServerSideEncryptionMethod.None)
        {
            request.ServerSideEncryptionMethod = method;
            request.ServerSideEncryptionKeyManagementServiceKeyId = head.ServerSideEncryptionKeyManagementServiceKeyId;
        }
        await _client.CopyObjectAsync(request, ct);

        // A copy resets permissions, so put back anything beyond the owner's own.
        if (owner is not null && grants.Any(g => !string.IsNullOrEmpty(g.Grantee?.URI) || (g.Grantee?.CanonicalUser is { Length: > 0 } u && u != owner.Id)))
            await PutPermissionsAsync(bucket, key, owner, grants, ct);
    }

    private static void CheckCopySize(string key, long size)
    {
        if (size > CopyLimit) throw new NotSupportedException($"{key} is larger than 5 GB, which this version cannot copy on the server.");
    }

    public async Task UpdateTagsAsync(string bucket, string key, IReadOnlyDictionary<string, string?> changes, CancellationToken ct = default)
    {
        var tags = (await GetTagsAsync(bucket, key, ct)).ToDictionary(t => t.Key, t => t.Value);
        foreach (var (name, value) in changes) { if (value is null) tags.Remove(name); else tags[name] = value; }
        if (tags.Count == 0) await _client.DeleteObjectTaggingAsync(new DeleteObjectTaggingRequest { BucketName = bucket, Key = key }, ct);
        else await _client.PutObjectTaggingAsync(new PutObjectTaggingRequest
            { BucketName = bucket, Key = key, Tagging = new Tagging { TagSet = tags.Select(t => new Tag { Key = t.Key, Value = t.Value }).ToList() } }, ct);
    }

    public async Task<(Owner? Owner, List<S3Grant> Grants)> GetAclAsync(string bucket, string key, CancellationToken ct = default)
    {
        var r = await _client.GetObjectAclAsync(new GetObjectAclRequest { BucketName = bucket, Key = key }, ct);
        return (r.Owner, r.Grants ?? []);
    }

    public Task PutPermissionsAsync(string bucket, string key, Owner owner, List<S3Grant> grants, CancellationToken ct = default) =>
        _client.PutObjectAclAsync(new PutObjectAclRequest
            { BucketName = bucket, Key = key, AccessControlPolicy = new S3AccessControlList { Owner = owner, Grants = grants } }, ct);

    public Task DeleteVersionAsync(string bucket, string key, string versionId, CancellationToken ct = default) =>
        _client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = key, VersionId = versionId }, ct);

    public Task SetRetentionAsync(string bucket, string key, string mode, DateTime until, CancellationToken ct = default) =>
        _client.PutObjectRetentionAsync(new PutObjectRetentionRequest
        {
            BucketName = bucket, Key = key,
            Retention = new ObjectLockRetention { Mode = ObjectLockRetentionMode.FindValue(mode), RetainUntilDate = until.ToUniversalTime() },
        }, ct);

    public Task SetLegalHoldAsync(string bucket, string key, bool on, CancellationToken ct = default) =>
        _client.PutObjectLegalHoldAsync(new PutObjectLegalHoldRequest
            { BucketName = bucket, Key = key, LegalHold = new ObjectLockLegalHold { Status = on ? ObjectLockLegalHoldStatus.On : ObjectLockLegalHoldStatus.Off } }, ct);

    public Task RestoreFromGlacierAsync(string bucket, string key, int days, CancellationToken ct = default) =>
        _client.RestoreObjectAsync(new RestoreObjectRequest { BucketName = bucket, Key = key, Days = days }, ct);

    public async Task<List<PendingUpload>> ListPendingUploadsAsync(string bucket, CancellationToken ct = default)
    {
        var result = new List<PendingUpload>();
        string? key = null, id = null;
        while (true)
        {
            var r = await _client.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket, KeyMarker = key, UploadIdMarker = id }, ct);
            result.AddRange((r.MultipartUploads ?? []).Select(u => new PendingUpload(bucket, u.Key, u.UploadId, u.Initiated)));
            if (r.IsTruncated != true) return result;
            (key, id) = (r.NextKeyMarker, r.NextUploadIdMarker);
        }
    }

    public Task AbortUploadAsync(PendingUpload upload, CancellationToken ct = default) =>
        _client.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = upload.Bucket, Key = upload.Key, UploadId = upload.UploadId }, ct);
}
