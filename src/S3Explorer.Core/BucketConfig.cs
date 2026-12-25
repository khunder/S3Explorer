using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace S3Explorer.Core;

/// <summary>A bucket setting that S3 stores as one XML or JSON document.</summary>
public sealed record BucketConfig(string Title, string Resource, bool CanDelete, string Template)
{
    private const string Ns = "xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"";
    public bool IsJson => Resource == "policy";

    public static readonly BucketConfig
        Policy = new("Bucket Policy", "policy", true, """
            {
              "Version": "2012-10-17",
              "Statement": [
                { "Effect": "Allow", "Principal": { "AWS": ["arn:aws:iam::ACCOUNT:user/NAME"] }, "Action": ["s3:GetObject"], "Resource": ["arn:aws:s3:::BUCKET/*"] }
              ]
            }
            """),
        Acl = new("Access Control List (ACL)", "acl", false, $"<AccessControlPolicy {Ns}></AccessControlPolicy>"),
        Tags = new("Bucket Tags", "tagging", true, $"<Tagging {Ns}><TagSet><Tag><Key>name</Key><Value>value</Value></Tag></TagSet></Tagging>"),
        Logging = new("Logging Settings", "logging", false, $"<BucketLoggingStatus {Ns}></BucketLoggingStatus>"),
        Website = new("Website Configuration", "website", true, $"<WebsiteConfiguration {Ns}><IndexDocument><Suffix>index.html</Suffix></IndexDocument><ErrorDocument><Key>error.html</Key></ErrorDocument></WebsiteConfiguration>"),
        Versioning = new("Versioning Settings", "versioning", false, $"<VersioningConfiguration {Ns}></VersioningConfiguration>"),
        Encryption = new("Default Encryption", "encryption", true, $"<ServerSideEncryptionConfiguration {Ns}><Rule><ApplyServerSideEncryptionByDefault><SSEAlgorithm>AES256</SSEAlgorithm></ApplyServerSideEncryptionByDefault></Rule></ServerSideEncryptionConfiguration>"),
        PublicAccess = new("Public Access Block", "publicAccessBlock", true, $"<PublicAccessBlockConfiguration {Ns}><BlockPublicAcls>true</BlockPublicAcls><IgnorePublicAcls>true</IgnorePublicAcls><BlockPublicPolicy>true</BlockPublicPolicy><RestrictPublicBuckets>true</RestrictPublicBuckets></PublicAccessBlockConfiguration>"),
        Ownership = new("Object Ownership", "ownershipControls", true, $"<OwnershipControls {Ns}><Rule><ObjectOwnership>BucketOwnerEnforced</ObjectOwnership></Rule></OwnershipControls>"),
        ObjectLock = new("Object Lock: default retention", "object-lock", false, $"<ObjectLockConfiguration {Ns}><ObjectLockEnabled>Enabled</ObjectLockEnabled><Rule><DefaultRetention><Mode>GOVERNANCE</Mode><Days>1</Days></DefaultRetention></Rule></ObjectLockConfiguration>"),
        Acceleration = new("Transfer Acceleration", "accelerate", false, $"<AccelerateConfiguration {Ns}><Status>Suspended</Status></AccelerateConfiguration>"),
        Replication = new("Cross-Region Replication", "replication", true, $"<ReplicationConfiguration {Ns}><Role>arn:aws:iam::ACCOUNT:role/ROLE</Role><Rule><ID>rule-1</ID><Priority>1</Priority><Status>Disabled</Status><Filter><Prefix></Prefix></Filter><DeleteMarkerReplication><Status>Disabled</Status></DeleteMarkerReplication><Destination><Bucket>arn:aws:s3:::TARGET</Bucket></Destination></Rule></ReplicationConfiguration>"),
        Lifecycle = new("Lifecycle Configuration", "lifecycle", true, $"<LifecycleConfiguration {Ns}><Rule><ID>rule-1</ID><Filter><Prefix>temporary/</Prefix></Filter><Status>Disabled</Status><Expiration><Days>30</Days></Expiration></Rule></LifecycleConfiguration>"),
        Cors = new("CORS Configuration", "cors", true, $"<CORSConfiguration {Ns}><CORSRule><AllowedOrigin>https://example.com</AllowedOrigin><AllowedMethod>GET</AllowedMethod><AllowedHeader>*</AllowedHeader><MaxAgeSeconds>3000</MaxAgeSeconds></CORSRule></CORSConfiguration>");

    public string Format(string text)
    {
        if (!IsJson) return XDocument.Parse(text).ToString();
        using var json = JsonDocument.Parse(text);
        return JsonSerializer.Serialize(json.RootElement, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }
}

public sealed class BucketConfigException(HttpStatusCode status, string code, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public string Code { get; } = code;
}

public sealed partial class S3Session
{
    /// <summary>The current document, or null when the bucket has no such setting.</summary>
    public async Task<string?> GetConfigAsync(string bucket, BucketConfig config)
    {
        try { return config.Format(await SendConfigAsync(HttpMethod.Get, bucket, config, null)); }
        catch (BucketConfigException e) when (e.Status == HttpStatusCode.NotFound && e.Code != "NoSuchBucket") { return null; }
    }

    public Task PutConfigAsync(string bucket, BucketConfig config, string text)
    {
        // Checked here so that a typing mistake is reported clearly and never sent.
        try { config.Format(text); }
        catch (Exception e) when (e is XmlException or JsonException) { throw new FormatException("The text is not valid: " + e.Message); }
        return SendConfigAsync(HttpMethod.Put, bucket, config, text);
    }

    public Task DeleteConfigAsync(string bucket, BucketConfig config) => SendConfigAsync(HttpMethod.Delete, bucket, config, null);

    private async Task<string> SendConfigAsync(HttpMethod method, string bucket, BucketConfig config, string? text)
    {
        var endpoint = Account.EndpointUri;
        var pathStyle = Account.PathStyle && !string.IsNullOrWhiteSpace(Account.Endpoint);
        var authority = pathStyle ? endpoint.Authority : $"{bucket}.{endpoint.Authority}";
        var path = pathStyle ? $"/{Uri.EscapeDataString(bucket)}" : "/";
        var body = Encoding.UTF8.GetBytes(text ?? "");

        var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var hash = Hex(SHA256.HashData(body));
        const string signed = "host;x-amz-content-sha256;x-amz-date";
        var canonical = $"{method}\n{path}\n{config.Resource}=\nhost:{authority}\nx-amz-content-sha256:{hash}\nx-amz-date:{stamp}\n\n{signed}\n{hash}";
        var scope = $"{stamp[..8]}/{Account.Region}/s3/aws4_request";
        var key = Encoding.UTF8.GetBytes("AWS4" + Account.SecretKey);
        foreach (var part in scope.Split('/')) key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
        var toSign = $"AWS4-HMAC-SHA256\n{stamp}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";

        using var request = new HttpRequestMessage(method, $"{endpoint.Scheme}://{authority}{path}?{config.Resource}");
        if (text is not null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new(config.IsJson ? "application/json" : "application/xml");
            request.Content.Headers.ContentMD5 = MD5.HashData(body); // S3 requires it for several of these documents
        }
        request.Headers.TryAddWithoutValidation("x-amz-date", stamp);
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", hash);
        request.Headers.TryAddWithoutValidation("Authorization", $"AWS4-HMAC-SHA256 Credential={Account.AccessKey}/{scope}, SignedHeaders={signed}, Signature={Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)))}");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var response = await _connection.Client.SendAsync(request, timeout.Token);
        var result = await response.Content.ReadAsStringAsync(timeout.Token);
        if (response.IsSuccessStatusCode) return result;
        XElement? error = null;
        try { error = XDocument.Parse(result).Root; } catch (XmlException) { }
        string Part(string name) => error?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value ?? "";
        var code = Part("Code");
        throw new BucketConfigException(response.StatusCode, code, response.StatusCode == HttpStatusCode.NotImplemented || code == "NotImplemented"
            ? $"{config.Title}: not supported by this server."
            : $"{config.Title}: {(Part("Message") is { Length: > 0 } m ? m : response.StatusCode.ToString())} ({code})");
    }

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
