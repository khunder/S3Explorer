using Avalonia.Controls;
using Avalonia.Platform.Storage;
using S3Explorer.Core;

namespace S3Explorer.App;

public partial class MainWindow
{
    private static readonly string[] Filters = ["Running", "Queued", "Stopped", "Failed", "All"];
    private bool _tasksDirty;

    private void WireTasks()
    {
        string[] icons = ["play", "queue", "stop", "failed", "sum"];
        TaskFilter.ItemsSource = Filters.Select((f, i) => new ListBoxItem { Content = Icons.Label(icons[i], f) }).ToList();
        TaskFilter.SelectedIndex = 4;
        TaskFilter.SelectionChanged += (_, _) => { if (TaskFilter.SelectedIndex >= 0) ShowTasks(); };
        _transfers.Items.CollectionChanged += (_, _) => QueueShowTasks();
        _transfers.Changed += t =>
        {
            if (t.State is TransferState.Failed) Log($"{t.Title}: {t.Status}");
            QueueShowTasks();
        };
        StartAllButton.Click += (_, _) => { foreach (var t in _transfers.Items.ToList()) _transfers.Start(t); };
        StopAllButton.Click += (_, _) => StopAll();
        CancelAllButton.Click += async (_, _) =>
        {
            if (_transfers.Items.Count == 0 || !await Dialogs.ConfirmAsync(this, "Cancel All", $"Stop and remove all {_transfers.Items.Count} tasks?", "Cancel tasks")) return;
            StopAll();
            foreach (var t in _transfers.Items.ToList()) _transfers.Cancel(t);
        };
        IEnumerable<TransferItem> Chosen() => Tasks.SelectedItems.OfType<TransferItem>().ToList();
        Tasks.ContextMenu = new ContextMenu
        {
            ItemsSource = Items(
            [
                new("Start/Stop", null, () =>
                {
                    foreach (var t in Chosen()) { if (t.State is TransferState.Running or TransferState.Queued) _transfers.Stop(t); else _transfers.Start(t); }
                    return Task.CompletedTask;
                }),
                new("Cancel selected task(s)", null, () => { foreach (var t in Chosen()) _transfers.Cancel(t); return Task.CompletedTask; }),
                Cmd.Line,
                new("Select all", null, () => { Tasks.SelectAll(); return Task.CompletedTask; }),
            ]),
        };
    }

    // Queued tasks go first, so that stopping a running one does not start the next.
    private void StopAll()
    {
        foreach (var t in _transfers.Items.OrderByDescending(t => t.State == TransferState.Queued).ToList()) _transfers.Stop(t);
    }

    /// <summary>Groups many changes into one refresh, so that large queues stay responsive.</summary>
    private async void QueueShowTasks()
    {
        if (_tasksDirty) return;
        _tasksDirty = true;
        await Task.Delay(150);
        _tasksDirty = false;
        ShowTasks();
    }

    private void ShowTasks()
    {
        var filter = Filters[Math.Max(0, TaskFilter.SelectedIndex)];
        UpdateCommands();
        UpdatePower();
        TasksTab.Header = $"Tasks ({_transfers.Items.Count})";
        for (var i = 0; i < Filters.Length; i++)
        {
            var n = _transfers.Items.Count(t => i == 4 || t.State.ToString() == Filters[i]);
            ((TextBlock)((StackPanel)((ListBoxItem)TaskFilter.Items[i]!).Content!).Children[1]).Text = n == 0 ? Filters[i] : $"{Filters[i]} ({n})";
        }
        var visible = _transfers.Items.Where(t => filter == "All" || t.State.ToString() == filter).ToList();
        if (Tasks.ItemsSource is List<TransferItem> current && current.SequenceEqual(visible)) return;
        Tasks.ItemsSource = visible;
    }

    private async Task UploadFilesAsync()
    {
        _ = Bucket;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Upload files", AllowMultiple = true });
        await UploadPathsAsync(files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
    }

    private async Task UploadFoldersAsync()
    {
        _ = Bucket;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Upload folders", AllowMultiple = true });
        await UploadPathsAsync(folders.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
    }

    internal async Task UploadPathsAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        var (session, bucket, prefix) = (Session, Bucket, _prefix);
        StatusText.Text = "Reading files...";
        var files = await Task.Run(() => paths.SelectMany(p => Expand(p, prefix)).Where(f => _settings.Uploads(f.Path)).ToList());
        if (files.Count == 0) { Log("Nothing to upload."); return; }

        if (await SkipExistingAsync(session, bucket, files.Select(f => f.Key).ToList()) is not { } skip) return;
        files.RemoveAll(f => skip.Contains(f.Key));
        if (files.Count == 0) return;

        var left = files.Count;
        _transfers.Add(files.Select(f => new TransferItem($"Upload {f.Path} to {bucket}/{f.Key}", f.Size, (p, ct) => session.UploadAsync(bucket, f.Key, f.Path, p, ct, _settings.For(bucket, f.Key)))
            { Kind = TransferKind.Upload, Completed = () => { if (--left == 0) _ = RunAsync(() => RefreshIfCurrentAsync(session, bucket, prefix)); } }));
        Log($"Uploading {files.Count} files to {bucket}/{prefix}");
    }

    private static IEnumerable<(string Path, string Key, long Size)> Expand(string path, string prefix)
    {
        if (File.Exists(path)) return [(path, prefix + Path.GetFileName(path), new FileInfo(path).Length)];
        var root = Path.TrimEndingDirectorySeparator(path);
        // Links are skipped: they could lead outside the folder or loop.
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        return new DirectoryInfo(root).EnumerateFiles("*", options)
            .Select(f => (f.FullName, prefix + Path.GetFileName(root) + "/" + Path.GetRelativePath(root, f.FullName).Replace(Path.DirectorySeparatorChar, '/'), f.Length));
    }

    private async Task DownloadSelectedAsync()
    {
        var (session, bucket, prefix, rows) = (Session, Bucket, _prefix, RequireSelection());
        if (await PickTargetAsync() is { } target) await DownloadAsync(session, bucket, prefix, rows, target);
    }

    private async Task DownloadBucketAsync()
    {
        var (session, bucket) = (Session, Bucket);
        if (await PickTargetAsync() is { } target)
            await DownloadAsync(session, bucket, "", [new FileRow(new ObjectEntry("", true, 0, null, ""), "")], target);
    }

    private async Task<string?> PickTargetAsync() =>
        (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Download to" })).FirstOrDefault()?.TryGetLocalPath();

    internal async Task DownloadAsync(S3Session session, string bucket, string prefix, IReadOnlyList<FileRow> rows, string target)
    {
        var files = new List<(string Key, long Size)>();
        StatusText.Text = "Listing files to download...";
        foreach (var row in rows)
        {
            if (!row.IsFolder) { files.Add((row.Key, row.Size)); continue; }
            await foreach (var e in session.ListRecursiveAsync(bucket, row.Key))
                if (!e.IsFolder) files.Add((e.Key, e.Size));
        }
        _transfers.Add(files.Select(f => new TransferItem($"Download {bucket}/{f.Key}", f.Size,
            (p, ct) => session.DownloadAsync(bucket, f.Key, LocalPaths.ForKey(target, f.Key[prefix.Length..]), p, ct, null, _settings.OnDownload)) { Kind = TransferKind.Download }));
        Log($"Downloading {files.Count} files to {target}");
    }
}
