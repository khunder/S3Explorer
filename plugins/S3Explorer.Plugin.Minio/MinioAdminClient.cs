using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using S3Explorer.Abstractions;

namespace S3Explorer.Plugin.Minio;

public sealed record MinioUser(string Name, string Status, string Policy);
public sealed record AccessKey(string Id, string Name, string Status, string Expires);
public sealed record NewAccessKey(string Id, string Secret);

/// <summary>A small client for MinIO's admin API (v3), signed with AWS Signature V4.</summary>
public sealed class MinioAdminClient(S3Connection connection)
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };

    public async Task<JsonNode> GetInfoAsync() => Parse(await SendAsync("GET", "info"));

    public async Task<IReadOnlyList<MinioUser>> GetUsersAsync() =>
        Parse(Open(await SendAsync("GET", "list-users"))).AsObject()
            .Select(p => new MinioUser(p.Key, Text(p.Value, "status"), Text(p.Value, "policyName"))).OrderBy(u => u.Name).ToList();

    public async Task<IReadOnlyList<string>> GetPoliciesAsync() =>
        Parse(await SendAsync("GET", "list-canned-policies")).AsObject().Select(p => p.Key).Order().ToList();

    public async Task<IReadOnlyList<string>> GetGroupsAsync() =>
        (JsonNode.Parse(await SendAsync("GET", "groups")) as JsonArray ?? []).Select(g => g!.ToString()).Order().ToList();

    /// <summary>Access keys of a user, or of the signed-in account when user is null.</summary>
    public async Task<IReadOnlyList<AccessKey>> GetAccessKeysAsync(string? user = null)
    {
        var body = Open(await SendAsync("GET", "list-service-accounts", user is null ? [] : [("user", user)]));
        return (Parse(body)["accounts"] as JsonArray ?? [])
            .Select(a => new AccessKey(Text(a, "accessKey"), Text(a, "name"), Text(a, "accountStatus"), Expiry(Text(a, "expiration")))).ToList();
    }

    public async Task<NewAccessKey> CreateAccessKeyAsync(string name)
    {
        var body = Open(await SendAsync("PUT", "add-service-account", [], Seal(new JsonObject { ["name"] = name })));
        var c = Parse(body)["credentials"];
        return new NewAccessKey(Text(c, "accessKey"), Text(c, "secretKey"));
    }

    public Task SetAccessKeyEnabledAsync(string id, bool enabled) =>
        SendAsync("POST", "update-service-account", [("accessKey", id)], Seal(new JsonObject { ["newStatus"] = enabled ? "on" : "off" }));

    public Task DeleteAccessKeyAsync(string id) => SendAsync("DELETE", "delete-service-account", [("accessKey", id)]);

    public Task CreateUserAsync(string name, string secret) =>
        SendAsync("PUT", "add-user", [("accessKey", name)], Seal(new JsonObject { ["secretKey"] = secret, ["status"] = "enabled" }));

    public Task SetUserEnabledAsync(string name, bool enabled) =>
        SendAsync("PUT", "set-user-status", [("accessKey", name), ("status", enabled ? "enabled" : "disabled")]);

    public Task DeleteUserAsync(string name) => SendAsync("DELETE", "remove-user", [("accessKey", name)]);

    public Task AttachPolicyAsync(string user, string policy) =>
        SendAsync("POST", "idp/builtin/policy/attach", [], Seal(new JsonObject { ["user"] = user, ["policies"] = new JsonArray(policy) }));

    private byte[] Seal(JsonObject body) => AdminCrypto.Encrypt(connection.SecretKey, Encoding.UTF8.GetBytes(body.ToJsonString()));
    private byte[] Open(byte[] body) => AdminCrypto.Decrypt(connection.SecretKey, body);
    private static JsonNode Parse(byte[] body) => JsonNode.Parse(body) ?? new JsonObject();
    private static string Text(JsonNode? node, string name) => node?[name]?.ToString() ?? "";
    // MinIO reports "no expiry" as the Unix epoch or as year 1.
    private static string Expiry(string value) => value.StartsWith("1970") || value.StartsWith("0001") ? "" : value;

    private async Task<byte[]> SendAsync(string method, string path, (string Key, string Value)[]? query = null, byte[]? body = null)
    {
        body ??= [];
        var fullPath = "/minio/admin/v3/" + path;
        var queryText = string.Join("&", (query ?? []).Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}").Order(StringComparer.Ordinal));
        var uri = new Uri(connection.Endpoint, fullPath + (queryText.Length > 0 ? "?" + queryText : ""));

        var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var day = stamp[..8];
        var hash = Hex(SHA256.HashData(body));
        const string signed = "host;x-amz-content-sha256;x-amz-date";
        var canonical = $"{method}\n{fullPath}\n{queryText}\nhost:{uri.Authority}\nx-amz-content-sha256:{hash}\nx-amz-date:{stamp}\n\n{signed}\n{hash}";
        var scope = $"{day}/{connection.Region}/s3/aws4_request";
        var toSign = $"AWS4-HMAC-SHA256\n{stamp}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        var key = Encoding.UTF8.GetBytes("AWS4" + connection.SecretKey);
        foreach (var part in new[] { day, connection.Region, "s3", "aws4_request" }) key = Hmac(key, part);

        using var request = new HttpRequestMessage(new HttpMethod(method), uri) { Content = new ByteArrayContent(body) };
        if (body.Length > 0) request.Content.Headers.ContentType = new("application/octet-stream"); // some endpoints insist on it
        request.Headers.TryAddWithoutValidation("x-amz-date", stamp);
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", hash);
        request.Headers.TryAddWithoutValidation("Authorization",
            $"AWS4-HMAC-SHA256 Credential={connection.AccessKey}/{scope}, SignedHeaders={signed}, Signature={Hex(Hmac(key, toSign))}");

        using var response = await Http.SendAsync(request);
        var result = await response.Content.ReadAsByteArrayAsync();
        if (response.IsSuccessStatusCode) return result;
        string? message = null;
        try { var error = JsonNode.Parse(result); message = $"{error?["Message"]} ({error?["Code"]}, {path})"; } catch (JsonException) { }
        throw new HttpRequestException(message ?? $"The admin API returned {(int)response.StatusCode}. Is this a MinIO server?", null, response.StatusCode);
    }

    private static byte[] Hmac(byte[] key, string text) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text));
    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
