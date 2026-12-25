using System.Text.Json;

namespace S3Explorer.Core;

/// <summary>A kind of S3 storage and what it can do. Server is part of the "Server" header it answers with.</summary>
public sealed record Provider(string Id, string Name, string Icon, string Server, string Endpoint, string[] Features, string[] StorageClasses)
{
    public bool Has(string feature) => Features.Contains(feature);
}

/// <summary>
/// The providers in providers.json. A file with the same name and format in the data folder replaces
/// providers with the same id and adds new ones.
/// </summary>
public static class Providers
{
    public const string Aws = "aws", Other = "other";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static List<Provider> _all = BuiltIn();

    public static IReadOnlyList<Provider> All => _all;
    public static Provider Get(string id) => _all.FirstOrDefault(p => p.Id == id) ?? _all.First(p => p.Id == Other);

    /// <summary>Every feature the app knows, in the order of the menus.</summary>
    public static readonly (string Id, string Text)[] Features =
    [
        ("acl", "Permissions (ACL)"), ("policy", "Bucket policy"), ("bucketTags", "Bucket tags"), ("tags", "Object tags"), ("logging", "Access logging"),
        ("website", "Static website"), ("versioning", "Versioning"), ("encryption", "Server-side encryption"), ("publicAccess", "Public access block"),
        ("ownership", "Object ownership"), ("objectLock", "Object Lock"), ("acceleration", "Transfer acceleration"), ("replication", "Replication"),
        ("lifecycle", "Lifecycle rules"), ("cors", "CORS"), ("storageClass", "Storage classes"), ("glacier", "Restore from Glacier"),
        ("intelligentTiering", "Intelligent tiering"), ("cloudFront", "CloudFront"), ("iam", "Users and sharing (IAM)"),
    ];

    /// <summary>The provider as shipped with the app, or null for one that was added in the data folder.</summary>
    public static Provider? Default(string id) => BuiltIn().Find(p => p.Id == id);

    private static List<Provider> BuiltIn()
    {
        using var stream = typeof(Providers).Assembly.GetManifestResourceStream("S3Explorer.Core.providers.json")!;
        return JsonSerializer.Deserialize<List<Provider>>(stream, Json)!;
    }

    private static string FilePath(string folder) => Path.Combine(folder, "providers.json");
    /// <summary>Changes whenever any instance of the app saves.</summary>
    public static DateTime Stamp(string folder) => File.GetLastWriteTimeUtc(FilePath(folder));

    private static List<Provider> ReadFile(string folder)
    {
        if (!File.Exists(FilePath(folder))) return [];
        var all = JsonSerializer.Deserialize<List<Provider>>(File.ReadAllText(FilePath(folder)), Json) ?? [];
        if (all.Any(p => string.IsNullOrEmpty(p.Id) || string.IsNullOrEmpty(p.Name))) throw new JsonException("Every provider needs an id and a name.");
        return all.Select(p => p with { Icon = p.Icon ?? "p-other", Server = p.Server ?? "", Endpoint = p.Endpoint ?? "", Features = p.Features ?? [], StorageClasses = p.StorageClasses ?? [] }).ToList();
    }

    /// <summary>Saves the features of the given providers. Providers that end up as shipped are left out of the file.</summary>
    public static void Save(string folder, IReadOnlyDictionary<string, string[]> features)
    {
        var saved = ReadFile(folder); // an unreadable file is never overwritten
        foreach (var (id, chosen) in features)
        {
            var i = saved.FindIndex(p => p.Id == id);
            var changed = (i >= 0 ? saved[i] : Get(id)) with { Features = chosen };
            if (i >= 0) saved[i] = changed; else saved.Add(changed);
            if (Default(id) is { } d && d with { Features = chosen, StorageClasses = changed.StorageClasses } == changed
                && d.StorageClasses.SequenceEqual(changed.StorageClasses) && d.Features.ToHashSet().SetEquals(chosen)) saved.Remove(changed);
        }
        Directory.CreateDirectory(folder);
        var temp = $"{FilePath(folder)}.{Environment.ProcessId}.tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(saved, new JsonSerializerOptions(Json) { WriteIndented = true }));
        File.Move(temp, FilePath(folder), overwrite: true);
        Load(folder);
    }

    public static void Load(string folder)
    {
        var all = BuiltIn();
        _all = all;
        foreach (var full in ReadFile(folder))
        {
            var i = all.FindIndex(x => x.Id == full.Id);
            if (i >= 0) all[i] = full; else all.Insert(all.Count - 1, full);
        }
    }

    /// <summary>Recognises the server by its "Server" header. Sends one unsigned request that changes nothing.</summary>
    public static async Task<Provider?> DetectAsync(Uri endpoint, Settings settings)
    {
        using var client = new ConnectionFactory(settings).Client;
        client.Timeout = TimeSpan.FromSeconds(5);
        try
        {
            using var response = await client.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead);
            var server = response.Headers.TryGetValues("Server", out var values) ? string.Join(" ", values) : "";
            return _all.FirstOrDefault(p => p.Server != "" && server.Contains(p.Server, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return null; }
    }
}
