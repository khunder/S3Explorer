using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia.Platform.Storage;
using S3Explorer.Core;

namespace S3Explorer.App;

/// <summary>Commands behind the Files, Buckets and Tools menus.</summary>
public partial class MainWindow
{
    private static readonly FileRow WholeBucket = new(new ObjectEntry("", true, 0, null, ""), "");

    // ---- Shared helpers ----

    private static async Task<List<ObjectEntry>> CollectAsync(S3Session session, string bucket, IEnumerable<FileRow> rows)
    {
        var result = new List<ObjectEntry>();
        foreach (var row in rows)
        {
            if (!row.IsFolder) { result.Add(new ObjectEntry(row.Key, false, row.Size, row.Modified, row.StorageClass)); continue; }
            await foreach (var e in session.ListRecursiveAsync(bucket, row.Key)) result.Add(e);
        }
        return result;
    }

    /// <summary>Runs an action on many objects. One failure does not stop the others; all are counted.</summary>
    private async Task ForEachAsync(string what, IReadOnlyList<string> keys, Func<string, Task> action)
    {
        var failures = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(keys, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (key, _) =>
        {
            try { await action(key); }
            catch (Exception e) { failures.Add($"{key}: {S3Session.Describe(e)}"); }
        });
        foreach (var f in failures.Take(20)) Log("Error: " + f);
        Log($"{what}: {keys.Count - failures.Count} of {keys.Count} objects done{(failures.IsEmpty ? "" : $", {failures.Count} failed")}");
    }

    /// <summary>Changes the selected files, or every file in the bucket, after a confirmation.</summary>
    private async Task ChangeFilesAsync(bool wholeBucket, string what, Func<S3Session, string, string, Task> action, string warning = "")
    {
        var (session, bucket, prefix) = (Session, Bucket, _prefix);
        var files = (await CollectAsync(session, bucket, wholeBucket ? [WholeBucket] : RequireSelection())).Where(e => !e.IsFolder).ToList();
        if (files.Count == 0) { Log("There are no files to change."); return; }
        if (!await Dialogs.ConfirmAsync(this, what, $"{what} for {files.Count} files ({Format.Bytes(files.Sum(f => f.Size))}) in {bucket}? {warning}", "Apply")) return;
        await ForEachAsync(what, files.Select(f => f.Key).ToList(), key => action(session, bucket, key));
        await RefreshIfCurrentAsync(session, bucket, prefix);
    }

    // ---- Copy, move, rename ----

    private async Task CopyToAsync(bool wholeBucket, bool move)
    {
        var (session, bucket, prefix) = (Session, Bucket, wholeBucket ? "" : _prefix);
        List<FileRow> rows = wholeBucket ? [WholeBucket] : RequireSelection();
        if (await Dialogs.PromptAsync(this, move ? "Move to" : "Copy to", "Target, as bucket/folder", $"{bucket}/{prefix}") is not { Length: > 0 } text) return;
        var parts = text.Trim('/').Split('/', 2);
        await QueueCopiesAsync(session, bucket, prefix, rows, parts[0], parts.Length < 2 || parts[1] == "" ? "" : parts[1] + "/", move);
    }

    private async Task RenameAsync()
    {
        var (session, bucket, prefix) = (Session, Bucket, _prefix);
        if (RequireSelection() is not [var row]) throw new InvalidOperationException("Select one file or folder to rename.");
        var old = row.Name.TrimEnd('/');
        if (await Dialogs.PromptAsync(this, "Rename", "New name", old) is not { Length: > 0 } name || name == old) return;
        if (name.Contains('/')) throw new InvalidOperationException("A name cannot contain a slash. Use Move to instead.");
        await QueueCopiesAsync(session, bucket, prefix, [row], bucket, prefix, true, name);
    }

    /// <summary>
    /// Queues copies: on the server within an account, through this computer between accounts.
    /// A source is deleted only after its own copy succeeded.
    /// </summary>
    internal async Task<bool> QueueCopiesAsync(S3Session session, string bucket, string prefix, IReadOnlyList<FileRow> rows, string targetBucket, string targetPrefix, bool move, string? newName = null, S3Session? target = null)
    {
        var to = target ?? session;
        var cross = to.Account.Name != session.Account.Name;
        StatusText.Text = "Listing files...";
        var (viewBucket, viewPrefix) = (_bucket, _prefix);
        string To(string key) => targetPrefix + (newName is null ? key[prefix.Length..] : newName + key[(prefix.Length + rows[0].Name.TrimEnd('/').Length)..]);
        var items = (await CollectAsync(session, bucket, rows)).Select(e => (From: e.Key, To: To(e.Key), e.Size)).ToList();
        if (items.Count == 0) { Log("There is nothing to copy."); return false; }
        if (!cross && bucket == targetBucket && items.Any(i => i.From == i.To)) throw new InvalidOperationException("The source and target are the same.");
        var sources = !cross && bucket == targetBucket && move ? items.Select(i => i.From).ToHashSet() : [];
        if (items.Any(i => sources.Contains(i.To))) throw new InvalidOperationException("Some targets are also files being moved. Move them somewhere else first.");

        if (await SkipExistingAsync(to, targetBucket, items.Select(i => i.To).ToList()) is not { } skip) return false;
        items.RemoveAll(i => skip.Contains(i.To));
        if (items.Count == 0) return false;
        var verb = move ? "Move" : "Copy";
        if (move && rows.Contains(WholeBucket) && !await Dialogs.ConfirmAsync(this, "Move all files", $"Move all {items.Count} files from {bucket} to {targetBucket}/{targetPrefix}?", "Move")) return false;

        var left = items.Count;
        _transfers.Add(items.Select(i => new TransferItem($"{verb} {(cross ? session.Account.Name + ": " : "")}{bucket}/{i.From} to {(cross ? to.Account.Name + ": " : "")}{targetBucket}/{i.To}", i.Size,
            (p, ct) => cross ? session.CopyToAsync(bucket, i.From, to, targetBucket, i.To, move, p, ct) : move ? session.MoveAsync(bucket, i.From, targetBucket, i.To, ct) : session.CopyAsync(bucket, i.From, targetBucket, i.To, ct))
            { Completed = () => { if (--left == 0 && viewBucket is not null) _ = RunAsync(() => RefreshIfCurrentAsync(to, viewBucket, viewPrefix)); } }));
        Log($"{verb}: {items.Count} files to {(cross ? to.Account.Name + ": " : "")}{targetBucket}/{targetPrefix}");
        return true;
    }

    // ---- File settings ----

    private Task SetStorageClassAsync(bool bucket, string name) =>
        ChangeFilesAsync(bucket, $"Change storage class to {name}", (s, b, key) => s.UpdateObjectAsync(b, key, storageClass: name), "Archive classes can take hours to read back, and early deletion may be charged.");

    private Task SetEncryptionAsync(bool bucket, bool on) =>
        ChangeFilesAsync(bucket, on ? "Turn on server-side encryption (AES-256)" : "Remove the requested server-side encryption", (s, b, key) => s.UpdateObjectAsync(b, key, encrypt: on),
            on ? "" : "The bucket's default encryption still applies.");

    private Task SetLegalHoldAsync(bool bucket, bool on) =>
        ChangeFilesAsync(bucket, $"Turn legal hold {(on ? "on" : "off")}", (s, b, key) => s.SetLegalHoldAsync(b, key, on), "The bucket must have Object Lock enabled.");

    private async Task SetRetentionAsync(bool bucket)
    {
        _ = bucket ? null : RequireSelection();
        if (await Dialogs.ChooseAsync(this, "Object Lock retention", "Mode", ["GOVERNANCE", "COMPLIANCE"]) is not { } mode) return;
        if (await AskNumberAsync("Object Lock retention", "Keep for how many days?", 1, 36500, 1) is not { } days) return;
        await ChangeFilesAsync(bucket, $"Set {mode} retention for {days} days", (s, b, key) => s.SetRetentionAsync(b, key, mode, DateTime.UtcNow.AddDays(days)),
            mode == "COMPLIANCE" ? "WARNING: in COMPLIANCE mode nobody, not even the root user, can shorten this or delete the files until it ends." : "");
    }

    private async Task RestoreGlacierAsync()
    {
        RequireSelection();
        if (await AskNumberAsync("Restore from Glacier", "Keep the restored copy for how many days?", 1, 365, 7) is { } days)
            await ChangeFilesAsync(false, $"Restore for {days} days", (s, b, key) => s.RestoreFromGlacierAsync(b, key, days), "Restoring can take hours and may be charged.");
    }

    private async Task<int?> AskNumberAsync(string title, string label, int min, int max, int initial)
    {
        if (await Dialogs.PromptAsync(this, title, $"{label} ({min} to {max})", initial.ToString()) is not { } text) return null;
        return int.TryParse(text, out var n) && n >= min && n <= max ? n : throw new InvalidOperationException($"Enter a whole number from {min} to {max}.");
    }

    private async Task ExportListAsync()
    {
        var (session, bucket) = (Session, Bucket);
        var rows = RequireSelection();
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export files list", SuggestedFileName = $"{bucket}.csv", DefaultExtension = "csv" });
        if (file is null) return;
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var entries = await CollectAsync(session, bucket, rows);
        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream, new UTF8Encoding(true));
        await writer.WriteLineAsync("Key,Size,LastModified,StorageClass");
        foreach (var e in entries) await writer.WriteLineAsync($"{Q(e.Key)},{e.Size},{e.Modified?.ToUniversalTime():yyyy-MM-ddTHH:mm:ssZ},{Q(e.StorageClass)}");
        Log($"Exported {entries.Count} entries");
    }

    // ---- Bucket settings ----

    private static string StatusOf(string? xml) =>
        xml is null ? "Off" : XDocument.Parse(xml).Descendants().FirstOrDefault(e => e.Name.LocalName == "Status")?.Value ?? "Off";

    private async Task BucketPropertiesAsync()
    {
        var (session, bucket) = (Session, Bucket);
        async Task<string> Read(BucketConfig c, Func<string?, string> show) { try { return show(await session.GetConfigAsync(bucket, c)); } catch (Exception e) { return S3Session.Describe(e); } }
        string Set(string? s) => s is null ? "Not set" : "Set";
        var text = new StringBuilder($"Bucket: {bucket}\nAccount type: {session.Account.Provider.Name}\nEndpoint: {session.Account.EndpointUri}\nRegion: {session.Account.Region}\n");
        foreach (var (feature, label, config) in new[] { ("versioning", "Versioning", BucketConfig.Versioning), ("policy", "Policy", BucketConfig.Policy), ("encryption", "Default encryption", BucketConfig.Encryption),
            ("lifecycle", "Lifecycle", BucketConfig.Lifecycle), ("cors", "CORS", BucketConfig.Cors), ("bucketTags", "Tags", BucketConfig.Tags), ("objectLock", "Object Lock", BucketConfig.ObjectLock) })
            if (session.Account.Provider.Has(feature)) text.AppendLine($"{label}: {await Read(config, feature == "versioning" ? StatusOf : Set)}");
        await Dialogs.ShowTextAsync(this, $"Properties - {bucket}", text.ToString());
    }

    /// <summary>Reads bucket ACLs and policies only. Object ACLs are not checked.</summary>
    private async Task SecurityScanAsync()
    {
        var session = Session;
        var report = new StringBuilder("Checks bucket permissions and policies for public access. Permissions of single files are not checked.\n\n");
        foreach (var bucket in await session.ListBucketsAsync())
        {
            StatusText.Text = $"Scanning {bucket}...";
            var findings = new List<string>();
            if (Supports("acl")) try { if ((await session.GetConfigAsync(bucket, BucketConfig.Acl))?.Contains("/groups/global/") == true) findings.Add("permissions grant access to everyone or to all AWS users"); }
            catch (Exception e) { findings.Add("permissions could not be read: " + S3Session.Describe(e)); }
            if (Supports("policy")) try { if (await session.GetConfigAsync(bucket, BucketConfig.Policy) is { } p && AllowsEveryone(p)) findings.Add("the policy allows anyone (conditions may still limit it)"); }
            catch (Exception e) { findings.Add("policy could not be read: " + S3Session.Describe(e)); }
            report.AppendLine($"{bucket}: {(findings.Count == 0 ? "no public access found" : string.Join("; ", findings))}");
        }
        StatusText.Text = "Security scan finished";
        await Dialogs.ShowTextAsync(this, "Security Scan", report.ToString());
    }

    internal static bool AllowsEveryone(string policy)
    {
        using var json = JsonDocument.Parse(policy);
        if (!json.RootElement.TryGetProperty("Statement", out var s)) return false;
        static bool Star(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.String => e.GetString() == "*",
            JsonValueKind.Array => e.EnumerateArray().Any(Star),
            JsonValueKind.Object => e.EnumerateObject().Any(p => Star(p.Value)),
            _ => false,
        };
        return (s.ValueKind == JsonValueKind.Array ? s.EnumerateArray().ToList() : [s])
            .Any(x => x.TryGetProperty("Effect", out var effect) && effect.GetString() == "Allow" && x.TryGetProperty("Principal", out var principal) && Star(principal));
    }

    private async Task DiagnosticsAsync()
    {
        var session = Session;
        var watch = Stopwatch.StartNew();
        string result;
        try { result = $"OK, {(await session.ListBucketsAsync()).Count} buckets"; } catch (Exception e) { result = "Failed: " + S3Session.Describe(e); }
        await Dialogs.ShowTextAsync(this, "Diagnostics", $"Account: {session.Account.Name}\nEndpoint: {session.Account.EndpointUri}\nRegion: {session.Account.Region}\nPath style: {session.Account.PathStyle}\n"
            + $"List buckets: {result} ({watch.ElapsedMilliseconds} ms)\n.NET: {Environment.Version}\nSystem: {Environment.OSVersion}");
    }
}
