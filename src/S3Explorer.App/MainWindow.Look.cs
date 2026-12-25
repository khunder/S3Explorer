using Amazon.S3;
using Amazon.S3.Model;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using S3Explorer.Core;

namespace S3Explorer.App;

/// <summary>Icons, and the address and action bars around the detail tabs.</summary>
public partial class MainWindow
{
    private readonly List<TextBlock> _urls = [];
    private readonly CheckBox _aclAll = ApplyAll(), _headersAll = ApplyAll(), _tagsAll = ApplyAll();
    private (S3Session Session, string Bucket, FileRow Row)? _target;
    private Owner? _owner;
    private List<PairRow> _pairs = [];
    private Dictionary<string, string> _loaded = [];

    private static CheckBox ApplyAll() => new() { Content = "Apply for all subfolders and files", VerticalAlignment = VerticalAlignment.Center };

    private void SetUpLook()
    {
        Icon = AppIcon("app");
        Buckets.ItemTemplate = new FuncDataTemplate<string>((name, _) => name is null ? null : new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new TreeLine { Width = 21, Last = (Buckets.ItemsSource as IReadOnlyList<string>)?[^1] == name }, Icons.Image(_session?.Account.ExternalBuckets.Contains(name) == true ? "bucketexternal" : "bucketfolder"),
                new TextBlock { Text = name, Padding = new(2, 0), Margin = new(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center },
            },
        });
        foreach (var (button, icon, text, size) in new (ContentControl, string, string, int)[]
        {
            (NewBucketButton, "add", "New bucket", 16), (ExternalBucketButton, "external", "Add external bucket", 16), (RefreshBucketsButton, "refresh", "Refresh", 16),
            (UploadButton, "upload", "Upload", 28), (DownloadButton, "download", "Download", 28), (OpenButton, "open", "Open", 28), (DeleteButton, "deletefile", "Delete", 28),
            (NewFolderButton, "newfolder", "New Folder", 28), (RefreshFilesButton, "reload", "Refresh", 28), (LoadMoreButton, "list", "Load more", 28),
            (StartAllButton, "play", "Start All", 16), (StopAllButton, "stop", "Stop All", 16), (CancelAllButton, "cancel", "Cancel All", 16),
        })
        {
            button.Content = Icons.Label(icon, text, size);
            Avalonia.Automation.AutomationProperties.SetName(button, text);
        }
        BookmarkButton.Content = Icons.Image("star");
        EditPathButton.Content = Icons.Image("pencil");
        CopyPathButton.Content = Icons.Image("copy");

        Surround(PermissionsTab,
            [Tool("users", "Make public", () => SetPublic(true), () => _owner is not null), Tool("lock", "Make private", () => SetPublic(false), () => _owner is not null)],
            [_aclAll, Tool("check", "Apply changes", ApplyPermissionsAsync, () => _owner is not null), Tool("refresh", "Reload", Reload, () => _target is not null)]);
        Surround(HeadersTab,
            [Tool("add", "Add", AddPairAsync, () => _target is not null), Tool("pencil", "Edit", EditPairAsync, CanEditPair), Tool("delete", "Delete", DeletePair, CanEditPair), Tool("window", "Default HTTP headers..", HeaderRulesAsync)],
            [_headersAll, Tool("check", "Apply changes", ApplyPairsAsync, () => _target is not null), Tool("refresh", "Reload", Reload, () => _target is not null)]);
        Surround(TagsTab,
            [Tool("add", "Add", AddPairAsync, () => _target is not null), Tool("pencil", "Edit", EditPairAsync, CanEditPair), Tool("delete", "Delete", DeletePair, CanEditPair), Tool("tag", "Default tags..", TagRulesAsync)],
            [_tagsAll, Tool("check", "Apply changes", ApplyPairsAsync, () => _target is not null), Tool("refresh", "Reload", Reload, () => _target is not null)]);
        Surround(PropertiesTab, [], []);
        SetUpPreview();
        Surround(VersionsTab,
            [Tool("download", "Download", DownloadVersionsAsync, () => Versions.SelectedItems.Count > 0), Tool("sync", "Restore", RestoreVersionAsync, () => Versions.SelectedItems.Count == 1 && Versions.SelectedItem is VersionEntry { IsLatest: false, IsDeleteMarker: false }), Tool("deletefile", "Delete", DeleteVersionsAsync, () => Versions.SelectedItems.Count > 0), Tool("refresh", "Refresh", Reload, () => _target is not null)], []);
    }

    private static WindowIcon AppIcon(string name)
    {
        var size = new Avalonia.Size(64, 64);
        var image = Icons.Image(name, 64);
        image.Measure(size);
        image.Arrange(new Avalonia.Rect(size));
        using var bitmap = new RenderTargetBitmap(new Avalonia.PixelSize(64, 64));
        bitmap.Render(image);
        return new WindowIcon(bitmap);
    }

    private Button Tool(string icon, string text, Func<Task> action, Func<bool>? when = null)
    {
        var b = new Button { Content = Icons.Label(icon, text) };
        Avalonia.Automation.AutomationProperties.SetName(b, text);
        b.Click += async (_, _) => await RunAsync(action);
        if (when is not null) _gates.Add((b, when));
        return b;
    }

    private void Surround(TabItem tab, Control[] left, Control[] right)
    {
        var content = (Control)tab.Content!;
        tab.Content = null;
        var url = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new(4, 0) };
        _urls.Add(url);
        var copy = new Button { Content = Icons.Image("copy") };
        copy.Click += async (_, _) => { if (Clipboard is { } c && url.Text is { Length: > 0 } text) await c.SetTextAsync(text); };
        DockPanel.SetDock(copy, Dock.Right);
        var top = new DockPanel { Children = { copy, url } };
        DockPanel.SetDock(top, Dock.Top);
        var panel = new DockPanel { Children = { top } };
        if (left.Length + right.Length > 0)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            actions.Children.AddRange(left);
            var apply = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            apply.Children.AddRange(right);
            DockPanel.SetDock(apply, Dock.Right);
            var bottom = new DockPanel { Margin = new(2), Children = { apply, actions } };
            DockPanel.SetDock(bottom, Dock.Bottom);
            panel.Children.Add(bottom);
        }
        panel.Children.Add(content);
        tab.Content = panel;
    }

    private void ShowUrls()
    {
        var text = _session is { } s && _bucket is { } b
            ? Selected.Count > 1 ? $"{Selected.Count} items selected" : $"{s.Account.EndpointUri.ToString().TrimEnd('/')}/{b}/{(Selected is [var row] ? row.Key : _prefix)}" : "";
        foreach (var u in _urls) u.Text = text;
    }

    private Task Reload() { QueueDetails(); return Task.CompletedTask; }

    private (S3Session Session, string Bucket, FileRow Row) Target => _target ?? throw new InvalidOperationException("Select one file or folder first.");

    // ---- Permissions ----

    private const string AllUsers = "http://acs.amazonaws.com/groups/global/AllUsers", AwsUsers = "http://acs.amazonaws.com/groups/global/AuthenticatedUsers";

    private void ShowPermissions(Owner? owner, List<S3Grant> grants)
    {
        _owner = owner ?? new Owner();
        string Id(S3Grantee g) => g.URI is { Length: > 0 } u ? u : g.CanonicalUser ?? "";
        var ownerId = owner?.Id ?? "";
        var people = new List<S3Grantee> { new() { CanonicalUser = ownerId }, new() { URI = AwsUsers }, new() { URI = AllUsers } };
        people.AddRange(grants.Where(g => g.Grantee is not null).Select(g => g.Grantee).DistinctBy(Id).Where(g => people.All(p => Id(p) != Id(g)) && Id(g) != "").ToList());
        Permissions.ItemsSource = people.Select(p =>
        {
            // Some servers leave out the grantee's id when it is the owner.
            bool Has(string permission) => grants.Any(g => g.Permission?.Value == permission && (g.Grantee is null || Id(g.Grantee) == "" ? ownerId : Id(g.Grantee)) == Id(p));
            return new PermissionRow
            {
                Grantee = p, User = Id(p) == ownerId ? "Owner" : p.URI == AllUsers ? "All Users" : p.URI == AwsUsers ? "Any AWS Users" : p.DisplayName ?? Id(p),
                FullControl = Has("FULL_CONTROL"), Read = Has("READ"), Write = Has("WRITE"), ReadAcp = Has("READ_ACP"), WriteAcp = Has("WRITE_ACP"),
            };
        }).ToList();
    }

    private Task SetPublic(bool on)
    {
        var rows = Permissions.ItemsSource?.OfType<PermissionRow>().ToList() ?? throw new InvalidOperationException("Permissions are not loaded.");
        foreach (var r in rows)
        {
            if (r.Grantee.URI == AllUsers) r.Read = on;
            if (!on && r.Grantee.URI is AllUsers or AwsUsers) r.FullControl = r.Read = r.Write = r.ReadAcp = r.WriteAcp = false;
        }
        Permissions.ItemsSource = null;
        Permissions.ItemsSource = rows;
        StatusText.Text = "Press Apply changes to save.";
        return Task.CompletedTask;
    }

    private async Task ApplyPermissionsAsync()
    {
        var (session, bucket, row) = Target;
        if (_owner is not { } owner || Permissions.ItemsSource is not IEnumerable<PermissionRow> rows) throw new InvalidOperationException("Permissions are not loaded.");
        var grants = rows.SelectMany(r => new[] { (r.FullControl, "FULL_CONTROL"), (r.Read, "READ"), (r.Write, "WRITE"), (r.ReadAcp, "READ_ACP"), (r.WriteAcp, "WRITE_ACP") }
            .Where(p => p.Item1).Select(p => new S3Grant { Grantee = r.Grantee, Permission = S3Permission.FindValue(p.Item2) })).ToList();
        await ApplyToTargetAsync("Change permissions", _aclAll, key => session.PutPermissionsAsync(bucket, key, owner, grants));
    }

    // ---- Headers and tags ----

    private bool CanEditPair() => _target is not null && (OnHeaders ? Headers : Tags).SelectedItem is PairRow { ReadOnly: "" };

    private bool OnHeaders => Details.SelectedItem == HeadersTab;

    private void ShowPairs()
    {
        (OnHeaders ? Headers : Tags).ItemsSource = _pairs.ToList();
        UpdateCommands();
    }

    private PairRow SelectedPair()
    {
        var row = (OnHeaders ? Headers : Tags).SelectedItem as PairRow ?? throw new InvalidOperationException("Select an entry first.");
        return row.ReadOnly == "" ? row : throw new InvalidOperationException($"{row.Name} is set by the server and cannot be changed.");
    }

    private async Task AddPairAsync()
    {
        var headers = OnHeaders;
        var target = Target;
        if (await Dialogs.PromptAsync(this, headers ? "Add header" : "Add tag", headers ? "Name, for example Cache-Control or x-amz-meta-name" : "Key") is not { Length: > 0 } name) return;
        if (headers && !S3Session.IsEditableHeader(name)) throw new InvalidOperationException($"{name} cannot be set. Use a standard content header or x-amz-meta-name.");
        if (await Dialogs.PromptAsync(this, name, "Value") is not { } value) return;
        if (_target != target || OnHeaders != headers) return; // the selection changed meanwhile
        _pairs.RemoveAll(p => p.Name.Equals(name, headers ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        _pairs.Add(new PairRow(name, value));
        ShowPairs();
        StatusText.Text = "Press Apply changes to save.";
    }

    private async Task EditPairAsync()
    {
        var pair = SelectedPair();
        if (await Dialogs.PromptAsync(this, pair.Name, "Value", pair.Value) is not { } value) return;
        var i = _pairs.IndexOf(pair);
        if (i < 0) return;
        _pairs[i] = pair with { Value = value };
        ShowPairs();
        StatusText.Text = "Press Apply changes to save.";
    }

    private Task DeletePair()
    {
        _pairs.Remove(SelectedPair());
        ShowPairs();
        StatusText.Text = "Press Apply changes to save.";
        return Task.CompletedTask;
    }

    /// <summary>Sends only the differences, so applying to a folder keeps each file's other values.</summary>
    private async Task ApplyPairsAsync()
    {
        var headers = OnHeaders;
        var (session, bucket, _) = Target;
        var now = _pairs.Where(p => p.ReadOnly == "").ToDictionary(p => p.Name, p => p.Value, headers ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var changes = now.Where(p => !_loaded.TryGetValue(p.Key, out var old) || old != p.Value).ToDictionary(p => p.Key, p => (string?)p.Value);
        foreach (var name in _loaded.Keys.Where(k => !now.ContainsKey(k))) changes[name] = null;
        if (changes.Count == 0) { StatusText.Text = "Nothing has changed."; return; }
        await ApplyToTargetAsync(headers ? "Change headers" : "Change tags", headers ? _headersAll : _tagsAll,
            key => headers ? session.UpdateObjectAsync(bucket, key, changes) : session.UpdateTagsAsync(bucket, key, changes));
    }

    private async Task ApplyToTargetAsync(string what, CheckBox all, Func<string, Task> action)
    {
        var (session, bucket, row) = Target;
        List<string> keys = [row.Key];
        if (row.IsFolder && all.IsChecked == true) keys = (await CollectAsync(session, bucket, [row])).Select(e => e.Key).ToList();
        else if (row.IsFolder && !await session.ExistsAsync(bucket, row.Key))
            throw new InvalidOperationException("This folder has no object of its own. Tick \"Apply for all subfolders and files\" to change its contents.");
        if (keys.Count > 1 && !await Dialogs.ConfirmAsync(this, what, $"{what} on {keys.Count} objects below {bucket}/{row.Key}?", "Apply")) return;
        await ForEachAsync(what, keys, action);
        if (_target?.Row == row) QueueDetails();
    }

    // ---- Versions ----

    private List<VersionEntry> SelectedVersions() =>
        Versions.SelectedItems.OfType<VersionEntry>().ToList() is { Count: > 0 } v ? v : throw new InvalidOperationException("Select a version first.");

    private async Task DownloadVersionsAsync()
    {
        var (session, bucket, _) = Target;
        var versions = SelectedVersions().Where(v => !v.IsDeleteMarker).ToList();
        if (await PickTargetAsync() is not { } folder) return;
        _transfers.Add(versions.Select(v => new TransferItem($"Download {bucket}/{v.Key} (version {v.VersionId})", v.Size,
            (p, ct) => session.DownloadAsync(bucket, v.Key, LocalPaths.ForKey(folder, v.Key[(v.Key.TrimEnd('/').LastIndexOf('/') + 1)..]), p, ct, v.VersionId, _settings.OnDownload)) { Kind = TransferKind.Download }));
    }

    private async Task RestoreVersionAsync()
    {
        var (session, bucket, _) = Target;
        if (SelectedVersions() is not [{ IsDeleteMarker: false } v]) throw new InvalidOperationException("Select one version that is not a delete marker.");
        if (!await Dialogs.ConfirmAsync(this, "Restore version", $"Make the version of {v.Modified} the current version of {v.Key}? Existing versions are kept.", "Restore")) return;
        await session.CopyAsync(bucket, v.Key, bucket, v.Key, versionId: v.VersionId);
        Log($"Restored {v.Key} from version {v.VersionId}");
        QueueDetails();
    }

    private async Task DeleteVersionsAsync()
    {
        var (session, bucket, _) = Target;
        var versions = SelectedVersions();
        if (!await Dialogs.ConfirmAsync(this, "Delete versions", $"Permanently delete {versions.Count} selected versions from {bucket}? This cannot be undone.", "Delete")) return;
        foreach (var v in versions) await session.DeleteVersionAsync(bucket, v.Key, v.VersionId);
        Log($"Deleted {versions.Count} versions from {bucket}");
        QueueDetails();
    }
}
