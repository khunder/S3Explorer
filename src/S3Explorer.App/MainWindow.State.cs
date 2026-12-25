using Avalonia.Controls;
using S3Explorer.Core;

namespace S3Explorer.App;

/// <summary>What a command needs before it can run.</summary>
internal enum Need { None, Account, Bucket, Items, One, Files, Clipboard }

/// <summary>Enables commands and buttons only while the thing they act on is selected.</summary>
public partial class MainWindow
{
    private readonly List<(Control Control, Func<bool> When)> _gates = [];
    private readonly List<(MenuItem Item, Cmd Command)> _menuGates = [];

    private bool Met(Need need) => need switch
    {
        Need.Account => _session is not null,
        Need.Bucket => _bucket is not null,
        Need.Items => _bucket is not null && Files.SelectedItems.Count > 0,
        Need.One => _bucket is not null && Files.SelectedItems.Count == 1,
        Need.Files => _bucket is not null && Selected.Any(r => !r.IsFolder),
        Need.Clipboard => _session is not null && _clip is { } c && (c.IsBucket || _bucket is not null),
        _ => true,
    };

    /// <summary>Fills in the needs of a menu: most entries share one, the exceptions are listed by title.</summary>
    private static Cmd[] Require(Cmd[] commands, Need normal, params (string Text, Need Need)[] exceptions) =>
        commands.Select(c => ReferenceEquals(c, Cmd.Line) ? c : c with
        {
            Need = exceptions.Where(x => c.Text.StartsWith(x.Text, StringComparison.Ordinal)).Select(x => (Need?)x.Need).FirstOrDefault() ?? normal,
            Children = c.Children is null ? null : Require(c.Children, normal, exceptions),
        }).ToArray();

    private static Cmd[] ForBuckets(Cmd[] commands) =>
        Require(commands, Need.Bucket, ("Create New Bucket", Need.Account), ("Refresh", Need.Account), ("Add External", Need.Account), ("Paste", Need.Clipboard));

    private static Cmd[] ForFiles(Cmd[] commands) =>
        Require(commands, Need.Items, ("Upload", Need.Bucket), ("Create New Folder", Need.Bucket), ("Refresh", Need.Bucket), ("Select All", Need.Bucket), ("Invert", Need.Bucket),
            ("Paste", Need.Clipboard), ("Open", Need.One), ("Rename", Need.One), ("Edit ", Need.One), ("Properties", Need.One), ("Generate Web", Need.Files));

    private static Cmd[] ForTools(Cmd[] commands) =>
        Require(commands, Need.None, ("Folder Sync", Need.Bucket), ("Uncompleted", Need.Account), ("Security", Need.Account), ("Diagnostics", Need.Account));

    /// <summary>The feature of providers.json that a command belongs to. The first match counts; others are always offered.</summary>
    private static readonly (string Text, string Feature)[] FeatureOf =
    [
        ("Edit Access Control", "acl"), ("Edit Permissions", "acl"), ("Edit Bucket Policy", "policy"), ("Edit Tags", "bucketTags"), ("Edit Object Tags", "tags"), ("Default Object Tags", "tags"),
        ("Edit Logging", "logging"), ("Edit Website", "website"), ("Edit Versioning", "versioning"), ("Default Encryption", "encryption"), ("Server Side", "encryption"), ("Server-Side", "encryption"),
        ("Public Access", "publicAccess"), ("Object Ownership", "ownership"), ("Object Lock", "objectLock"), ("Transfer Acc", "acceleration"), ("Cross-Region", "replication"), ("Lifecycle", "lifecycle"), ("CORS", "cors"),
        ("Intelligent Tiering Conf", "intelligentTiering"), ("Change Storage", "storageClass"), ("Default Storage", "storageClass"), ("Restore from", "glacier"), ("CloudFront", "cloudFront"),
        ("Access Manager", "iam"), ("Bucket Sharing", "iam"),
    ];

    /// <summary>Leaves out what the provider of the current account does not support, and separators with nothing between them.</summary>
    private Cmd[] Offered(Cmd[] commands)
    {
        var result = new List<Cmd>();
        foreach (var c in commands)
        {
            if (ReferenceEquals(c, Cmd.Line)) { if (result.Count > 0 && !ReferenceEquals(result[^1], Cmd.Line)) result.Add(c); }
            else if (FeatureOf.FirstOrDefault(f => c.Text.StartsWith(f.Text, StringComparison.Ordinal)).Feature is not { } feature || Supports(feature)) result.Add(c);
        }
        if (result.Count > 0 && ReferenceEquals(result[^1], Cmd.Line)) result.RemoveAt(result.Count - 1);
        return [.. result];
    }

    private void SetUpGates()
    {
        void Gate(Control c, Need need) => _gates.Add((c, () => Met(need)));
        foreach (var c in new Control[] { NewBucketButton, ExternalBucketButton, RefreshBucketsButton }) Gate(c, Need.Account);
        foreach (var c in new Control[] { UploadButton, NewFolderButton, RefreshFilesButton, BookmarkButton, EditPathButton, CopyPathButton, FilterBox }) Gate(c, Need.Bucket);
        foreach (var c in new Control[] { DownloadButton, DeleteButton }) Gate(c, Need.Items);
        Gate(OpenButton, Need.One);
        _gates.Add((StartAllButton, () => _transfers.Items.Any(t => t.State is TransferState.Stopped or TransferState.Failed)));
        _gates.Add((StopAllButton, () => _transfers.Items.Any(t => t.State is TransferState.Running or TransferState.Queued)));
        _gates.Add((CancelAllButton, () => _transfers.Items.Count > 0));
        foreach (var grid in new[] { Headers, Tags, Versions }) grid.SelectionChanged += (_, _) => UpdateCommands();
    }

    private void UpdateCommands()
    {
        foreach (var (control, when) in _gates) control.IsEnabled = when();
        foreach (var (item, command) in _menuGates) item.IsEnabled = CanRun(command);
    }

    private bool CanRun(Cmd c) => (c.Run is not null || c.Children is not null) && Met(c.Need);
}
