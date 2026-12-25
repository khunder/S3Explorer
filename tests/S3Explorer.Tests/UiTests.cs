using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Xml.Linq;
using S3Explorer.App;
using S3Explorer.Core;
using Xunit;

namespace S3Explorer.Tests;

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App.App>().UseSkia().WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public class UiTests
{
    // Lives as long as the test process, as in Avalonia's own integration: disposing it can hang.
    private static readonly HeadlessUnitTestSession Ui = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));

    // Shows how far the test got when it hangs.
    private static void Step(string what) => File.AppendAllText(Path.Combine(TestServer.Root, "TestResults", "ui-steps.log"), $"{DateTime.Now:HH:mm:ss.fff} {what}\n");

    private static async Task WaitAsync(Func<bool> done, string what)
    {
        for (var i = 0; i < 200; i++) { if (done()) return; await Task.Delay(50); }
        Assert.Fail("Timed out waiting for: " + what);
    }

    private static IEnumerable<string> Texts(IEnumerable<object?> items) => items.OfType<MenuItem>()
        .SelectMany(m => new[] { (m.Header as TextBlock)?.Text ?? m.Header?.ToString() ?? "" }.Concat(Texts(m.Items)));

    [ServerFact]
    public async Task Main_window_browses_transfers_and_loads_plugins()
    {
        File.Delete(Path.Combine(Directory.CreateDirectory(Path.Combine(TestServer.Root, "TestResults")).FullName, "ui-steps.log"));
        using var t = new TempFolder();
        var s = new S3Session(TestServer.Account);
        var bucket = TestServer.NewName();
        await s.CreateBucketAsync(bucket);
        await s.CreateFolderAsync(bucket, "documents");
        try
        {
            File.WriteAllText(t.File("hello.txt"), "Hello from S3 Explorer");
            new AccountStore(t.File("data")).Save([TestServer.Account]);
            // The plugin as built together with these tests.
            var plugins = Path.Combine(TestServer.Root, "src", "S3Explorer.App", "bin", "Debug", "net11.0", "plugins");
            var built = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "S3Explorer.Plugin.Minio", "debug"));
            if (AppContext.BaseDirectory.StartsWith(Path.Combine(TestServer.Root, "artifacts"), StringComparison.OrdinalIgnoreCase))
            {
                plugins = Path.Combine(TestServer.Root, "artifacts", "test-plugins"); // a loaded plugin stays locked, so not in the temporary folder
                var target = Directory.CreateDirectory(Path.Combine(plugins, "S3Explorer.Plugin.Minio")).FullName;
                foreach (var f in Directory.GetFiles(built)) File.Copy(f, Path.Combine(target, Path.GetFileName(f)), true);
            }

            await Ui.Dispatch(async () =>
            {
                Step("construct");
                var w = new MainWindow(t.File("data"), plugins);
                Step("show");
                w.Show();
                T Find<T>(string name) where T : Control => w.FindControl<T>(name) ?? throw new Exception(name);
                var (buckets, files, details) = (Find<ListBox>("Buckets"), Find<DataGrid>("Files"), Find<TabControl>("Details"));

                Step("menus");
                var menu = Texts(Find<Menu>("MainMenu").Items).ToList();
                Assert.Contains("Edit Bucket Policy..", menu);
                Assert.DoesNotContain(menu, m => m.Contains("Pro Version") || m.Contains("Upgrade"));
                Assert.Contains(details.Items.OfType<TabItem>(), i => i.Header as string == "MinIO");

                // Nothing is selected yet, so commands without a target are off.
                MenuItem Item(string top, string text) => Find<Menu>("MainMenu").Items.OfType<MenuItem>().Single(m => m.Header as string == top).Items.OfType<MenuItem>().First(m => ((TextBlock)m.Header!).Text == text);
                bool On(string top, string text) => Item(top, text).IsEnabled;
                Assert.False(On("Buckets", "Edit Bucket Policy.."));
                Assert.False(On("Files", "Upload file(s)"));
                Assert.True(On("Accounts", "Add new account.."));
                Assert.False(Find<Button>("DeleteButton").IsEnabled);
                Step("wait buckets");
                await WaitAsync(() => buckets.ItemsSource is IEnumerable<string> b && b.Contains(bucket), "buckets");
                await WaitAsync(() => !Texts(Find<Menu>("MainMenu").Items).Contains("CORS Configuration.."), "server recognised");
                Assert.Equal("test", w.Title);
                Assert.Equal("minio", new AccountStore(t.File("data")).Load().Single().Type);
                menu = Texts(Find<Menu>("MainMenu").Items).ToList();
                Assert.Contains("Edit Bucket Policy..", menu);
                Assert.DoesNotContain(menu, m => m is "Edit Permissions (ACL)" or "Transfer Acceleration.." or "GLACIER");
                Assert.False(Find<TabItem>("PermissionsTab").IsVisible);
                Step("select bucket");
                buckets.SelectedItem = bucket;
                IEnumerable<FileRow> Rows() => files.ItemsSource?.OfType<FileRow>() ?? [];
                await WaitAsync(() => Rows().Any(r => r.Name == "documents/"), "folder");

                Assert.True(On("Buckets", "Edit Bucket Policy.."));
                Assert.True(On("Files", "Upload file(s)"));
                Assert.False(On("Files", "Rename.."));
                Assert.False(On("Files", "Paste"));
                File.WriteAllText(t.File("table.csv"), "name,size\n\"a, b\",1\nc,2\n");
                Step("upload");
                await w.UploadPathsAsync([t.File("hello.txt"), t.File("table.csv")]);
                await WaitAsync(() => Rows().Any(r => r.Name == "hello.txt"), "uploaded file");

                Step("select file");
                files.SelectedItem = Rows().Single(r => r.Name == "hello.txt");
                details.SelectedItem = Find<TabItem>("PreviewTab");
                await WaitAsync(() => Find<TextBox>("PreviewText").Text == "Hello from S3 Explorer", "preview");

                Assert.True(On("Files", "Rename.."));
                Assert.True(Find<Button>("DeleteButton").IsEnabled);
                files.SelectedItem = Rows().Single(r => r.Name == "table.csv");
                var table = Find<DataGrid>("PreviewTable");
                await WaitAsync(() => table.IsVisible && table.ItemsSource?.Cast<object>().Count() == 2, "table preview");
                await Task.Delay(100);
                Save(w, "preview-table.png");
                files.SelectedItem = Rows().Single(r => r.Name == "hello.txt");
                await WaitAsync(() => Find<TextBox>("PreviewText").Text == "Hello from S3 Explorer", "preview again");
                Step("download");
                await w.DownloadAsync(s, bucket, "", w.Selected, t.File("out"));
                await WaitAsync(() => File.Exists(Path.Combine(t.File("out"), "hello.txt")), "download");

                Step("capture");
                Save(w, "main-preview.png");
                details.SelectedItem = Find<TabItem>("TasksTab");
                await Task.Delay(300);
                Save(w, "main-tasks.png");
                Step("minio");
                var minio = details.Items.OfType<TabItem>().Single(i => i.Header as string == "MinIO");
                details.SelectedItem = minio;
                await (Task)minio.Content!.GetType().GetMethod("LoadAsync")!.Invoke(minio.Content, null)!;
                Save(w, "main-minio.png");
                Step("headers tab");
                details.SelectedItem = Find<TabItem>("HeadersTab");
                var headers = Find<DataGrid>("Headers");
                await WaitAsync(() => headers.ItemsSource?.OfType<PairRow>().Any(p => p.Name == "Content-Type") == true, "headers");
                Save(w, "main-headers.png");
                details.SelectedItem = Find<TabItem>("PermissionsTab");
                await WaitAsync(() => Find<DataGrid>("Permissions").ItemsSource?.OfType<PermissionRow>().Any(p => p.User == "Owner" && p.FullControl) == true, "permissions");
                Save(w, "main-permissions.png");

                Step("cut and paste");
                await w.ClipAsync(cut: true);
                await w.NavigateAsync(bucket, "documents/");
                await w.PasteAsync();
                await WaitAsync(() => Rows().Any(r => r.Key == "documents/hello.txt"), "pasted file");
                Assert.False(await s.ExistsAsync(bucket, "hello.txt"));

                Step("menus");
                List<string> Disabled(IEnumerable<object?> items) => items.OfType<MenuItem>().SelectMany(m => m.IsEnabled ? Disabled(m.Items) : [((TextBlock)m.Header!).Text!]).ToList();
                File.WriteAllLines(Path.Combine(TestServer.Root, "TestResults", "disabled-menu-items.txt"), Disabled(Find<Menu>("MainMenu").Items).Distinct());
                var noIcon = Find<Menu>("MainMenu").Items.OfType<MenuItem>().SelectMany(m => m.Items.OfType<MenuItem>()).Where(m => m.Icon is null).Select(m => ((TextBlock)m.Header!).Text).ToList();
                Assert.Equal(["No plugin commands"], noIcon);
                ShowGallery(w);
                Step("dialogs");
                await ShotAsync(w, "dialog-account.png", () => Dialogs.EditAccountAsync(w, TestServer.Account, []));
                await ShotAsync(w, "dialog-accounts.png", () => Dialogs.ManageAccountsAsync(w, [TestServer.Account], () => { }));
                await ShotAsync(w, "dialog-options.png", w.OptionsAsync);
                await ShotAsync(w, "dialog-options-errors.png", w.OptionsAsync, d => Descendants<TabControl>(d).Single().SelectedIndex = 6);
                await ShotAsync(w, "dialog-headers.png", w.HeaderRulesAsync);
                await ShotAsync(w, "dialog-newbucket.png", w.NewBucketAsync);
                await ShotAsync(w, "dialog-sync.png", w.SyncFolderAsync);
                await ShotAsync(w, "dialog-uploads.png", w.PendingUploadsAsync);
                foreach (var c in new[] { BucketConfig.Lifecycle, BucketConfig.Cors, BucketConfig.Website, BucketConfig.Encryption, BucketConfig.Logging, BucketConfig.Acl, BucketConfig.Policy, BucketConfig.Replication, BucketConfig.Tags })
                    await ShotAsync(w, $"dialog-{c.Resource}.png", () => w.EditConfigAsync(c));

                Step("save a form");
                await UseAsync(w, () => w.EditConfigAsync(BucketConfig.Versioning), async d =>
                {
                    Descendants<CheckBox>(d).Single().IsChecked = true;
                    Click(d, "Save");
                    await WaitAsync(() => w.OwnedWindows.Count == 0, "versioning saved");
                });
                Assert.Contains("Enabled", await s.GetConfigAsync(bucket, BucketConfig.Versioning));

                Step("form problem");
                await UseAsync(w, w.NewBucketAsync, async d =>
                {
                    var name = Descendants<TextBox>(d).First();
                    name.Text = "Not Valid";
                    Click(d, "Create new bucket");
                    await WaitAsync(() => Descendants<TextBlock>(d).Any(b => b.Text == "This is not a valid bucket name."), "problem shown");
                    Assert.Equal("Not Valid", name.Text);
                    Assert.True(d.IsVisible);
                    d.Close();
                });

                Step("options");
                await UseAsync(w, w.OptionsAsync, async d => { Click(d, "Save changes"); await WaitAsync(() => w.OwnedWindows.Count == 0, "options saved"); });
                Assert.True(File.Exists(Path.Combine(t.File("data"), "settings.json")));

                Step("sync");
                Directory.CreateDirectory(t.File("sync/sub"));
                File.WriteAllText(t.File("sync/sub/a.txt"), "a");
                File.WriteAllText(t.File("sync/b.txt"), "b");
                var plan = await w.CompareAsync(s, bucket, "synced/", t.File("sync"), true);
                Assert.Equal(["synced/b.txt", "synced/sub/a.txt"], plan.Select(i => i.Key).Order());
                Assert.All(plan, i => Assert.Equal("New", i.Reason));
                Assert.False(await s.ExistsAsync(bucket, "synced/b.txt")); // comparing changes nothing
                w.QueueSync(s, bucket, plan, true);
                for (var i = 0; i < 100 && plan.Count > 0; i++) { await Task.Delay(50); plan = await w.CompareAsync(s, bucket, "synced/", t.File("sync"), true); }
                Assert.Empty(plan);
                Directory.CreateDirectory(t.File("back"));
                plan = await w.CompareAsync(s, bucket, "synced/", t.File("back"), false);
                Assert.Equal(2, plan.Count);
                w.QueueSync(s, bucket, plan, false);
                await WaitAsync(() => File.Exists(t.File("back/sub/a.txt")) && File.Exists(t.File("back/b.txt")), "synced back");
                Step("close");
                w.Close();
                Step("closed");
                return true;
            }, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.ForceYielding); // continue off the UI thread
        }
        finally
        {
            foreach (var v in (await s.GetVersionsAsync(bucket, "")).Versions) await s.DeleteVersionAsync(bucket, v.Key, v.VersionId);
            await s.DeleteBucketAsync(bucket);
        }
    }

    private static IEnumerable<T> Descendants<T>(Window w) where T : Control => w.GetVisualDescendants().OfType<T>();

    private static void Click(Window w, string text) => Descendants<Button>(w)
        .Single(b => b.Content as string == text || (b.Content as Control)?.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == text) == true)
        .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    private static async Task UseAsync(Window owner, Func<Task> open, Func<Window, Task> use)
    {
        var task = open();
        await WaitAsync(() => owner.OwnedWindows.Count > 0 || task.IsFaulted, "dialog");
        if (task.IsFaulted) await task;
        await Task.Delay(100);
        await use(owner.OwnedWindows[^1]);
        await task;
    }

    /// <summary>Opens a dialog, saves a picture of it and closes it without saving.</summary>
    private static Task ShotAsync(Window owner, string name, Func<Task> open, Action<Window>? prepare = null) => UseAsync(owner, open, d =>
    {
        Step(name);
        prepare?.Invoke(d);
        Save(d, name);
        d.Close();
        return Task.CompletedTask;
    });

    private const string X = "xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"";

    /// <summary>Two windows with their own accounts files read in one process, as two running copies of the app would.</summary>
    [ServerFact]
    public async Task Buckets_and_files_are_pasted_in_another_window()
    {
        using var t = new TempFolder();
        var (s, other) = (new S3Session(TestServer.Account), new S3Session(TestServer.Second));
        var bucket = TestServer.NewName();
        await s.CreateBucketAsync(bucket);
        try
        {
            await s.CreateFolderAsync(bucket, "docs");
            File.WriteAllText(t.File("f"), "hello");
            await s.UploadAsync(bucket, "docs/a.txt", t.File("f"), new Progress<long>(), default);
            await s.UploadAsync(bucket, "b.png", t.File("f"), new Progress<long>(), default);
            new AccountStore(t.File("data")).Save([TestServer.Account, TestServer.Second]);
            await Ui.Dispatch(async () =>
            {
                MainWindow Open() { var w = new MainWindow(t.File("data"), ""); w.Show(); return w; }
                List<string> Buckets(MainWindow w) => (w.FindControl<ListBox>("Buckets")!.ItemsSource as IEnumerable<string>)?.ToList() ?? [];
                List<FileRow> Rows(MainWindow w) => w.FindControl<DataGrid>("Files")!.ItemsSource?.OfType<FileRow>().ToList() ?? [];
                var (a, b) = (Open(), Open());
                await WaitAsync(() => Buckets(a).Contains(bucket) && Buckets(b).Contains(bucket), "both windows connected");
                await b.ConnectAsync(TestServer.Second);
                Assert.Equal("second", b.Title);
                Assert.DoesNotContain(bucket, Buckets(b));

                await a.NavigateAsync(bucket, "");
                await a.ClipBucketAsync();
                Save(a, "table-files.png");
                await UseAsync(b, () => b.PasteAsync(), d =>
                {
                    Assert.Contains(Descendants<TextBlock>(d), x => x.Text?.Contains("will be created") == true);
                    Click(d, "Copy");
                    return Task.CompletedTask;
                });
                Assert.Contains(bucket, Buckets(b));
                for (var i = 0; i < 100 && !(await other.ExistsAsync(bucket, "docs/a.txt") && await other.ExistsAsync(bucket, "b.png")); i++) await Task.Delay(50);
                Assert.True(await other.ExistsAsync(bucket, "docs/a.txt"));
                Assert.True(await s.ExistsAsync(bucket, "docs/a.txt"));

                // Files: a folder is moved into a folder of the other account.
                var files = a.FindControl<DataGrid>("Files")!;
                files.SelectedItem = Rows(a).Single(r => r.Name == "docs/");
                await a.ClipAsync(cut: true);
                await b.NavigateAsync(bucket, "in/");
                await b.PasteAsync();
                for (var i = 0; i < 100 && await s.ExistsAsync(bucket, "docs/a.txt"); i++) await Task.Delay(50);
                Assert.True(await other.ExistsAsync(bucket, "in/docs/a.txt"));
                Assert.False(await s.ExistsAsync(bucket, "docs/a.txt"));

                // Pasting a bucket where it came from is refused.
                await a.ClipBucketAsync();
                await Assert.ThrowsAsync<InvalidOperationException>(() => a.PasteAsync());

                // An account added in one window is not lost when the other one saves.
                var third = TestServer.Second;
                third.Name = "third";
                var store = new AccountStore(t.File("data"));
                store.Save([.. store.Load(), third]);
                var untyped = b.ConnectAsync(TestServer.Account); // detection saves the accounts
                await untyped;
                Assert.Contains("third", store.Load().Select(x => x.Name));
                a.Close();
                b.Close();
                return true;
            }, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        }
        finally
        {
            foreach (var x in new[] { s, other })
            {
                if (!(await x.ListBucketsAsync()).Contains(bucket)) continue;
                await foreach (var e in x.ListRecursiveAsync(bucket, "")) await x.DeleteAsync(bucket, [e.Key]);
                await x.DeleteBucketAsync(bucket);
            }
        }
    }

    [ServerFact]
    public Task Menus_follow_the_provider() => Ui.Dispatch(async () =>
    {
        using var t = new TempFolder();
        foreach (var provider in Providers.All)
        {
            var account = TestServer.Account; // the type alone decides, so one server is enough
            account.Type = provider.Id;
            Directory.CreateDirectory(t.File(provider.Id));
            var w = new MainWindow(t.File(provider.Id), "");
            w.Show();
            await w.ConnectAsync(account);
            var menu = Texts(w.FindControl<Menu>("MainMenu")!.Items).ToList();
            foreach (var (text, feature) in new[] { ("Edit Versioning Settings..", "versioning"), ("Edit Permissions (ACL)", "acl"), ("CORS Configuration..", "cors"), ("Transfer Acceleration..", "acceleration"), ("Default Object Tags..", "tags"), ("CloudFront Manager..", "cloudFront") })
                Assert.True(menu.Contains(text) == provider.Has(feature), $"{provider.Id}: {text}");
            foreach (var top in w.FindControl<Menu>("MainMenu")!.Items.OfType<MenuItem>().Where(m => m.Header is "Buckets" or "Files" or "Tools"))
            {
                var kinds = top.Items.Select(i => i is Separator).ToList();
                Assert.False(kinds[0] || kinds[^1] || kinds.Zip(kinds.Skip(1)).Any(p => p.First && p.Second), $"{provider.Id}: stray separator");
            }
            if (provider.Id == "garage") await ShotAsync(w, "dialog-account-garage.png", () => Dialogs.EditAccountAsync(w, account, []));
            w.Close();
        }
        return true;
    }, CancellationToken.None);

    [ServerFact]
    public Task Accounts_open_in_their_own_window_and_can_be_duplicated() => Ui.Dispatch(async () =>
    {
        using var t = new TempFolder();
        var store = new AccountStore(t.File("data"));
        store.Save([TestServer.Account, TestServer.Second]);
        var started = new List<string[]>();
        MainWindow Open(params string[] start) { var x = new MainWindow(t.File("data"), "", start) { StartCopy = started.Add }; x.Show(); return x; }
        var w = Open();
        await WaitAsync(() => w.Title == "test" && store.Load()[0].Type == "minio", "connected");
        MenuItem Entry(string text) => w.FindControl<Menu>("MainMenu")!.Items.OfType<MenuItem>().First().Items.OfType<MenuItem>().First(m => ((TextBlock)m.Header!).Text == text);
        Entry("second").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await WaitAsync(() => started.Count == 1, "new window");
        Assert.Equal(["second", "", ""], started[0]);
        Assert.Equal("test", w.Title);
        Entry("● test").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); // the current account only reconnects
        await Task.Delay(200);
        Assert.Single(started);
        var second = Open(started[0]);
        await WaitAsync(() => second.Title == "second", "the chosen account");
        second.Close();
        var unknown = Open("gone");
        await Task.Delay(300);
        Assert.NotEqual("test", unknown.Title); // never another account than the one asked for
        unknown.Close();

        var accounts = store.Load();
        await UseAsync(w, () => Dialogs.ManageAccountsAsync(w, accounts, () => store.Save(accounts)), async d =>
        {
            Button Duplicate() => Descendants<Button>(d).Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Duplicate");
            var grid = Descendants<DataGrid>(d).Single();
            Assert.False(Duplicate().IsEnabled);
            for (var i = 0; i < 2; i++)
            {
                grid.SelectedIndex = 0;
                await UseAsync(d, () => { Click(d, "Duplicate"); return Task.CompletedTask; }, async e =>
                {
                    if (i == 0) Save(e, "dialog-duplicate.png");
                    Click(e, "Save changes");
                    await WaitAsync(() => accounts.Count == 3 + i, "duplicate saved");
                });
            }
            Save(d, "dialog-accounts-duplicated.png");
            d.Close();
        });
        var saved = store.Load();
        Assert.Equal(["test", "second", "test (copy)", "test (copy 2)"], saved.Select(a => a.Name));
        Assert.Equal((saved[0].Endpoint, saved[0].AccessKey, saved[0].SecretKey, saved[0].Type), (saved[2].Endpoint, saved[2].AccessKey, saved[2].SecretKey, saved[2].Type));
        w.Close();
        return true;
    }, CancellationToken.None);

    [ServerFact]
    public Task Deleting_a_full_bucket_warns_and_needs_its_name() => Ui.Dispatch(async () =>
    {
        using var t = new TempFolder();
        var s = new S3Session(TestServer.Account);
        var bucket = TestServer.NewName();
        await s.CreateBucketAsync(bucket);
        await s.CreateFolderAsync(bucket, "docs");
        new AccountStore(t.File("data")).Save([TestServer.Account]);
        var w = new MainWindow(t.File("data"), "");
        w.Show();
        await WaitAsync(() => (w.FindControl<ListBox>("Buckets")!.ItemsSource as IEnumerable<string>)?.Contains(bucket) == true, "buckets");
        await w.NavigateAsync(bucket, "");
        await UseAsync(w, w.DeleteBucketAsync, async d =>
        {
            Assert.Contains(Descendants<TextBlock>(d), x => x.Text?.Contains("is not empty") == true && x.Text.Contains("1 file "));
            Save(d, "dialog-delete-bucket.png");
            Descendants<TextBox>(d).Single().Text = "wrong";
            Click(d, "Delete everything");
            await WaitAsync(() => Descendants<TextBlock>(d).Any(x => x.Text?.Contains("Nothing was deleted") == true), "refused");
            Click(d, "Cancel");
        });
        Assert.True(await s.ExistsAsync(bucket, "docs/"));
        await UseAsync(w, w.DeleteBucketAsync, async d =>
        {
            Descendants<TextBox>(d).Single().Text = bucket;
            Click(d, "Delete everything");
            await WaitAsync(() => w.OwnedWindows.Count == 0, "deleted");
        });
        Assert.DoesNotContain(bucket, await s.ListBucketsAsync());
        Assert.DoesNotContain(bucket, (IEnumerable<string>)w.FindControl<ListBox>("Buckets")!.ItemsSource!);
        w.Close();
        return true;
    }, CancellationToken.None);

    [ServerFact]
    public Task Provider_features_are_chosen_in_the_options() => Ui.Dispatch(async () =>
    {
        using var t = new TempFolder();
        new AccountStore(t.File("data")).Save([TestServer.Account]);
        var w = new MainWindow(t.File("data"), "");
        w.Show();
        try
        {
            List<string> Menu() => Texts(w.FindControl<Menu>("MainMenu")!.Items).ToList();
            await WaitAsync(() => !Menu().Contains("CORS Configuration.."), "server recognised");
            CheckBox Box(Window d, string id) => Descendants<CheckBox>(d).Single(b => b.Tag as string == id);
            async Task Options(Func<Window, Task> use) => await UseAsync(w, w.OptionsAsync, async d =>
            {
                Descendants<TabControl>(d).Single().SelectedIndex = 8;
                await Task.Delay(100);
                await use(d);
                Click(d, "Save changes");
                await WaitAsync(() => w.OwnedWindows.Count == 0, "options saved");
            });
            await Options(d => { Save(d, "dialog-options-providers.png"); return Task.CompletedTask; });
            Assert.False(File.Exists(t.File("data/providers.json"))); // nothing was changed
            await Options(d =>
            {
                Assert.True(Box(d, "policy").IsChecked);
                (Box(d, "cors").IsChecked, Box(d, "versioning").IsChecked) = (true, false);
                return Task.CompletedTask;
            });
            Assert.Contains("CORS Configuration..", Menu());
            Assert.DoesNotContain("Edit Versioning Settings..", Menu());
            Assert.False(w.FindControl<TabItem>("VersionsTab")!.IsVisible);
            await Options(d => { Click(d, "Restore defaults"); return Task.CompletedTask; });
            Assert.DoesNotContain("CORS Configuration..", Menu());
            Assert.Contains("Edit Versioning Settings..", Menu());
        }
        finally { w.Close(); Providers.Load(t.File("none")); }
        return true;
    }, CancellationToken.None);

    /// <summary>Opening a form and saving it unchanged must not change the setting, including parts the form does not show.</summary>
    [Fact]
    public Task Forms_keep_what_they_do_not_show() => Ui.Dispatch(() =>
    {
        (BucketConfig Config, string Xml)[] samples =
        [
            (BucketConfig.Versioning, $"<VersioningConfiguration {X}><Status>Enabled</Status><MfaDelete>Disabled</MfaDelete></VersioningConfiguration>"),
            (BucketConfig.PublicAccess, BucketConfig.PublicAccess.Template), (BucketConfig.Ownership, BucketConfig.Ownership.Template),
            (BucketConfig.Encryption, $"<ServerSideEncryptionConfiguration {X}><Rule><ApplyServerSideEncryptionByDefault><SSEAlgorithm>aws:kms</SSEAlgorithm><KMSMasterKeyID>k</KMSMasterKeyID></ApplyServerSideEncryptionByDefault><BucketKeyEnabled>true</BucketKeyEnabled></Rule></ServerSideEncryptionConfiguration>"),
            (BucketConfig.Logging, $"<BucketLoggingStatus {X}><LoggingEnabled><TargetBucket>logs</TargetBucket><TargetGrants><Grant /></TargetGrants><TargetPrefix>a/</TargetPrefix></LoggingEnabled></BucketLoggingStatus>"),
            (BucketConfig.Website, $"<WebsiteConfiguration {X}><IndexDocument><Suffix>i.html</Suffix></IndexDocument><ErrorDocument><Key>e.html</Key></ErrorDocument><RoutingRules><RoutingRule /></RoutingRules></WebsiteConfiguration>"),
            (BucketConfig.ObjectLock, BucketConfig.ObjectLock.Template), (BucketConfig.Tags, BucketConfig.Tags.Template), (BucketConfig.Cors, BucketConfig.Cors.Template),
            (BucketConfig.Lifecycle, $"<LifecycleConfiguration {X}><Rule><ID>x</ID><Filter><And><Prefix>p</Prefix><Tag><Key>k</Key><Value>v</Value></Tag></And></Filter><Status>Enabled</Status><Expiration><Date>2030-01-01T00:00:00Z</Date></Expiration></Rule></LifecycleConfiguration>"),
            (BucketConfig.Replication, $"<ReplicationConfiguration {X}><Role>r</Role><Rule><ID>x</ID><Priority>1</Priority><Filter><Prefix>p</Prefix></Filter><Status>Disabled</Status><Destination><Bucket>arn:aws:s3:::b</Bucket><StorageClass>STANDARD_IA</StorageClass></Destination><DeleteMarkerReplication><Status>Disabled</Status></DeleteMarkerReplication></Rule></ReplicationConfiguration>"),
        ];
        foreach (var (config, xml) in samples)
        {
            var saved = XElement.Parse(BucketForms.For(config, xml)!.Read()!.ToString()); // as it is sent
            Assert.True(XNode.DeepEquals(XElement.Parse(xml), saved), $"{config.Resource}: {saved}");
        }
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task A_lifecycle_rule_can_be_edited() => Ui.Dispatch(async () =>
    {
        var owner = new Window();
        owner.Show();
        var old = XElement.Parse($"<Rule {X}><ID>x</ID><Filter><Prefix>p/</Prefix></Filter><Status>Enabled</Status><Transition><Days>5</Days><StorageClass>MYTIER</StorageClass></Transition></Rule>");
        XElement? result = null;
        await UseAsync(owner, async () => result = await BucketForms.EditLifecycleRule(owner, old, 1), d =>
        {
            var boxes = Descendants<TextBox>(d).Where(b => b.TemplatedParent is not ComboBox).ToList(); // name, prefix, move, delete, old versions, uploads
            boxes[3].Text = "zero";
            Click(d, "OK");
            Assert.True(d.IsVisible); // refused
            boxes[3].Text = "30";
            Click(d, "OK");
            return Task.CompletedTask;
        });
        XNamespace ns = "http://s3.amazonaws.com/doc/2006-03-01/";
        Assert.Equal("30", result!.Element(ns + "Expiration")!.Element(ns + "Days")!.Value);
        Assert.Equal("MYTIER", result.Element(ns + "Transition")!.Element(ns + "StorageClass")!.Value);
        Assert.Null(old.Element(ns + "Expiration")); // the original is untouched until saved
        owner.Close();
        return true;
    }, CancellationToken.None);

    /// <summary>All icons, plus the Buckets and Files commands as they appear in the menus.</summary>
    private static void ShowGallery(MainWindow main)
    {
        var icons = new WrapPanel { Width = 900 };
        foreach (var n in Icons.Names) icons.Children.Add(new StackPanel { Width = 90, Margin = new(5), Children = { Icons.Image(n, 32), new TextBlock { Text = n, FontSize = 11, TextAlignment = Avalonia.Media.TextAlignment.Center } } });
        var menus = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 20 };
        foreach (var top in main.FindControl<Menu>("MainMenu")!.Items.OfType<MenuItem>().Where((_, i) => i is 1 or 2 or 4))
        {
            var column = new StackPanel { Width = 290 };
            foreach (var m in top.Items)
                column.Children.Add(m is MenuItem item
                    ? new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Margin = new(2), Opacity = item.IsEnabled ? 1 : 0.4,
                        Children = { new Image { Source = (item.Icon as Image)?.Source, Width = 16, Height = 16 }, new TextBlock { Text = ((TextBlock)item.Header!).Text } } }
                    : new Border { Height = 1, Background = Avalonia.Media.Brushes.LightGray });
            menus.Children.Add(column);
        }
        var g = new Window { Width = 960, Height = 1300, Content = new StackPanel { Margin = new(10), Spacing = 10, Children = { icons, menus } } };
        g.Show();
        Save(g, "icons.png");
        g.Close();
    }

    private static void Save(Window w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var folder = Directory.CreateDirectory(Path.Combine(TestServer.Root, "TestResults")).FullName;
        w.CaptureRenderedFrame()!.Save(Path.Combine(folder, name));
    }
}
