using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace S3Explorer.Core;

public sealed class Account
{
    public string Name { get; set; } = "";
    /// <summary>The id of a provider in providers.json, or empty when it is not known yet.</summary>
    public string Type { get; set; } = "";
    [JsonIgnore] public Provider Provider => Providers.Get(Type != "" ? Type : string.IsNullOrWhiteSpace(Endpoint) ? Providers.Aws : Providers.Other);
    /// <summary>Empty for AWS; otherwise the URL of an S3-compatible server.</summary>
    public string Endpoint { get; set; } = "";
    public string Region { get; set; } = "us-east-1";
    public bool PathStyle { get; set; } = true;
    public string AccessKey { get; set; } = "";
    [JsonIgnore] public string SecretKey { get; set; } = "";
    public string? ProtectedSecret { get; set; }
    public List<string> ExternalBuckets { get; set; } = [];

    [JsonIgnore]
    public Uri EndpointUri => new(string.IsNullOrWhiteSpace(Endpoint) ? $"https://s3.{Region}.amazonaws.com" : Endpoint);

    /// <summary>The same settings and keys under another name.</summary>
    public Account Copy(string name)
    {
        var copy = (Account)MemberwiseClone();
        (copy.Name, copy.ExternalBuckets) = (name, [.. ExternalBuckets]);
        return copy;
    }

    public override string ToString() => Name;
}

/// <summary>
/// Stores accounts as JSON. Secrets are encrypted with Windows DPAPI for the current user.
/// Elsewhere they are not saved at all, and must be entered again after a restart.
/// </summary>
public sealed class AccountStore(string directory)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private string FilePath => Path.Combine(directory, "accounts.json");
    /// <summary>Changes whenever any instance of the app saves.</summary>
    public DateTime Stamp => File.GetLastWriteTimeUtc(FilePath);

    public List<Account> Load()
    {
        if (!File.Exists(FilePath)) return [];
        var accounts = JsonSerializer.Deserialize<List<Account>>(File.ReadAllText(FilePath)) ?? [];
        foreach (var a in accounts)
        {
            if (a.ProtectedSecret is null || !OperatingSystem.IsWindows()) continue;
            try
            {
                a.SecretKey = Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(a.ProtectedSecret), null, DataProtectionScope.CurrentUser));
            }
            catch (CryptographicException) { /* other user or machine: the secret must be re-entered */ }
        }
        return accounts;
    }

    public void Save(IEnumerable<Account> accounts)
    {
        var list = accounts.ToList();
        foreach (var a in list)
        {
            // An empty secret means it could not be read; keep what is stored.
            if (OperatingSystem.IsWindows() && a.SecretKey.Length > 0)
                a.ProtectedSecret = Convert.ToBase64String(ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(a.SecretKey), null, DataProtectionScope.CurrentUser));
        }
        Directory.CreateDirectory(directory);
        var temp = $"{FilePath}.{Environment.ProcessId}.tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(list, Json));
        File.Move(temp, FilePath, overwrite: true);
    }
}
