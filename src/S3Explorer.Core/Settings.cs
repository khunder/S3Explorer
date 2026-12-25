using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Amazon.Runtime;

namespace S3Explorer.Core;

public enum ExistingFile { Ask, Replace, Skip, KeepBoth }
public enum ProxyMode { System, None, Manual }

/// <summary>Everything in the Options window and in the default rules for uploads.</summary>
public sealed class Settings
{
    // General
    public bool MultipartUploads { get; set; } = true;
    public int PartSizeMb { get; set; } = 16;
    public ExistingFile OnUpload { get; set; } = ExistingFile.Ask;
    public ExistingFile OnDownload { get; set; } = ExistingFile.KeepBoth;
    // Proxy
    public ProxyMode Proxy { get; set; } = ProxyMode.System;
    public string ProxyHost { get; set; } = "";
    public int ProxyPort { get; set; } = 8080;
    public string ProxyUser { get; set; } = "";
    [JsonIgnore] public string ProxyPassword { get; set; } = "";
    public string? ProtectedProxyPassword { get; set; }
    // Bandwidth
    public bool LimitDownloads { get; set; }
    public int DownloadKbPerSecond { get; set; } = 256;
    // Data integrity
    public bool ChecksumUploads { get; set; }
    public string ChecksumAlgorithm { get; set; } = "SHA256";
    public bool VerifyDownloads { get; set; }
    // Queueing
    public int MaxUploads { get; set; } = 4;
    public int MaxDownloads { get; set; } = 4;
    public int MaxOther { get; set; } = 4;
    // Interface
    public int PageSize { get; set; } = 1000;
    public int MaxVersions { get; set; } = 1000;
    public int PreviewLimitMb { get; set; } = 20;
    // Logging and errors
    public bool LogToFile { get; set; }
    public bool DeleteOldLogs { get; set; } = true;
    public int LogDays { get; set; } = 30;
    public int Retries { get; set; } = 3;
    public int RetryDelaySeconds { get; set; } = 1;
    // Advanced
    public bool CheckFreeSpace { get; set; } = true;
    public bool IgnoreCertificates { get; set; }
    public bool PreventSleep { get; set; }
    public bool KeepDisplayOn { get; set; }

    public List<UploadRule> HeaderRules { get; set; } = [];
    public List<UploadRule> TagRules { get; set; } = [];
    public List<UploadRule> StorageRules { get; set; } = [];
    public List<UploadRule> EncryptionRules { get; set; } = [];
    public List<UploadRule> RetentionRules { get; set; } = [];
    public List<UploadFilter> Include { get; set; } = [];
    public List<UploadFilter> Exclude { get; set; } = [];

    public void Protect() => ProtectedProxyPassword = OperatingSystem.IsWindows() && ProxyPassword != ""
        ? Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(ProxyPassword), null, DataProtectionScope.CurrentUser)) : null;

    public void Unprotect()
    {
        if (ProtectedProxyPassword is null || !OperatingSystem.IsWindows()) return;
        try { ProxyPassword = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedProxyPassword), null, DataProtectionScope.CurrentUser)); }
        catch (CryptographicException) { /* another user or machine: enter it again */ }
    }

    /// <summary>Combines the rules that match one upload. Later rules win.</summary>
    public UploadDefaults For(string bucket, string key)
    {
        IEnumerable<UploadRule> Match(List<UploadRule> rules) => rules.Where(r => r.Matches(bucket, key));
        var d = new UploadDefaults { PartSizeMb = PartSizeMb, Multipart = MultipartUploads, Checksum = ChecksumUploads ? ChecksumAlgorithm : "" };
        foreach (var r in Match(HeaderRules)) d.Headers[r.Name] = r.Value;
        foreach (var r in Match(TagRules)) d.Tags[r.Name] = r.Value;
        foreach (var r in Match(StorageRules)) d.StorageClass = r.Name;
        foreach (var r in Match(EncryptionRules)) (d.Encryption, d.KmsKey) = (r.Name, r.Value);
        foreach (var r in Match(RetentionRules)) (d.RetentionMode, d.RetentionDays) = (r.Name, int.TryParse(r.Value, out var n) ? n : 0);
        return d;
    }

    /// <summary>With inclusion filters, only matching files are uploaded. Exclusion filters always win.</summary>
    public bool Uploads(string path) => (Include.All(f => !f.Enabled) || Include.Any(f => f.Matches(path))) && !Exclude.Any(f => f.Matches(path));
}

/// <summary>Name and Value depend on the kind of rule, for example a header and its value.</summary>
public sealed record UploadRule(bool Enabled, string Bucket, string Mask, string Name, string Value)
{
    public bool Matches(string bucket, string key) => Enabled && Wildcard(Bucket, bucket) && (Wildcard(Mask, key) || Wildcard(Mask, key[(key.LastIndexOf('/') + 1)..]));

    internal static bool Wildcard(string pattern, string text) =>
        pattern is "" or "*" || System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern.Replace("\\", "\\\\"), text);
}

public sealed record UploadFilter(bool Enabled, string Kind, string Comparison, string Pattern)
{
    public static readonly string[] Kinds = ["File name", "Folder name", "Full path"], Comparisons = ["Wildcard", "Equals", "Contains", "Starts with", "Ends with"];

    public bool Matches(string path)
    {
        if (!Enabled) return false;
        IEnumerable<string> texts = Kind switch
        {
            "Folder name" => (Path.GetDirectoryName(path) ?? "").Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries),
            "Full path" => [path],
            _ => [Path.GetFileName(path)],
        };
        return texts.Any(t => Comparison switch
        {
            "Equals" => t.Equals(Pattern, StringComparison.OrdinalIgnoreCase),
            "Contains" => t.Contains(Pattern, StringComparison.OrdinalIgnoreCase),
            "Starts with" => t.StartsWith(Pattern, StringComparison.OrdinalIgnoreCase),
            "Ends with" => t.EndsWith(Pattern, StringComparison.OrdinalIgnoreCase),
            _ => UploadRule.Wildcard(Pattern, t),
        });
    }
}

/// <summary>One HTTP client with the user's proxy and certificate settings, shared by all requests of a session.</summary>
internal sealed class ConnectionFactory : HttpClientFactory
{
    public HttpClient Client { get; }

    public ConnectionFactory(Settings settings)
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(20), PooledConnectionLifetime = TimeSpan.FromMinutes(10) };
        if (settings.Proxy == ProxyMode.None) handler.UseProxy = false;
        if (settings.Proxy == ProxyMode.Manual)
            handler.Proxy = new WebProxy(settings.ProxyHost, settings.ProxyPort) { Credentials = settings.ProxyUser == "" ? null : new NetworkCredential(settings.ProxyUser, settings.ProxyPassword) };
        if (settings.IgnoreCertificates) handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        // Large parts on slow lines may take long, so only connecting has a time limit.
        Client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public override HttpClient CreateHttpClient(IClientConfig clientConfig) => Client;
    public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;
    public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => false;
}
