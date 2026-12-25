using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using S3Explorer.Abstractions;
using S3Explorer.Core;

namespace S3Explorer.App;

/// <summary>One menu entry. Without an action or children it is shown disabled (planned).</summary>
internal sealed record Cmd(string Text, string? Keys = null, Func<Task>? Run = null, Cmd[]? Children = null, Need Need = Need.None)
{
    public static readonly Cmd Line = new("-");
}

public partial class MainWindow
{
    private Cmd[] _global = [], _bucketKeys = [], _fileKeys = [];

    private Cmd[] AccountCommands() =>
    [
        .. _accounts.Select((a, i) => new Cmd((a.Name == _session?.Account.Name ? "● " : "") + a.Name, i < 9 ? $"Ctrl+Alt+D{i + 1}" : null, () => SwitchAccountAsync(a))),
        .. _accounts.Count > 0 ? new[] { Cmd.Line } : [],
        new("Add new account..", "Ctrl+Alt+N", AddAccountAsync),
        new("Manage accounts..", "Ctrl+Alt+M", ManageAccountsAsync),
        new("New window", "Ctrl+Shift+N", NewWindowAsync),
        new("Exit", "Ctrl+Q", () => { Close(); return Task.CompletedTask; }),
    ];

    internal static string[] StorageClassNames(Provider? provider) => (provider ?? Providers.Get(Providers.Aws)).StorageClasses is { Length: > 0 } c ? c : ["STANDARD"];

    /// <summary>Entries that act on the selected files, or on the whole bucket.</summary>
    private Cmd[] StorageClasses(bool bucket) => StorageClassNames(Provider).Select(n => new Cmd(n, null, () => SetStorageClassAsync(bucket, n))).ToArray();
    private Cmd[] Encryption(bool bucket) => [new("Encrypt", null, () => SetEncryptionAsync(bucket, true)), new("Decrypt", null, () => SetEncryptionAsync(bucket, false))];
    private Cmd[] LegalHold(bool bucket) => [new("On", null, () => SetLegalHoldAsync(bucket, true)), new("Off", null, () => SetLegalHoldAsync(bucket, false))];
    private Func<Task> Config(BucketConfig config) => () => EditConfigAsync(config);

    private Cmd[] BucketCommands() =>
    [
        new("Create New Bucket..", "Ctrl+N", NewBucketAsync), new("Delete Bucket", "Delete", DeleteBucketAsync), new("Refresh Buckets list", "F5", RefreshBucketsAsync), Cmd.Line,
        new("Copy", "Ctrl+C", ClipBucketAsync), new("Paste", "Ctrl+V", () => PasteAsync("")), Cmd.Line,
        new("Copy all files to..", "Ctrl+Shift+C", () => CopyToAsync(true, false)), new("Move all files to..", "Ctrl+Shift+M", () => CopyToAsync(true, true)), new("Download all files to..", "Ctrl+Shift+D", DownloadBucketAsync), Cmd.Line,
        new("Edit Access Control List (ACL)..", "Ctrl+L", Config(BucketConfig.Acl)), new("Add External Bucket..", "Ctrl+E", AddExternalBucketAsync), new("Mount as Windows Drive..", "Ctrl+M"), Cmd.Line,
        new("Bucket Sharing Wizard..", "Ctrl+Shift+B"), Cmd.Line,
        new("Edit Tags..", "Ctrl+T", Config(BucketConfig.Tags)), new("Edit Bucket Policy..", "Ctrl+O", Config(BucketConfig.Policy)), new("Edit Logging Settings..", "Ctrl+G", Config(BucketConfig.Logging)), new("Edit Website Configuration..", "Ctrl+W", Config(BucketConfig.Website)),
        new("Edit Versioning Settings..", "Ctrl+Shift+V", Config(BucketConfig.Versioning)), new("Default Encryption Configuration..", "Ctrl+S", Config(BucketConfig.Encryption)), new("Public Access Block Configuration..", "Ctrl+B", Config(BucketConfig.PublicAccess)),
        new("Object Ownership Configuration..", "Ctrl+Shift+O", Config(BucketConfig.Ownership)),
        new("Object Lock", Children: [new("Default retention settings..", null, Config(BucketConfig.ObjectLock)), new("Update retention for all objects..", null, () => SetRetentionAsync(true)), new("Update legal hold for all objects", Children: LegalHold(true))]), Cmd.Line,
        new("Transfer Acceleration..", "Ctrl+Shift+T", Config(BucketConfig.Acceleration)), Cmd.Line,
        new("Cross-Region Replication..", "Ctrl+Shift+R", Config(BucketConfig.Replication)), new("Lifecycle Configuration..", "Ctrl+I", Config(BucketConfig.Lifecycle)), new("CORS Configuration..", "Ctrl+R", Config(BucketConfig.Cors)), new("Intelligent Tiering Configuration..", "Ctrl+Shift+I"), Cmd.Line,
        new("Generate Web URLs..", "Ctrl+U", () => WebUrlsAsync(true)), Cmd.Line,
        new("Change Storage Class to ..", Children: StorageClasses(true)), Cmd.Line,
        new("Server Side Encryption ..", Children: Encryption(true)), Cmd.Line,
        new("CloudFront"), Cmd.Line,
        new("Properties", "Ctrl+P", BucketPropertiesAsync),
        .. PluginCommands(CommandLocation.BucketMenu),
    ];

    private Cmd[] FileCommands() =>
    [
        new("Open", "Enter", OpenSelectedAsync), Cmd.Line,
        new("Download", "Ctrl+D", DownloadSelectedAsync), new("Upload file(s)", "Ctrl+U", UploadFilesAsync), new("Upload folder(s)", "Ctrl+Shift+U", UploadFoldersAsync), Cmd.Line,
        new("Cut", "Ctrl+X", () => ClipAsync(true)), new("Copy", "Ctrl+C", () => ClipAsync(false)), new("Paste", "Ctrl+V", PasteAsync), Cmd.Line,
        new("Copy to..", "Ctrl+Shift+C", () => CopyToAsync(false, false)), new("Move to..", "Ctrl+Shift+X", () => CopyToAsync(false, true)), Cmd.Line,
        new("Rename..", "F2", RenameAsync), new("Delete", "Delete", DeleteSelectedAsync), Cmd.Line,
        new("Create New Folder..", "Ctrl+N", NewFolderAsync), new("Refresh", "F5", RefreshFilesAsync), Cmd.Line,
        new("Restore from Amazon S3 Glacier..", null, RestoreGlacierAsync), Cmd.Line,
        new("Edit Permissions (ACL)", "Ctrl+L", () => ShowTab(PermissionsTab)), new("Edit HTTP Headers", "Ctrl+H", () => ShowTab(HeadersTab)), new("Edit Object Tags", "Ctrl+T", () => ShowTab(TagsTab)), Cmd.Line,
        new("Generate Web URLs..", "Ctrl+W", WebUrlsAsync), Cmd.Line,
        new("Select All", "Ctrl+A", () => { Files.SelectAll(); return Task.CompletedTask; }), new("Invert Selection", "Ctrl+I", InvertSelection), Cmd.Line,
        new("Change Storage Class to ..", Children: StorageClasses(false)), Cmd.Line,
        new("Server Side Encryption ..", Children: Encryption(false)), Cmd.Line,
        new("Object Lock", Children: [new("Retention..", null, () => SetRetentionAsync(false)), new("Legal hold..", Children: LegalHold(false))]), Cmd.Line,
        new("Advanced", Children: [new("Export files list..", null, ExportListAsync)]), Cmd.Line,
        new("Properties", "Ctrl+P", () => ShowTab(PropertiesTab)),
        .. PluginCommands(CommandLocation.FileMenu),
    ];

    private Cmd[] BookmarkCommands() =>
    [
        new("Add current path", null, AddBookmarkAsync),
        .. _bookmarks.Count > 0 ? new[] { Cmd.Line } : [],
        .. _bookmarks.Select(b => new Cmd($"{b.Account}: {b.Bucket}/{b.Prefix}", null, () => OpenBookmarkAsync(b))),
    ];

    private Cmd[] ToolCommands() =>
    [
        new("Default HTTP Headers..", null, HeaderRulesAsync), new("Default Object Tags..", null, TagRulesAsync), new("Default Storage Classes..", null, StorageRulesAsync), new("Uploading Filters..", null, UploadFiltersAsync), new("Compression and Encryption.."),
        new("Server-Side Encryption..", null, EncryptionRulesAsync), new("Object Lock Retention Rules..", null, RetentionRulesAsync), Cmd.Line,
        new("Access Manager (IAM).."), new("Bucket Sharing Wizard.."), Cmd.Line, new("CloudFront Manager.."), Cmd.Line, new("Folder Sync Tool..", null, SyncFolderAsync), Cmd.Line,
        new("Uncompleted Multipart Uploads..", null, PendingUploadsAsync), new("Security Scan..", null, SecurityScanAsync), Cmd.Line, new("Diagnostics..", null, DiagnosticsAsync), new("Options..", "Alt+O", OptionsAsync),
    ];

    private Cmd[] HelpCommands() =>
        [new("About..", null, () => Dialogs.MessageAsync(this, "About", "S3 Explorer\nAn independent S3 client for AWS, Ceph and MinIO."))];

    private IEnumerable<Cmd> PluginCommands(CommandLocation location) =>
        _pluginCommands.Where(c => c.Location == location).Select(c => new Cmd(c.Title, null, () => c.Execute(
            new CommandContext(Connection ?? throw new InvalidOperationException("Connect to an account first."), _bucket, Selected.Select(r => r.Key).ToList()))));

    private void BuildMenus()
    {
        var accounts = AccountCommands();
        (_global, _bucketKeys, _fileKeys) = ([.. accounts, new("Options..", "Alt+O", OptionsAsync)], Offered(ForBuckets(BucketCommands())), Offered(ForFiles(FileCommands())));
        _menuGates.Clear();
        var plugins = PluginCommands(CommandLocation.PluginsMenu).ToArray();
        MainMenu.ItemsSource = new[]
        {
            Top("Accounts", accounts), Top("Buckets", _bucketKeys), Top("Files", _fileKeys), Top("Bookmarks", Require(BookmarkCommands(), Need.None, ("Add current", Need.Bucket))), Top("Tools", Offered(ForTools(ToolCommands()))),
            Top("Plugins", plugins.Length > 0 ? plugins : [new("No plugin commands")]), Top("Help", HelpCommands()),
        };
        Buckets.ContextMenu = new ContextMenu { ItemsSource = Items(_bucketKeys) };
        Files.ContextMenu = new ContextMenu { ItemsSource = Items(_fileKeys) };
        UpdateCommands();
        if (_keysWired) return;
        _keysWired = true;
        // Shortcuts depend on which pane has the focus.
        Buckets.AddHandler(KeyDownEvent, (_, e) => OnKey(e, _bucketKeys), RoutingStrategies.Tunnel);
        Files.AddHandler(KeyDownEvent, (_, e) => OnKey(e, _fileKeys), RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) => OnKey(e, _global), RoutingStrategies.Bubble);
    }

    private bool _keysWired;

    private async void OnKey(KeyEventArgs e, Cmd[] commands)
    {
        if (commands.FirstOrDefault(c => c is { Run: not null, Keys: not null } && CanRun(c) && KeyGesture.Parse(c.Keys).Matches(e)) is not { } cmd) return;
        e.Handled = true;
        await RunAsync(cmd.Run!);
    }

    private MenuItem Top(string text, Cmd[] children) => new() { Header = text, ItemsSource = Items(children) };

    private List<Control> Items(Cmd[] commands) => commands.Select(c =>
    {
        if (ReferenceEquals(c, Cmd.Line)) return (Control)new Separator();
        // A TextBlock keeps underscores in account names from becoming access keys.
        var item = new MenuItem { Header = new TextBlock { Text = c.Text }, IsEnabled = CanRun(c) };
        Avalonia.Automation.AutomationProperties.SetName(item, c.Text); // for screen readers
        _menuGates.Add((item, c));
        var icon = _accounts.FirstOrDefault(a => c.Text.TrimStart('●', ' ') == a.Name)?.Provider.Icon ?? Icons.ForCommand(c.Text);
        if (icon is not null) item.Icon = Icons.Image(icon);
        if (c.Keys is not null) item.InputGesture = KeyGesture.Parse(c.Keys);
        if (c.Children is not null) item.ItemsSource = Items(c.Children);
        if (c.Run is not null) item.Click += async (_, _) => await RunAsync(c.Run);
        return item;
    }).ToList();

    private Task ShowTab(TabItem tab)
    {
        Details.SelectedItem = tab;
        return Task.CompletedTask;
    }

    private Task InvertSelection()
    {
        var selected = Selected.ToHashSet();
        var others = Files.ItemsSource!.OfType<FileRow>().Where(r => !selected.Contains(r)).ToList();
        Files.SelectedItems.Clear();
        foreach (var r in others) Files.SelectedItems.Add(r);
        return Task.CompletedTask;
    }
}
