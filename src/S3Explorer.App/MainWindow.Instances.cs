using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using S3Explorer.Core;

namespace S3Explorer.App;

/// <summary>What was copied. It names the account but holds no keys; the target reads those from the saved accounts.</summary>
internal sealed record Clip(string Account, string Bucket, string Prefix, List<ObjectEntry> Items, bool Cut)
{
    /// <summary>A whole bucket was copied instead of files.</summary>
    public bool IsBucket => Items.Count == 0;
}

/// <summary>Working with several windows: shared accounts and settings, and copying between accounts.</summary>
public partial class MainWindow
{
    private static readonly DataFormat<string> ClipFormat = DataFormat.CreateStringApplicationFormat("s3explorer.items");
    private Clip? _clip;
    private DateTime _accountsStamp, _providersStamp;
    private HashSet<string> _knownAccounts = [];

    private Provider? Provider => _session?.Account.Provider;
    /// <summary>Everything is offered until an account is connected.</summary>
    internal bool Supports(string feature) => Provider?.Has(feature) != false;

    private void SetUpInstances()
    {
        RememberAccounts();
        _providersStamp = Providers.Stamp(_dataFolder);
        Activated += async (_, _) =>
        {
            ReloadShared();
            try { _clip = await ReadClipAsync(); } catch (Exception) { /* the clipboard is busy: keep what is known */ }
            UpdateCommands();
        };
    }

    /// <summary>Starts another copy of the app. Tests replace it.</summary>
    internal Action<string[]> StartCopy = arguments =>
    {
        var file = Environment.ProcessPath ?? throw new InvalidOperationException("The program file was not found.");
        using var p = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false });
    };

    private Task NewWindowAsync()
    {
        StartCopy([]);
        Log("Opened a new window");
        return Task.CompletedTask;
    }

    /// <summary>Opens another account in its own window, so this one stays as it is. Returns false when this window was used.</summary>
    internal async Task<bool> SwitchAccountAsync(Account account, string bucket = "", string prefix = "")
    {
        // A window without an account is free to use. Accounts that could not be saved are unknown to other windows.
        if (_session is null || _session.Account.Name == account.Name || _accountsUnreadable) { await ConnectAsync(account); return false; }
        StartCopy([account.Name, bucket, prefix]);
        Log($"Opened {account.Name} in a new window");
        return true;
    }

    /// <summary>Opens what the window was started for.</summary>
    private async Task StartAsync(string[] start)
    {
        var name = start.ElementAtOrDefault(0) ?? "";
        var account = name == "" ? _accounts.FirstOrDefault(a => a.SecretKey != "")
            : _accounts.FirstOrDefault(a => a.Name == name) ?? throw new InvalidOperationException($"There is no account named {name}.");
        if (account is null) return;
        await ConnectAsync(account);
        if (_session is not null && start.ElementAtOrDefault(1) is { Length: > 0 } bucket) await NavigateAsync(bucket, start.ElementAtOrDefault(2) ?? "");
    }

    // ---- Shared files ----

    private void RememberAccounts() => (_accountsStamp, _knownAccounts) = (_store.Stamp, _accounts.Select(a => a.Name).ToHashSet());

    /// <summary>Picks up what another window saved.</summary>
    private void ReloadShared()
    {
        try
        {
            if (!_accountsUnreadable && _store.Stamp != _accountsStamp)
            {
                var saved = _store.Load();
                // Keep the object of the connected account, because the session uses it.
                foreach (var a in saved) if (_session?.Account is { } c && c.Name == a.Name) (c.Type, c.ExternalBuckets) = (a.Type, a.ExternalBuckets);
                var connected = _session?.Account;
                _accounts.Clear();
                _accounts.AddRange(saved.Select(a => a.Name == connected?.Name && a.AccessKey == connected.AccessKey && a.SecretKey == connected.SecretKey && a.Endpoint == connected.Endpoint ? connected : a));
                RememberAccounts();
                BuildMenus();
            }
            if (Providers.Stamp(_dataFolder) is var stamp && stamp != _providersStamp)
            {
                _providersStamp = stamp;
                Providers.Load(_dataFolder);
                ShowAccount();
            }
            var fresh = ReadSettings(SettingsFile);
            foreach (var p in typeof(Settings).GetProperties().Where(p => p.CanWrite)) p.SetValue(_settings, p.GetValue(fresh));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { Log($"Changes made in another window could not be read: {e.Message}"); }
    }

    /// <summary>Before saving, takes over accounts that another window added or removed meanwhile.</summary>
    private void MergeAccounts()
    {
        if (_store.Stamp == _accountsStamp) return;
        var saved = _store.Load();
        var names = saved.Select(a => a.Name).ToHashSet();
        _accounts.RemoveAll(a => _knownAccounts.Contains(a.Name) && !names.Contains(a.Name));
        _accounts.AddRange(saved.Where(a => !_knownAccounts.Contains(a.Name) && _accounts.All(x => x.Name != a.Name)));
    }

    private async Task DetectTypeAsync(Account account)
    {
        if (account.Type != "" || account.Endpoint == "") return;
        if (await Providers.DetectAsync(account.EndpointUri, _settings) is not { } found || account.Type != "") return;
        account.Type = found.Id;
        Log($"{account.Name} is a {found.Name} server");
        SaveAccounts();
        if (_session?.Account == account) ShowAccount();
    }

    /// <summary>Shows the account in the title bar, and only the tabs its provider supports.</summary>
    private void ShowAccount()
    {
        if (_session?.Account is not { } account) return;
        Title = account.Name;
        Icon = AppIcon(account.Provider.Icon);
        PermissionsTab.IsVisible = Supports("acl");
        TagsTab.IsVisible = Supports("tags");
        VersionsTab.IsVisible = Supports("versioning");
        foreach (var (tab, provider) in _pluginTabs) tab.IsVisible = provider is null || provider == account.Provider.Id;
        if (Details.SelectedItem is TabItem { IsVisible: false }) Details.SelectedItem = TasksTab;
        BuildMenus();
    }

    private readonly List<(TabItem Tab, string? Provider)> _pluginTabs = [];

    // ---- Copy and paste ----

    private async Task<Clip?> ReadClipAsync() =>
        Clipboard is { } c && await c.TryGetValueAsync(ClipFormat) is { } json ? JsonSerializer.Deserialize<Clip>(json) : null;

    private async Task SetClipAsync(Clip clip)
    {
        _clip = clip;
        if (Clipboard is { } c)
        {
            var item = new DataTransferItem();
            item.Set(ClipFormat, JsonSerializer.Serialize(clip));
            item.SetText(clip.IsBucket ? $"s3://{clip.Bucket}/" : string.Join("\n", clip.Items.Select(i => $"s3://{clip.Bucket}/{i.Key}")));
            var data = new DataTransfer();
            data.Add(item);
            await c.SetDataAsync(data);
            try { await c.FlushAsync(); } catch (Exception) { /* only needed to paste after this window is closed */ }
        }
        UpdateCommands();
    }

    internal async Task ClipAsync(bool cut)
    {
        var rows = RequireSelection();
        await SetClipAsync(new Clip(Session.Account.Name, Bucket, _prefix, rows.Select(r => r.Entry).ToList(), cut));
        StatusText.Text = $"{rows.Count} items ready to {(cut ? "move" : "copy")}. Open the target folder, here or in another window, and paste.";
    }

    internal async Task ClipBucketAsync()
    {
        await SetClipAsync(new Clip(Session.Account.Name, Bucket, "", [], false));
        StatusText.Text = $"Bucket {Bucket} is ready to copy. Connect to the target account, here or in another window, and paste.";
    }

    internal Task PasteAsync() => PasteAsync(_prefix);

    internal async Task PasteAsync(string prefix)
    {
        var clip = _clip = await ReadClipAsync() ?? throw new InvalidOperationException("Nothing has been copied yet.");
        var target = Session;
        if (clip.IsBucket) { await PasteBucketAsync(clip, target); return; }
        var bucket = Bucket;
        var source = SourceSession(clip.Account, target);
        var rows = clip.Items.Select(i => new FileRow(i, clip.Prefix)).ToList();
        if (!await QueueCopiesAsync(source, clip.Bucket, clip.Prefix, rows, bucket, prefix, clip.Cut, target: target) || !clip.Cut) return;
        _clip = null;
        if (Clipboard is { } c && (await ReadClipAsync())?.Cut == true) await c.ClearAsync();
        UpdateCommands();
    }

    /// <summary>Copies a whole bucket to the connected account, creating it there when it does not exist.</summary>
    private async Task PasteBucketAsync(Clip clip, S3Session target)
    {
        var (bucket, to) = (clip.Bucket, target.Account);
        if (clip.Account == to.Name) throw new InvalidOperationException($"{bucket} is already in this account. Connect to another account to paste it, or use \"Copy all files to..\".");
        var source = SourceSession(clip.Account, target);
        var exists = (await target.ListBucketsAsync()).Contains(bucket);
        if (!await Dialogs.ConfirmAsync(this, "Copy bucket", $"Copy bucket \"{bucket}\" with all its files from {clip.Account} to {to.Name}?\n\n"
            + (exists ? "A bucket with this name already exists there. The files will be added to it." : "The bucket will be created there.") + "\n\nBucket settings, permissions and old versions are not copied.", "Copy")) return;
        if (!exists)
        {
            await target.CreateBucketAsync(bucket, to.Endpoint == "" && to.Region != "us-east-1" ? to.Region : "");
            Log($"Created bucket {bucket} on {to.Name}");
            if (target == _session) await RefreshBucketsAsync();
        }
        await QueueCopiesAsync(source, bucket, "", [WholeBucket], bucket, "", false, target: target);
    }

    private S3Session SourceSession(string name, S3Session target)
    {
        if (name == target.Account.Name) return target;
        ReloadShared();
        var account = _accounts.FirstOrDefault(a => a.Name == name) ?? throw new InvalidOperationException($"This window does not know the account {name} that the files were copied from.");
        return account.SecretKey != "" ? new S3Session(account, _settings) : throw new InvalidOperationException($"The secret key of {name} is not saved. Connect to {name} in this window once, then paste again.");
    }
}
