using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using S3Explorer.Core;

namespace S3Explorer.App;

/// <summary>Settings, default rules for uploads, and the larger tool windows.</summary>
public partial class MainWindow
{
    private readonly Settings _settings = new();
    private bool _logFileFailed;
    private string SettingsFile => Path.Combine(_dataFolder, "settings.json");
    private string LogFolder => Path.Combine(_dataFolder, "logs");

    private static Settings ReadSettings(string file)
    {
        var s = File.Exists(file) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(file)) ?? new() : new();
        s.Unprotect();
        return s;
    }

    private void SaveSettings()
    {
        _settings.Protect();
        Directory.CreateDirectory(_dataFolder);
        File.WriteAllText(SettingsFile, JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true }));
        Log("Settings saved");
    }

    // ---- Log file ----

    private void LogToFile(string line)
    {
        if (!_settings.LogToFile || _logFileFailed) return;
        try
        {
            Directory.CreateDirectory(LogFolder);
            // Several windows may write at the same time.
            using var file = new StreamWriter(new FileStream(Path.Combine(LogFolder, $"{DateTime.Now:yyyy-MM-dd}.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite));
            file.WriteLine(line);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logFileFailed = true;
            Log($"The log file cannot be written: {e.Message}");
        }
    }

    private void DeleteOldLogs()
    {
        if (!_settings.DeleteOldLogs || !Directory.Exists(LogFolder)) return;
        foreach (var file in Directory.GetFiles(LogFolder, "*.log"))
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file), "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var day) && day < DateTime.Today.AddDays(-Math.Max(1, _settings.LogDays)))
                try { File.Delete(file); } catch (IOException) { /* in use: next time */ }
    }

    // ---- Power ----

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    private uint _power;

    private void UpdatePower()
    {
        if (!OperatingSystem.IsWindows()) return;
        var active = _transfers.Items.Any(t => t.State is TransferState.Running or TransferState.Queued);
        var flags = 0x80000000u | (active && _settings.PreventSleep ? 1u : 0) | (active && _settings.KeepDisplayOn ? 2u : 0);
        if (flags != _power) SetThreadExecutionState(_power = flags);
    }

    // ---- Options ----

    internal async Task OptionsAsync()
    {
        var s = _settings;
        var apply = new List<Action>();
        Control Num(string label, int value, int min, int max, string hint, Action<int> set)
        {
            var n = new NumericUpDown { Value = Math.Clamp(value, min, max), Minimum = min, Maximum = max, Increment = 1, FormatString = "0" };
            apply.Add(() => set((int)(n.Value ?? value)));
            return Dialogs.Field(label, n, hint);
        }
        Control Tick(string label, bool value, string hint, Action<bool> set, Control? part = null)
        {
            var c = new CheckBox { Content = label, IsChecked = value };
            apply.Add(() => set(c.IsChecked == true));
            if (part is null) return Dialogs.Field(null, c, hint);
            part.IsEnabled = value;
            part.Margin = new(24, 0, 0, 0);
            c.IsCheckedChanged += (_, _) => part.IsEnabled = c.IsChecked == true;
            return new StackPanel { Spacing = 6, Children = { Dialogs.Field(null, c, hint), part } };
        }
        Control Pick<T>(string label, (T Value, string Text)[] options, T value, string hint, Action<T> set, Action<T>? changed = null)
        {
            var c = new ComboBox { ItemsSource = options.Select(o => o.Text).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(options, o => Equals(o.Value, value))), HorizontalAlignment = HorizontalAlignment.Stretch };
            apply.Add(() => set(options[c.SelectedIndex].Value));
            if (changed is not null) { c.SelectionChanged += (_, _) => changed(options[c.SelectedIndex].Value); changed(options[c.SelectedIndex].Value); }
            return Dialogs.Field(label, c, hint);
        }
        Control Write(string label, string value, string hint, Action<string> set, bool secret = false)
        {
            var b = new TextBox { Text = value, PasswordChar = secret ? '●' : default };
            apply.Add(() => set(b.Text?.Trim() ?? ""));
            return Dialogs.Field(label, b, hint);
        }
        static Control Group(string title, params Control[] items)
        {
            var p = new StackPanel { Spacing = 10 };
            p.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold });
            p.Children.AddRange(items);
            return new Border { BorderBrush = Brushes.Gainsboro, BorderThickness = new(1), Padding = new(12), Margin = new(0, 0, 0, 8), Child = p };
        }
        static TabItem Tab(string icon, string title, params Control[] groups)
        {
            var p = new StackPanel { Margin = new(8) };
            p.Children.AddRange(groups);
            return new TabItem { Header = Icons.Label(icon, title, 20), Content = new ScrollViewer { Content = p, Height = 430 } };
        }

        var proxy = new StackPanel { Spacing = 8, Children =
        {
            Write("Address:", s.ProxyHost, "", v => s.ProxyHost = v), Num("Port:", s.ProxyPort, 1, 65535, "", v => s.ProxyPort = v),
            Write("Username:", s.ProxyUser, "Leave empty if the proxy needs no sign-in.", v => s.ProxyUser = v), Write("Password:", s.ProxyPassword, "", v => s.ProxyPassword = v, true),
        } };
        var openLogs = Dialogs.Button("View log files", async () => { Directory.CreateDirectory(LogFolder); await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(LogFolder)); });
        var tabs = new TabControl
        {
            ItemsSource = new[]
            {
                Tab("wrench", "General",
                    Group("File transfer", Tick("Upload large files in parts", s.MultipartUploads, "Faster, and required above 5 GB.", v => s.MultipartUploads = v, Num("Part size (MB):", s.PartSizeMb, 5, 5000, "S3 allows at most 10,000 parts per file.", v => s.PartSizeMb = v))),
                    Group("When a file already exists",
                        Pick("Uploads, copies and moves:", [(ExistingFile.Ask, "Ask"), (ExistingFile.Replace, "Replace the file in S3"), (ExistingFile.Skip, "Skip")], s.OnUpload, "", v => s.OnUpload = v),
                        Pick("Downloads:", [(ExistingFile.KeepBoth, "Keep both (adds a number)"), (ExistingFile.Replace, "Replace the file on this computer"), (ExistingFile.Skip, "Skip")], s.OnDownload, "", v => s.OnDownload = v))),
                Tab("globe", "Proxy", Group("Proxy", Pick("Connection:", [(ProxyMode.System, "Use the system's proxy settings"), (ProxyMode.None, "Do not use a proxy (direct connection)"), (ProxyMode.Manual, "Use this proxy")], s.Proxy, "", v => s.Proxy = v, v => proxy.IsEnabled = v == ProxyMode.Manual), proxy)),
                Tab("speed", "Bandwidth", Group("Bandwidth throttling", Tick("Limit download speed", s.LimitDownloads, "Applies to each download separately.", v => s.LimitDownloads = v, Num("Maximum (KB per second):", s.DownloadKbPerSecond, 1, 10_000_000, "", v => s.DownloadKbPerSecond = v)))),
                Tab("ok", "Data Integrity", Group("Data integrity",
                    Tick("Send a checksum with uploads", s.ChecksumUploads, "The server refuses damaged uploads and stores the checksum. Older servers may not support it.", v => s.ChecksumUploads = v,
                        Pick("Algorithm:", [("SHA256", "SHA-256"), ("SHA1", "SHA-1"), ("CRC32", "CRC32"), ("CRC32C", "CRC32C")], s.ChecksumAlgorithm, "", v => s.ChecksumAlgorithm = v)),
                    Tick("Check downloads against the stored checksum", s.VerifyDownloads, "Only possible for files that were stored with one.", v => s.VerifyDownloads = v))),
                Tab("queue", "Queueing", Group("Tasks running at the same time", Num("Uploads:", s.MaxUploads, 1, 32, "", v => s.MaxUploads = v), Num("Downloads:", s.MaxDownloads, 1, 32, "", v => s.MaxDownloads = v), Num("Other tasks:", s.MaxOther, 1, 32, "For example copies and moves.", v => s.MaxOther = v))),
                Tab("window", "Interface", Group("Performance", Num("Files loaded per page:", s.PageSize, 10, 1000, "Load more fetches the next page.", v => s.PageSize = v), Num("Limit items in version listings to:", s.MaxVersions, 1, 100_000, "", v => s.MaxVersions = v),
                    Num("Limit data loaded for Preview (MB):", s.PreviewLimitMb, 1, 200, "", v => s.PreviewLimitMb = v))),
                Tab("script", "Logging and Errors",
                    Group("Logging", Tick("Save the event log to a file", s.LogToFile, LogFolder, v => s.LogToFile = v), Tick("Delete old log files", s.DeleteOldLogs, "", v => s.DeleteOldLogs = v, Num("Older than (days):", s.LogDays, 1, 3650, "", v => s.LogDays = v)), openLogs),
                    Group("Failed tasks", Num("Retry attempts:", s.Retries, 0, 100, "For network and server errors.", v => s.Retries = v), Num("Seconds between attempts:", s.RetryDelaySeconds, 0, 3600, "", v => s.RetryDelaySeconds = v))),
                Tab("list", "Advanced",
                    Group("File system", Tick("Check for free space before downloading", s.CheckFreeSpace, "", v => s.CheckFreeSpace = v)),
                    Group("Security", Tick("Accept any SSL/TLS certificate", s.IgnoreCertificates, "NOT SECURE: anyone on the network could read or change your data. Use only for test servers with self-signed certificates.", v => s.IgnoreCertificates = v)),
                    Group("Power (Windows)", Tick("Keep the computer awake while tasks run", s.PreventSleep, "", v => s.PreventSleep = v), Tick("Keep the display on while tasks run", s.KeepDisplayOn, "", v => s.KeepDisplayOn = v))),
            },
        };
        var (providers, features) = ProviderOptions();
        tabs.ItemsSource = tabs.ItemsSource!.Cast<TabItem>().Append(new TabItem { Header = Icons.Label("storage", "Providers", 20), Content = providers }).ToList();
        var before = (s.Proxy, s.ProxyHost, s.ProxyPort, s.ProxyUser, s.ProxyPassword, s.IgnoreCertificates, s.VerifyDownloads);
        if (!await Dialogs.FormAsync(this, "Options", "gear", "Settings for transfers, connections and this app", tabs, () =>
        {
            if (features() is { Count: > 0 } changed) // first, because it is refused when providers.json cannot be read
            {
                Providers.Save(_dataFolder, changed);
                _providersStamp = Providers.Stamp(_dataFolder);
                Log("Provider features saved");
                ShowAccount();
            }
            foreach (var a in apply) a();
            SaveSettings();
            return Task.CompletedTask;
        }, width: 860)) return;
        UpdatePower();
        if (_session is { } session && before != (s.Proxy, s.ProxyHost, s.ProxyPort, s.ProxyUser, s.ProxyPassword, s.IgnoreCertificates, s.VerifyDownloads)) await ConnectAsync(session.Account);
    }

    /// <summary>The providers with a check box for each feature. The function returns the providers whose features were changed.</summary>
    private (Control View, Func<Dictionary<string, string[]>> Changed) ProviderOptions()
    {
        string[] planned = ["intelligentTiering", "cloudFront", "iam"];
        var boxes = Providers.All.ToDictionary(p => p, p => Providers.Features.ToDictionary(f => f.Id, f => new CheckBox
            { Content = f.Text + (planned.Contains(f.Id) ? " - not in this app yet" : ""), IsChecked = p.Has(f.Id), Tag = f.Id }));
        var pages = Providers.All.ToDictionary(p => p, p =>
        {
            var list = new Avalonia.Controls.Primitives.UniformGrid { Columns = 2 };
            list.Children.AddRange(boxes[p].Values);
            var page = new StackPanel { Spacing = 10, Margin = new(12, 0, 0, 0), Children = { new TextBlock { Text = $"Features of {p.Name}", FontWeight = FontWeight.SemiBold }, list } };
            if (Providers.Default(p.Id) is { } d)
            {
                var reset = Dialogs.Button("Restore defaults", () => { foreach (var (id, box) in boxes[p]) box.IsChecked = d.Has(id); }, icon: "refresh");
                reset.HorizontalAlignment = HorizontalAlignment.Left;
                page.Children.Add(reset);
            }
            page.Children.Add(new TextBlock { Text = "Menus, tabs and forms show only what is ticked. Ticking a feature does not add it to the server, which refuses what it does not support.", Foreground = Brushes.Gray, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            return page;
        });
        var shown = new ContentControl();
        var names = new ListBox { Width = 230, ItemsSource = Providers.All, ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Provider>((p, _) => p is null ? null : Icons.Label(p.Icon, p.Name, 20)) };
        names.SelectionChanged += (_, _) => shown.Content = names.SelectedItem is Provider p ? pages[p] : null;
        names.SelectedItem = Provider ?? Providers.All[0];
        DockPanel.SetDock(names, Dock.Left);
        return (new DockPanel { Margin = new(8), Height = 430, Children = { names, shown } }, () => boxes
            .Where(b => b.Value.Any(f => f.Value.IsChecked == true != b.Key.Has(f.Key)))
            // Features this version does not know stay as they are.
            .ToDictionary(b => b.Key.Id, b => b.Value.Where(f => f.Value.IsChecked == true).Select(f => f.Key).Concat(b.Key.Features.Where(f => !b.Value.ContainsKey(f))).ToArray()));
    }

    // ---- Default rules for uploads ----

    internal Task HeaderRulesAsync() => RulesAsync("Default HTTP Headers", "window", "Added automatically to files as they are uploaded.", () => _settings.HeaderRules, v => _settings.HeaderRules = v, "Header", null, "Value",
        (n, _) => S3Session.IsEditableHeader(n) ? null : $"{n} cannot be set. Use a standard content header or x-amz-meta-name.");
    private Task TagRulesAsync() => RulesAsync("Default Object Tags", "tag", "Added automatically to files as they are uploaded.", () => _settings.TagRules, v => _settings.TagRules = v, "Tag key", null, "Tag value", (_, _) => null);
    private Task StorageRulesAsync() => RulesAsync("Default Storage Classes", "storage", "The storage class for new uploads.", () => _settings.StorageRules, v => _settings.StorageRules = v, "Storage class", StorageClassNames(Provider), null, (_, _) => null);
    private Task EncryptionRulesAsync() => RulesAsync("Server-Side Encryption Rules", "lock", "Ask the server to encrypt new uploads.", () => _settings.EncryptionRules, v => _settings.EncryptionRules = v, "Encryption", ["AES256", "aws:kms"], "KMS key ID (optional)", (_, _) => null);
    private Task RetentionRulesAsync() => RulesAsync("Object Lock Retention Rules", "clock", "Protects new uploads from being deleted. COMPLIANCE cannot be undone by anyone.", () => _settings.RetentionRules, v => _settings.RetentionRules = v, "Mode", ["GOVERNANCE", "COMPLIANCE"], "Days",
        (_, v) => int.TryParse(v, out var n) && n is > 0 and <= 36500 ? null : "Enter a number of days from 1 to 36500.");

    private async Task RulesAsync(string title, string icon, string hint, Func<List<UploadRule>> get, Action<List<UploadRule>> set, string nameLabel, string[]? names, string? valueLabel, Func<string, string, string?> check)
    {
        var rules = get().ToList();
        string[] columns = valueLabel is null ? ["On", "Bucket", "File mask", nameLabel] : ["On", "Bucket", "File mask", nameLabel, valueLabel];
        var editor = BucketForms.ListEditor(rules, columns, r => [r.Enabled ? "✓" : "", r.Bucket, r.Mask, r.Name, r.Value], (w, old) =>
        {
            var on = new CheckBox { Content = "This rule is on", IsChecked = old?.Enabled ?? true };
            var bucket = new TextBox { Text = old?.Bucket ?? _bucket ?? "*" };
            var mask = new TextBox { Text = old?.Mask ?? "*" };
            var name = new TextBox { Text = old?.Name ?? "" };
            var choice = new ComboBox { ItemsSource = names, SelectedItem = old?.Name ?? names?[0], HorizontalAlignment = HorizontalAlignment.Stretch };
            var value = new TextBox { Text = old?.Value ?? "" };
            var view = new StackPanel { Spacing = 10, Children = { on, Dialogs.Field("Bucket:", bucket, "Use * for all buckets."), Dialogs.Field("File mask:", mask, "For example *.jpg or images/*. Use * for all files."), Dialogs.Field(nameLabel + ":", names is null ? name : choice, "") } };
            if (valueLabel is not null) view.Children.Add(Dialogs.Field(valueLabel + ":", value, ""));
            return BucketForms.AskAsync(w, title, view, () =>
            {
                static string V(TextBox b) => b.Text?.Trim() ?? "";
                var n = names is null ? V(name) : (string)choice.SelectedItem!;
                if (n == "") throw new InvalidOperationException($"Enter the {nameLabel.ToLowerInvariant()}.");
                if (check(n, V(value)) is { } problem) throw new InvalidOperationException(problem);
                return new UploadRule(on.IsChecked == true, V(bucket) == "" ? "*" : V(bucket), V(mask) == "" ? "*" : V(mask), n, valueLabel is null ? "" : V(value));
            });
        });
        await Dialogs.FormAsync(this, title, icon, hint, editor, () => { set(rules); SaveSettings(); return Task.CompletedTask; }, width: 760);
    }

    private async Task UploadFiltersAsync()
    {
        var (include, exclude) = (_settings.Include.ToList(), _settings.Exclude.ToList());
        static Control Editor(List<UploadFilter> filters) => BucketForms.ListEditor(filters, ["On", "Filter type", "Comparison type", "Pattern"], f => [f.Enabled ? "✓" : "", f.Kind, f.Comparison, f.Pattern], (w, old) =>
        {
            var on = new CheckBox { Content = "This filter is on", IsChecked = old?.Enabled ?? true };
            var kind = new ComboBox { ItemsSource = UploadFilter.Kinds, SelectedItem = old?.Kind ?? UploadFilter.Kinds[0], HorizontalAlignment = HorizontalAlignment.Stretch };
            var comparison = new ComboBox { ItemsSource = UploadFilter.Comparisons, SelectedItem = old?.Comparison ?? UploadFilter.Comparisons[0], HorizontalAlignment = HorizontalAlignment.Stretch };
            var pattern = new TextBox { Text = old?.Pattern ?? "" };
            return BucketForms.AskAsync(w, "Uploading filter", new StackPanel { Spacing = 10, Children = { on, Dialogs.Field("Filter type:", kind, ""), Dialogs.Field("Comparison type:", comparison, ""), Dialogs.Field("Pattern:", pattern, "For example *.tmp") } },
                () => pattern.Text?.Trim() is { Length: > 0 } p ? new UploadFilter(on.IsChecked == true, (string)kind.SelectedItem!, (string)comparison.SelectedItem!, p) : throw new InvalidOperationException("Enter a pattern."));
        });
        var tabs = new TabControl { ItemsSource = new[] { new TabItem { Header = "Inclusion filters", Content = Editor(include) }, new TabItem { Header = "Exclusion filters", Content = Editor(exclude) } } };
        await Dialogs.FormAsync(this, "Uploading Filters", "filter", "With inclusion filters, only matching files are uploaded. Exclusion filters always win.", tabs,
            () => { (_settings.Include, _settings.Exclude) = (include, exclude); SaveSettings(); return Task.CompletedTask; }, width: 760);
    }

    // ---- Existing files ----

    /// <summary>Returns the keys to leave out, or null when the user cancels.</summary>
    private async Task<HashSet<string>?> SkipExistingAsync(S3Session session, string bucket, IReadOnlyList<string> keys)
    {
        if (_settings.OnUpload == ExistingFile.Replace) return [];
        StatusText.Text = "Checking for existing files...";
        var existing = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(keys, new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (key, ct) => { if (await session.ExistsAsync(bucket, key, ct)) existing.Add(key); });
        if (existing.IsEmpty) return [];
        if (_settings.OnUpload == ExistingFile.Skip) { Log($"Skipping {existing.Count} files that already exist"); return [.. existing]; }
        var names = string.Join("\n", existing.Order().Take(5)) + (existing.Count > 5 ? $"\nand {existing.Count - 5} more" : "");
        var answer = await Dialogs.ShowAsync<string?>(this, "Files already exist", new TextBlock { Text = $"{existing.Count} of {keys.Count} files already exist in {bucket}:\n\n{names}", TextWrapping = TextWrapping.Wrap },
            w => [Dialogs.Button("Replace", () => w.Close("replace"), icon: "check"), Dialogs.Button("Skip them", () => w.Close("skip")), Dialogs.Cancel(w)]);
        return answer switch { "replace" => [], "skip" => [.. existing], _ => null };
    }

    // ---- Buckets ----

    internal async Task NewBucketAsync()
    {
        var session = Session;
        var name = new TextBox();
        var region = new TextBox { PlaceholderText = "Default region" };
        var versioning = new CheckBox { Content = "Enable versioning" };
        var objectLock = new CheckBox { Content = "Enable Object Lock (also turns on versioning)" };
        versioning.IsVisible = Supports("versioning");
        var lockField = Dialogs.Field(null, objectLock, "Can only be chosen now, and cannot be turned off later.");
        lockField.IsVisible = Supports("objectLock");
        var view = new StackPanel { Spacing = 10, Children = {
            Dialogs.Field("Bucket name:", name, "3 to 63 characters: lowercase letters, numbers, periods and dashes."), Dialogs.Field("Bucket region:", region, "For example eu-west-1. Usually left empty for MinIO and Ceph."),
            new Expander { Header = "More settings", IsVisible = Supports("versioning") || Supports("objectLock"), HorizontalAlignment = HorizontalAlignment.Stretch, Content = new StackPanel { Spacing = 6, Children = { versioning, lockField } } } } };
        if (!await Dialogs.FormAsync(this, "Create New Bucket", "bucket", "Enter a name and click Create new bucket", view, async () =>
        {
            var n = name.Text?.Trim() ?? "";
            if (!Regex.IsMatch(n, @"^[a-z0-9][a-z0-9.\-]{1,61}[a-z0-9]$")) throw new InvalidOperationException("This is not a valid bucket name.");
            var r = region.Text?.Trim() ?? "";
            if (r == "" && session.Account.Endpoint == "" && session.Account.Region != "us-east-1") r = session.Account.Region;
            await session.CreateBucketAsync(n, r, objectLock.IsChecked == true);
            Log($"Created bucket {n}");
            if (versioning.IsChecked == true && objectLock.IsChecked != true)
                await session.PutConfigAsync(n, BucketConfig.Versioning, "<VersioningConfiguration xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Status>Enabled</Status></VersioningConfiguration>");
        }, "Create new bucket", focus: name)) return;
        await RefreshBucketsAsync();
    }

    private static readonly (string Name, string Text)[] PolicyExamples =
    [
        ("Everyone can read all files", """{"Version":"2012-10-17","Statement":[{"Sid":"PublicRead","Effect":"Allow","Principal":{"AWS":["*"]},"Action":["s3:GetObject"],"Resource":["arn:aws:s3:::BUCKET/*"]}]}"""),
        ("Everyone can read one folder", """{"Version":"2012-10-17","Statement":[{"Sid":"PublicFolder","Effect":"Allow","Principal":{"AWS":["*"]},"Action":["s3:GetObject"],"Resource":["arn:aws:s3:::BUCKET/public/*"]}]}"""),
        ("One user can read and write", """{"Version":"2012-10-17","Statement":[{"Sid":"UserAccess","Effect":"Allow","Principal":{"AWS":["arn:aws:iam::ACCOUNT:user/NAME"]},"Action":["s3:GetObject","s3:PutObject","s3:DeleteObject"],"Resource":["arn:aws:s3:::BUCKET/*"]},{"Sid":"UserList","Effect":"Allow","Principal":{"AWS":["arn:aws:iam::ACCOUNT:user/NAME"]},"Action":["s3:ListBucket"],"Resource":["arn:aws:s3:::BUCKET"]}]}"""),
        ("Refuse unencrypted connections", """{"Version":"2012-10-17","Statement":[{"Sid":"OnlyTls","Effect":"Deny","Principal":{"AWS":["*"]},"Action":["s3:*"],"Resource":["arn:aws:s3:::BUCKET","arn:aws:s3:::BUCKET/*"],"Condition":{"Bool":{"aws:SecureTransport":"false"}}}]}"""),
    ];

    /// <summary>Opens the form for a bucket setting. Settings without a form, and "Edit as text", use a text box.</summary>
    internal async Task EditConfigAsync(BucketConfig config)
    {
        var (session, bucket) = (Session, Bucket);
        var current = await session.GetConfigAsync(bucket, config);
        var asText = false;
        while (true)
        {
            var form = asText ? null : BucketForms.For(config, current, session.Account.Provider);
            var again = false;
            var extras = new List<Control>();
            Control view;
            Func<string?> read;
            if (form is not null)
            {
                view = form.View;
                read = () => form.Read()?.ToString();
                extras.Add(Dialogs.Button("Edit as text", () => { again = asText = true; CloseTop(); }));
            }
            else
            {
                var text = new TextBox { Text = current ?? (config.IsJson ? "" : config.Format(config.Template)), AcceptsReturn = true, AcceptsTab = true, Height = 340, FontFamily = "Cascadia Mono,Consolas,Menlo,monospace" };
                var panel = new StackPanel { Spacing = 8 };
                if (config.IsJson)
                {
                    var examples = new ComboBox { ItemsSource = PolicyExamples.Select(p => p.Name).ToList(), PlaceholderText = "Insert an example..." };
                    examples.SelectionChanged += (_, _) => { if (examples.SelectedIndex >= 0) text.Text = config.Format(PolicyExamples[examples.SelectedIndex].Text.Replace("BUCKET", bucket)); };
                    panel.Children.Add(examples);
                }
                panel.Children.Add(text);
                view = panel;
                read = () => string.IsNullOrWhiteSpace(text.Text) ? null : text.Text;
            }
            void CloseTop() => OwnedWindows.LastOrDefault()?.Close();
            if (config.CanDelete && current is not null)
                extras.Add(Dialogs.Button("Remove setting", async () =>
                {
                    if (OwnedWindows.LastOrDefault() is not { } dialog || !await Dialogs.ConfirmAsync(dialog, config.Title, $"Remove this setting from {bucket}?", "Remove")) return;
                    await RunAsync(async () => { await session.DeleteConfigAsync(bucket, config); Log($"{config.Title} of {bucket}: removed"); dialog.Close(); });
                }));
            await Dialogs.FormAsync(this, $"{config.Title} - {bucket}", form?.Icon ?? "script", form?.Hint ?? (config.IsJson ? "Controls who may do what in this bucket." : "The setting as S3 stores it."), view, async () =>
            {
                var text = read();
                if (text is not null) await session.PutConfigAsync(bucket, config, text);
                else if (!config.CanDelete) throw new InvalidOperationException("Enter the setting.");
                else if (current is not null) await session.DeleteConfigAsync(bucket, config);
                Log($"{config.Title} of {bucket}: {(text is null ? "removed" : "saved")}");
            }, "Save", 720, extras);
            if (!again) return;
        }
    }

    // ---- Unfinished uploads ----

    internal async Task PendingUploadsAsync()
    {
        var session = Session;
        List<PendingUpload> uploads = [];
        var grid = Grid(["Bucket", "File", "Started", "Upload ID"]);
        grid.SelectionMode = DataGridSelectionMode.Extended;
        var status = new TextBlock();
        async Task Load()
        {
            uploads = [];
            var failed = 0;
            foreach (var bucket in await session.ListBucketsAsync())
            {
                status.Text = $"Reading {bucket}...";
                try { uploads.AddRange(await session.ListPendingUploadsAsync(bucket)); } catch (Exception e) { failed++; Log($"{bucket}: {S3Session.Describe(e)}"); }
            }
            grid.ItemsSource = uploads.Select(u => new[] { u.Bucket, u.Key, $"{u.Started:g}", u.UploadId }).ToList();
            status.Text = $"{uploads.Count} unfinished uploads{(failed > 0 ? $". {failed} buckets could not be read; see the event log." : "")}";
        }
        var abort = Dialogs.Button("Abort selected", () => { }, icon: "cancel");
        abort.IsEnabled = false;
        grid.SelectionChanged += (_, _) => abort.IsEnabled = grid.SelectedItems.Count > 0;
        abort.Click += async (_, _) => await RunAsync(async () =>
        {
            var ids = grid.SelectedItems.OfType<string[]>().Select(r => r[3]).ToHashSet();
            if (OwnedWindows.LastOrDefault() is not { } dialog || !await Dialogs.ConfirmAsync(dialog, "Abort uploads", $"Abort {ids.Count} uploads? Uploads still running here or in other programs will fail.", "Abort")) return;
            foreach (var u in uploads.Where(u => ids.Contains(u.UploadId))) await session.AbortUploadAsync(u);
            Log($"Aborted {ids.Count} unfinished uploads");
            await Load();
        });
        var refresh = Dialogs.Button("Refresh", async () => await RunAsync(Load), icon: "refresh");
        var shown = Dialogs.FormAsync(this, "Uncompleted Multipart Uploads", "upload", "Parts of uploads that never finished still use paid storage.", new StackPanel { Spacing = 8, Children = { grid, status } }, null, width: 820, extras: [refresh, abort]);
        await RunAsync(Load);
        await shown;
    }

    private static DataGrid Grid(string[] columns)
    {
        var g = new DataGrid { Height = 300, IsReadOnly = true, CanUserResizeColumns = true, GridLinesVisibility = DataGridGridLinesVisibility.All };
        for (var i = 0; i < columns.Length; i++) g.Columns.Add(new DataGridTextColumn { Header = columns[i], Binding = new ReflectionBinding($"[{i}]"), CanUserSort = false, Width = new DataGridLength(i is 0 or 1 ? 2 : 1, DataGridLengthUnitType.Star) });
        return g;
    }

    // ---- Folder sync ----

    internal sealed record SyncItem(string Key, string Path, long Size, string Reason, string Local, string Remote);

    /// <summary>Compares without changing anything. Files are never deleted on either side.</summary>
    internal async Task<List<SyncItem>> CompareAsync(S3Session session, string bucket, string prefix, string folder, bool upload)
    {
        if (!Directory.Exists(folder)) throw new InvalidOperationException("Choose an existing folder.");
        var remote = new Dictionary<string, ObjectEntry>();
        await foreach (var e in session.ListRecursiveAsync(bucket, prefix)) if (!e.IsFolder) remote[e.Key] = e;
        return await Task.Run(() =>
        {
            static string Show(long size, DateTime? date) => $"{Format.Bytes(size)}, {date:g}";
            var result = new List<SyncItem>();
            if (upload)
            {
                foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                {
                    if (!_settings.Uploads(f.FullName)) continue;
                    var key = prefix + Path.GetRelativePath(folder, f.FullName).Replace(Path.DirectorySeparatorChar, '/');
                    var r = remote.GetValueOrDefault(key);
                    var reason = r is null ? "New" : r.Size != f.Length ? "Different size" : r.Modified?.ToUniversalTime() < f.LastWriteTimeUtc ? "Newer here" : "";
                    if (reason != "") result.Add(new(key, f.FullName, f.Length, reason, Show(f.Length, f.LastWriteTime), r is null ? "" : Show(r.Size, r.Modified?.ToLocalTime())));
                }
                return result;
            }
            foreach (var r in remote.Values)
            {
                var path = LocalPaths.ForKey(folder, r.Key[prefix.Length..]);
                if (!File.Exists(path)) result.Add(new(r.Key, path, r.Size, "Missing here", "", Show(r.Size, r.Modified?.ToLocalTime())));
            }
            return result;
        });
    }

    internal async Task SyncFolderAsync()
    {
        var (session, bucket, prefix) = (Session, Bucket, _prefix);
        List<SyncItem>? items = null;
        var direction = new ComboBox { ItemsSource = new[] { "This computer to S3: new and changed files", "S3 to this computer: missing files" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var folder = new TextBox { PlaceholderText = "Choose a folder" };
        var grid = Grid(["File", "Why", "This computer", "S3"]);
        var status = new TextBlock { Text = "Click Analyze to compare. Nothing is copied until you click Synchronize, and nothing is ever deleted." };
        void Reset() { items = null; grid.ItemsSource = null; }
        direction.SelectionChanged += (_, _) => Reset();
        folder.TextChanged += (_, _) => Reset();
        var browse = Dialogs.Button("Browse..", async () => { if (await PickTargetAsync() is { } p) folder.Text = p; }, icon: "folder");
        DockPanel.SetDock(browse, Dock.Right);
        async Task Analyze()
        {
            status.Text = "Comparing...";
            try
            {
                var (path, up) = (folder.Text?.Trim() ?? "", direction.SelectedIndex == 0);
                var found = await CompareAsync(session, bucket, prefix, path, up);
                if (path != (folder.Text?.Trim() ?? "") || up != (direction.SelectedIndex == 0)) return; // changed meanwhile
                items = found;
                grid.ItemsSource = found.Select(i => new[] { i.Key[prefix.Length..], i.Reason, i.Local, i.Remote }).ToList();
                status.Text = found.Count == 0 ? "Everything is up to date." : $"{found.Count} files to copy ({Format.Bytes(found.Sum(i => i.Size))}).";
            }
            catch (Exception e) { status.Text = S3Session.Describe(e); }
        }
        var view = new StackPanel { Spacing = 8, Children = { Dialogs.Field("Direction:", direction, ""), Dialogs.Field("Folder on this computer:", new DockPanel { Children = { browse, folder } }, $"Compared with {bucket}/{prefix}"), grid, status } };
        await Dialogs.FormAsync(this, "Folder Sync Tool", "sync", "Analyze compares the folders, Synchronize copies the files listed.", view, () =>
        {
            if (items is null) throw new InvalidOperationException("Click Analyze first.");
            QueueSync(session, bucket, items, direction.SelectedIndex == 0);
            return Task.CompletedTask;
        }, "Synchronize", 860, [Dialogs.Button("Analyze", async () => await Analyze(), icon: "scan")]);
    }

    internal void QueueSync(S3Session session, string bucket, List<SyncItem> items, bool upload)
    {
        _transfers.Add(items.Select(i => upload
            ? new TransferItem($"Sync {i.Path} to {bucket}/{i.Key}", i.Size, (p, ct) => session.UploadAsync(bucket, i.Key, i.Path, p, ct, _settings.For(bucket, i.Key))) { Kind = TransferKind.Upload }
            : new TransferItem($"Sync {bucket}/{i.Key} to {i.Path}", i.Size, (p, ct) => session.DownloadAsync(bucket, i.Key, i.Path, p, ct, null, ExistingFile.Skip)) { Kind = TransferKind.Download }));
        Log($"Folder sync: {items.Count} files");
    }
}
