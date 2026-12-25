using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using S3Explorer.Abstractions;
using S3Explorer.Core;

namespace S3Explorer.App;

public sealed class FileRow(ObjectEntry entry, string prefix)
{
    public ObjectEntry Entry => entry;
    public string Key => entry.Key;
    public bool IsFolder => entry.IsFolder;
    public string Name { get; } = entry.Key[prefix.Length..];
    public long Size => entry.Size;
    public string SizeText => IsFolder ? "" : Format.Bytes(entry.Size);
    public string Type => IsFolder ? "Folder" : Path.GetExtension(entry.Key.TrimEnd('/')).TrimStart('.').ToLowerInvariant();
    public DateTime? Modified => entry.Modified?.ToLocalTime();
    public string StorageClass => entry.StorageClass;
    public Avalonia.Media.IImage Icon => SystemIcons.For(entry.Key, IsFolder);
}

public sealed record Bookmark(string Account, string Bucket, string Prefix);

public partial class MainWindow : Window, IPluginHost
{
    private readonly string _dataFolder;
    private readonly AccountStore _store;
    private readonly List<Account> _accounts;
    private readonly List<Bookmark> _bookmarks = [];
    private readonly List<PluginCommand> _pluginCommands = [];
    private readonly List<FileRow> _rows = [];
    private readonly ObservableCollection<string> _log = [];
    private readonly TransferManager _transfers = new();
    private S3Session? _session;
    private string? _bucket;
    private string _prefix = "";
    private string? _nextToken;
    private CancellationTokenSource _listing = new();

    public MainWindow() : this(App.DefaultDataFolder, "") { } // for the XAML previewer

    /// <param name="start">What to open: account, bucket and prefix, each optional. Without it, the first account.</param>
    public MainWindow(string dataFolder, string pluginFolder, string[]? start = null)
    {
        InitializeComponent();
        _dataFolder = dataFolder;
        _store = new AccountStore(dataFolder);
        string? settingsProblem = null;
        try { _settings = ReadSettings(SettingsFile); }
        catch (Exception e) when (e is IOException or JsonException) { settingsProblem = $"Settings could not be read, using defaults: {e.Message}"; }
        _transfers.Settings = _settings;
        LogList.ItemsSource = _log;
        if (settingsProblem is not null) Log(settingsProblem);
        DeleteOldLogs();
        try { _accounts = _store.Load(); }
        catch (Exception e) when (e is IOException or JsonException)
        {
            // Never overwrite a file that could not be read.
            _accounts = [];
            _accountsUnreadable = true;
            Log($"Accounts could not be read, so changes will not be saved: {e.Message}");
        }
        try { Providers.Load(dataFolder); }
        catch (Exception e) when (e is IOException or JsonException) { Log($"providers.json could not be read, using the built-in providers: {e.Message}"); }
        LoadBookmarks();
        WireUp();
        SetUpInstances();
        SetUpLook();
        SetUpGates();
        PluginLoader.Load(pluginFolder, this);
        BuildMenus();
        ShowPath();
        Opened += async (_, _) => await RunAsync(() => StartAsync(start ?? []));
    }

    private readonly bool _accountsUnreadable;

    private void WireUp()
    {
        void Click(Button b, Func<Task> action) => b.Click += async (_, _) => await RunAsync(action);
        Click(NewBucketButton, NewBucketAsync);
        Click(ExternalBucketButton, AddExternalBucketAsync);
        Click(RefreshBucketsButton, RefreshBucketsAsync);
        Click(DownloadButton, DownloadSelectedAsync);
        Click(OpenButton, OpenSelectedAsync);
        Click(DeleteButton, DeleteSelectedAsync);
        Click(NewFolderButton, NewFolderAsync);
        Click(RefreshFilesButton, RefreshFilesAsync);
        Click(LoadMoreButton, LoadPageAsync);
        Click(BookmarkButton, AddBookmarkAsync);
        Click(EditPathButton, GoToPathAsync);
        Click(CopyPathButton, async () => { if (_bucket is not null && Clipboard is { } c) await c.SetTextAsync($"s3://{_bucket}/{_prefix}"); });
        UploadButton.Flyout = new MenuFlyout { ItemsSource = Items([new("Upload file(s)", null, UploadFilesAsync), new("Upload folder(s)", null, UploadFoldersAsync)]) };
        FilterBox.TextChanged += (_, _) => ShowRows();
        Buckets.SelectionChanged += async (_, _) =>
        {
            if (Buckets.SelectedItem is string b && b != _bucket) await RunAsync(() => NavigateAsync(b, ""));
        };
        Files.DoubleTapped += async (_, _) => await RunAsync(OpenSelectedAsync);
        Files.SelectionChanged += (_, _) => { ShowSelection(); QueueDetails(); };
        Details.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, Details)) QueueDetails(); };
        Click(TotalsButton, CalculateTotalsAsync);
        DragDrop.SetAllowDrop(Files, true);
        Files.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
            if (paths is { Count: > 0 }) await RunAsync(() => UploadPathsAsync(paths));
        });
        WireTasks();
    }

    // ---- Accounts and buckets ----

    private S3Session Session => _session ?? throw new InvalidOperationException("Connect to an account first.");
    private string Bucket => _bucket ?? throw new InvalidOperationException("Select a bucket first.");

    /// <summary>Runs a UI action and reports failures instead of crashing.</summary>
    internal async Task RunAsync(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log("Error: " + S3Session.Describe(e)); }
    }

    internal async Task ConnectAsync(Account account)
    {
        if (account.SecretKey == "" && !await EditAccountAsync(account)) return;
        _listing.Cancel();
        _session = new S3Session(account, _settings); // running transfers keep using the previous session
        (_bucket, _prefix, _nextToken) = (null, "", null);
        _rows.Clear();
        ShowRows();
        ShowPath();
        Buckets.ItemsSource = null;
        ShowAccount();
        ConnectionChanged?.Invoke(this, EventArgs.Empty);
        try { await RefreshBucketsAsync(); }
        finally { await DetectTypeAsync(account); }
    }

    private async Task<bool> EditAccountAsync(Account account)
    {
        if (!await Dialogs.EditAccountAsync(this, account, _accounts.Where(a => a != account).Select(a => a.Name))) return false;
        SaveAccounts();
        return true;
    }

    private void SaveAccounts()
    {
        if (!_accountsUnreadable)
        {
            MergeAccounts();
            _store.Save(_accounts);
            RememberAccounts();
        }
        BuildMenus();
    }

    private async Task AddAccountAsync()
    {
        var account = new Account();
        if (!await Dialogs.EditAccountAsync(this, account, _accounts.Select(a => a.Name))) return;
        _accounts.Add(account);
        SaveAccounts();
        await SwitchAccountAsync(account);
    }

    private async Task ManageAccountsAsync()
    {
        await Dialogs.ManageAccountsAsync(this, _accounts, SaveAccounts);
        if (_session is { } s && _accounts.Contains(s.Account)) await ConnectAsync(s.Account); // pick up edited settings
    }

    internal async Task RefreshBucketsAsync()
    {
        var session = Session;
        Log($"Listing buckets of {session.Account.Name}");
        IReadOnlyList<string> buckets;
        try { buckets = await session.ListBucketsAsync(); }
        catch (Exception e) when (session.Account.ExternalBuckets.Count > 0)
        {
            Log("Buckets could not be listed; showing external buckets only. " + S3Session.Describe(e));
            buckets = session.Account.ExternalBuckets.ToList();
        }
        if (session != _session) return;
        Buckets.ItemsSource = buckets;
        UpdateCommands();
        Buckets.SelectedItem = _bucket;
        Log($"{buckets.Count} buckets");
    }

    private async Task AddExternalBucketAsync()
    {
        var account = Session.Account;
        var box = new TextBox();
        if (!await Dialogs.FormAsync(this, "Add External Bucket", "bucket", "A bucket you can access but do not own", Dialogs.Field("Bucket name:", box, "The bucket itself is not changed."), () =>
        {
            if (box.Text?.Trim() is not { Length: > 0 } name) throw new InvalidOperationException("Enter a bucket name.");
            if (!account.ExternalBuckets.Contains(name)) account.ExternalBuckets.Add(name);
            SaveAccounts();
            return Task.CompletedTask;
        }, "Add external bucket", focus: box)) return;
        await RefreshBucketsAsync();
    }

    internal async Task DeleteBucketAsync()
    {
        var (session, bucket) = (Session, Bucket);
        if (session.Account.ExternalBuckets.Contains(bucket))
        {
            if (!await Dialogs.ConfirmAsync(this, "Remove external bucket", $"Remove \"{bucket}\" from the list? The bucket itself is not changed.", "Remove")) return;
            session.Account.ExternalBuckets.Remove(bucket);
            SaveAccounts();
        }
        else
        {
            StatusText.Text = $"Checking what is in {bucket}...";
            BucketContents? contents = null;
            try { contents = await session.GetContentsAsync(bucket); }
            catch (Exception e) when (e is not OperationCanceledException) { Log($"The contents of {bucket} could not be checked: {S3Session.Describe(e)}"); }
            if (contents is { IsEmpty: false })
            {
                if (!await DeleteFullBucketAsync(session, bucket, contents)) { await RefreshIfCurrentAsync(session, bucket, _prefix); return; }
            }
            else
            {
                if (!await Dialogs.ConfirmAsync(this, "Delete Bucket", $"Delete bucket \"{bucket}\" on {session.Account.Name}? "
                    + (contents is null ? "Its contents could not be checked. The server only deletes it when it is empty." : "It is empty."), "Delete")) { StatusText.Text = ""; return; }
                await session.DeleteBucketAsync(bucket);
            }
            Log($"Deleted bucket {bucket}");
        }
        if (session != _session) return;
        (_bucket, _prefix, _nextToken) = (null, "", null);
        _rows.Clear();
        ShowRows();
        ShowPath();
        await RefreshBucketsAsync();
    }

    /// <summary>Warns that the bucket is not empty. Deletes everything only after its name was typed. Returns true when the bucket is gone.</summary>
    private async Task<bool> DeleteFullBucketAsync(S3Session session, string bucket, BucketContents c)
    {
        static string Count(int n, string one, string many) => $"•  {n:N0} {(n == 1 ? one : many)}";
        var lines = new List<string>();
        if (c.Files > 0) lines.Add(Count(c.Files, "file", "files") + $" ({Format.Bytes(c.Bytes)})");
        if (c.OldVersions > 0) lines.Add(Count(c.OldVersions, "old version", "old versions") + ", not shown in the file list");
        if (c.DeleteMarkers > 0) lines.Add(Count(c.DeleteMarkers, "delete marker", "delete markers") + " of deleted files, not shown in the file list");
        if (c.Uploads > 0) lines.Add(Count(c.Uploads, "unfinished upload", "unfinished uploads"));
        if (c.More) lines.Add("•  and more: counting stopped here");

        var name = new TextBox { PlaceholderText = bucket };
        var progress = new TextBlock();
        var view = new StackPanel { Spacing = 12, Children =
        {
            new TextBlock { Text = $"Bucket \"{bucket}\" on {session.Account.Name} is not empty, and S3 only deletes empty buckets. It contains:\n\n{string.Join("\n", lines)}", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            new TextBlock { Text = "You can delete all of this together with the bucket. This cannot be undone.", FontWeight = Avalonia.Media.FontWeight.Bold, Foreground = Avalonia.Media.Brushes.Firebrick, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            Dialogs.Field("To confirm, type the name of the bucket:", name, ""), progress,
        } };
        using var stop = new CancellationTokenSource();
        var (deleted, work) = (0, Task.CompletedTask);
        var gone = await Dialogs.FormAsync(this, "Delete Bucket", "delete", "This bucket is not empty", view, async () =>
        {
            if (name.Text?.Trim() != bucket) throw new InvalidOperationException("This is not the name of the bucket. Nothing was deleted.");
            name.IsEnabled = false;
            progress.Text = "Deleting...";
            try { await (work = session.DeleteBucketWithContentsAsync(bucket, new Progress<int>(n => { deleted = n; progress.Text = $"{n:N0} items deleted"; }), stop.Token)); }
            finally { name.IsEnabled = true; }
        }, "Delete everything", focus: name);
        if (gone) return true;
        // Closing the form stops the work; what was deleted until then stays deleted.
        stop.Cancel();
        try { await work; return work != Task.CompletedTask; }
        catch (Exception e) { Log($"Bucket {bucket} was not deleted. {deleted:N0} items in it were. {(e is OperationCanceledException ? "Stopped." : S3Session.Describe(e))}"); return false; }
    }

    // ---- Browsing ----

    internal async Task NavigateAsync(string bucket, string prefix)
    {
        (_bucket, _prefix, _nextToken) = (bucket, prefix, null);
        _listing.Cancel();
        _listing = new CancellationTokenSource();
        Buckets.SelectedItem = bucket;
        FilterBox.Text = "";
        _rows.Clear();
        ShowRows();
        ShowPath();
        await LoadPageAsync();
    }

    private Task RefreshFilesAsync() => NavigateAsync(Bucket, _prefix);

    /// <summary>Loads the next 1,000 entries.</summary>
    private async Task LoadPageAsync()
    {
        var (session, bucket, prefix, ct) = (Session, Bucket, _prefix, _listing.Token);
        LoadMoreButton.IsEnabled = false;
        try
        {
            var page = await session.ListAsync(bucket, prefix, _nextToken, ct);
            ct.ThrowIfCancellationRequested();
            _nextToken = page.NextToken;
            _rows.AddRange(page.Entries.Select(e => new FileRow(e, prefix)));
            ShowRows();
        }
        finally { LoadMoreButton.IsEnabled = true; }
    }

    private void ShowRows()
    {
        var filter = FilterBox.Text?.Trim() ?? "";
        Files.ItemsSource = _rows.Where(r => r.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        Files.SelectedItem = null;
        LoadMoreButton.IsVisible = _nextToken is not null;
        ShowSelection();
    }

    private void ShowSelection()
    {
        var s = Selected;
        static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
        var shown = s.Count > 0 ? s : _rows;
        var files = shown.Where(r => !r.IsFolder).ToList();
        SelectionText.Text = _bucket is null ? "" : $"{Count(files.Count, "file")} ({Format.Bytes(files.Sum(r => r.Size))}) and {Count(shown.Count - files.Count, "folder")}"
            + (s.Count > 0 ? " selected" : _nextToken is null ? "" : ", more available");
        UpdateCommands();
    }

    private void ShowPath()
    {
        Breadcrumb.Children.Clear();
        if (_bucket is not { } bucket) return;
        void Add(string text, string prefix)
        {
            var b = new Button { Content = text, Classes = { "crumb" } };
            b.Click += async (_, _) => await RunAsync(() => NavigateAsync(bucket, prefix));
            Breadcrumb.Children.Add(b);
        }
        Add("/", "");
        for (var i = _prefix.IndexOf('/'); i >= 0; i = _prefix.IndexOf('/', i + 1))
            Add(_prefix[(_prefix.LastIndexOf('/', Math.Max(0, i - 1)) + 1)..i], _prefix[..(i + 1)]);
    }

    private async Task GoToPathAsync()
    {
        var bucket = Bucket;
        if (await Dialogs.PromptAsync(this, "Go to path", $"Folder in {bucket}", _prefix) is not { } path) return;
        path = path.TrimStart('/');
        await NavigateAsync(bucket, path == "" || path.EndsWith('/') ? path : path + "/");
    }

    internal List<FileRow> Selected => Files.SelectedItems.OfType<FileRow>().ToList();

    private List<FileRow> RequireSelection() => Selected is { Count: > 0 } s ? s : throw new InvalidOperationException("Select a file or folder first.");

    private async Task OpenSelectedAsync()
    {
        var row = RequireSelection()[0];
        if (row.IsFolder) await NavigateAsync(Bucket, row.Key);
        else await ShowTab(PreviewTab);
    }

    private async Task NewFolderAsync()
    {
        var (session, bucket, prefix) = (Session, Bucket, _prefix);
        if (await Dialogs.PromptAsync(this, "Create New Folder", "Folder name") is not { Length: > 0 } name) return;
        await session.CreateFolderAsync(bucket, prefix + name.Trim('/'));
        Log($"Created folder {bucket}/{prefix}{name}");
        await RefreshIfCurrentAsync(session, bucket, prefix);
    }

    private async Task DeleteSelectedAsync()
    {
        var (session, bucket, prefix, rows) = (Session, Bucket, _prefix, RequireSelection());
        var keys = new List<string>();
        long size = 0;
        StatusText.Text = "Counting what would be deleted...";
        foreach (var row in rows)
        {
            if (!row.IsFolder) { keys.Add(row.Key); size += row.Size; continue; }
            await foreach (var e in session.ListRecursiveAsync(bucket, row.Key)) { keys.Add(e.Key); size += e.Size; }
        }
        var names = string.Join("\n", rows.Take(5).Select(r => r.Name)) + (rows.Count > 5 ? $"\nand {rows.Count - 5} more" : "");
        if (!await Dialogs.ConfirmAsync(this, "Delete", $"Delete {keys.Count} objects ({Format.Bytes(size)}) from {session.Account.Name} / {bucket}?\n\n{names}", "Delete")) return;
        await session.DeleteAsync(bucket, keys);
        Log($"Deleted {keys.Count} objects from {bucket}/{prefix}");
        await RefreshIfCurrentAsync(session, bucket, prefix);
    }

    private async Task RefreshIfCurrentAsync(S3Session session, string bucket, string prefix)
    {
        if (session == _session && bucket == _bucket && prefix == _prefix) await NavigateAsync(bucket, prefix);
    }

    private Task WebUrlsAsync() => WebUrlsAsync(false);

    private async Task WebUrlsAsync(bool wholeBucket)
    {
        var (session, bucket) = (Session, Bucket);
        var files = wholeBucket ? (await CollectAsync(session, bucket, [WholeBucket])).Where(e => !e.IsFolder).Select(e => new FileRow(e, "")).ToList() : RequireSelection().Where(r => !r.IsFolder).ToList();
        if (files.Count > 5000) throw new InvalidOperationException($"This bucket has {files.Count:N0} files. Links can be made for at most 5,000 at a time.");
        if (files.Count == 0) throw new InvalidOperationException("Select one or more files.");
        if (await Dialogs.PromptAsync(this, "Generate Web URLs", "Valid for how many hours? (1 to 168) Anyone with the link can read the file.", "1") is not { } text) return;
        if (!double.TryParse(text, out var hours) || hours is <= 0 or > 168) throw new InvalidOperationException("Enter a number of hours up to 168.");
        var urls = await Task.WhenAll(files.Select(f => session.GetWebUrlAsync(bucket, f.Key, TimeSpan.FromHours(hours))));
        await Dialogs.ShowTextAsync(this, "Web URLs", string.Join("\n", urls));
    }

    // ---- Bookmarks ----

    private string BookmarkFile => Path.Combine(_dataFolder, "bookmarks.json");

    private void LoadBookmarks()
    {
        _bookmarks.Clear();
        try { if (File.Exists(BookmarkFile)) _bookmarks.AddRange(JsonSerializer.Deserialize<List<Bookmark>>(File.ReadAllText(BookmarkFile)) ?? []); }
        catch (Exception e) when (e is IOException or JsonException) { Log($"Bookmarks could not be read: {e.Message}"); }
    }

    private Task AddBookmarkAsync()
    {
        LoadBookmarks(); // another window may have added some
        var b = new Bookmark(Session.Account.Name, Bucket, _prefix);
        if (_bookmarks.Contains(b)) return Task.CompletedTask;
        _bookmarks.Add(b);
        Directory.CreateDirectory(_dataFolder);
        File.WriteAllText(BookmarkFile, JsonSerializer.Serialize(_bookmarks));
        BuildMenus();
        return Task.CompletedTask;
    }

    private async Task OpenBookmarkAsync(Bookmark b)
    {
        var account = _accounts.FirstOrDefault(a => a.Name == b.Account) ?? throw new InvalidOperationException($"Account {b.Account} no longer exists.");
        if (_session?.Account.Name != b.Account && await SwitchAccountAsync(account, b.Bucket, b.Prefix)) return;
        await NavigateAsync(b.Bucket, b.Prefix);
    }

    // ---- Plugin host ----

    public S3Connection? Connection => _session?.Account is { } a ? new(a.Name, a.EndpointUri, a.Region, a.AccessKey, a.SecretKey) : null;
    public event EventHandler? ConnectionChanged;
    public void AddCommand(PluginCommand command) => _pluginCommands.Add(command);
    public void AddTab(PluginTab tab)
    {
        var item = new TabItem { Header = tab.Title, Content = tab.CreateView() };
        _pluginTabs.Add((item, tab.Provider));
        Details.Items.Add(item);
    }
    public Task<bool> ConfirmAsync(string title, string message) => Dialogs.ConfirmAsync(this, title, message);
    public Task<string?> PromptAsync(string title, string label, bool secret = false) => Dialogs.PromptAsync(this, title, label, "", secret);
    public Task ShowTextAsync(string title, string text) => Dialogs.ShowTextAsync(this, title, text);

    public void Log(string message)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => Log(message)); return; }
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
        _log.Add(line);
        LogToFile(line);
        if (_log.Count > 5000) _log.RemoveAt(0);
        StatusText.Text = message;
    }
}
