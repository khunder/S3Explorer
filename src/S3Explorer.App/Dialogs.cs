using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using S3Explorer.Core;

namespace S3Explorer.App;

internal static class Dialogs
{
    public static async Task<bool> ConfirmAsync(Window owner, string title, string message, string action = "OK") =>
        await ShowAsync<bool?>(owner, title, Text(message), w => [Button(action, () => w.Close(true)), Cancel(w)]) == true;

    public static Task MessageAsync(Window owner, string title, string message) =>
        ShowAsync<object?>(owner, title, Text(message), w => [Cancel(w, "Close")]);

    public static Task<string?> PromptAsync(Window owner, string title, string label, string initial = "", bool secret = false)
    {
        var box = new TextBox { Text = initial, PasswordChar = secret ? '●' : default };
        return ShowAsync<string?>(owner, title, new StackPanel { Spacing = 6, Children = { Text(label), box } },
            w => [Button("OK", () => w.Close(box.Text?.Trim()), isDefault: true), Cancel(w)], box);
    }

    public static Task ShowTextAsync(Window owner, string title, string text)
    {
        var box = new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 300 };
        return ShowAsync<object?>(owner, title, box, w =>
        [
            Button("Copy", async () => { if (w.Clipboard is { } c) await c.SetTextAsync(text); }), Cancel(w, "Close"),
        ]);
    }

    /// <summary>Returns true when the account was changed. The account is only modified on Save.</summary>
    public static async Task<bool> EditAccountAsync(Window owner, Account account, IEnumerable<string> otherNames, string? title = null)
    {
        title ??= account.Name == "" ? "Add New Account" : "Edit Account";
        var name = new TextBox { Text = account.Name };
        var type = new ComboBox
        {
            ItemsSource = Providers.All, SelectedItem = account.Provider, HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Provider>((p, _) => p is null ? null : Icons.Label(p.Icon, p.Name, 20)),
        };
        Provider Chosen() => type.SelectedItem as Provider ?? account.Provider;
        var endpoint = new TextBox { Text = account.Endpoint.Contains("://") ? account.Endpoint[(account.Endpoint.IndexOf("://") + 3)..] : account.Endpoint };
        var key = new TextBox { Text = account.AccessKey };
        var secret = new TextBox { Text = account.SecretKey, PasswordChar = '●' };
        var secure = new CheckBox { Content = "Use secure transfer (SSL/TLS)", IsChecked = !account.Endpoint.StartsWith("http://") };
        var region = new TextBox { Text = account.Region };
        var pathStyle = new CheckBox { Content = "Path-style addressing (usual for servers other than Amazon S3)", IsChecked = account.PathStyle };
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
        var endpointField = Field("API endpoint:", endpoint, "Host and port from your storage provider, for example 127.0.0.1:9000");
        var secureField = Field(null, secure, "Without this, data is sent to the storage unencrypted.");
        void ShowType()
        {
            endpointField.IsVisible = secureField.IsVisible = pathStyle.IsVisible = Chosen().Id != Providers.Aws;
            endpoint.PlaceholderText = Chosen().Endpoint;
            if (Chosen().Id == "garage" && region.Text == "us-east-1") region.Text = "garage";
        }
        type.SelectionChanged += (_, _) => ShowType();
        ShowType();
        var form = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Title(account.Name == "" ? "account" : account.Provider.Icon, title, "Enter the account details and click Save changes"),
                Field("Display name:", name, "Any name you like."), Field("Account type:", type, "The kind of storage to connect to."), endpointField,
                Field("Access Key ID:", key, "Identifies you to the storage."),
                Field("Secret Access Key:", secret, OperatingSystem.IsWindows() ? "Saved encrypted for your Windows user." : "Kept in memory only on this system. Enter it again after a restart."),
                secureField,
                new Expander { Header = "Advanced settings", HorizontalAlignment = HorizontalAlignment.Stretch, Content = new StackPanel { Spacing = 6, Children = { Field("Region:", region, "Usually us-east-1. For Garage, use the s3_region of the server, which is garage by default."), pathStyle } } },
                error,
            },
        };
        var taken = otherNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return await ShowAsync<bool?>(owner, title, form, w =>
        [
            Button("Save changes", () =>
            {
                static string V(TextBox b) => b.Text?.Trim() ?? "";
                var host = V(endpoint).TrimEnd('/');
                if (host.Contains("://")) host = host[(host.IndexOf("://") + 3)..];
                var url = Chosen().Id == Providers.Aws ? "" : (secure.IsChecked == true ? "https://" : "http://") + host;
                error.Text = V(name) == "" ? "Enter a display name."
                    : taken.Contains(V(name)) ? "Another account has this name."
                    : url != "" && (host == "" || !Uri.TryCreate(url, UriKind.Absolute, out _)) ? "Enter the API endpoint, for example 127.0.0.1:9000."
                    : V(region) == "" ? "Enter a region."
                    : V(key) == "" || V(secret) == "" ? "Enter both keys." : "";
                if (error.Text != "") return;
                (account.Name, account.Endpoint, account.Region) = (V(name), url, V(region));
                (account.AccessKey, account.SecretKey, account.PathStyle) = (V(key), V(secret), pathStyle.IsChecked == true);
                account.Type = Chosen().Id;
                w.Close(true);
            }, isDefault: true, icon: "check"), Cancel(w),
        ], name, 560) == true;
    }

    /// <summary>Large icon, title and one line of explanation at the top of a form.</summary>
    internal static Control Title(string icon, string title, string text) => new StackPanel
    {
        Spacing = 10,
        Children =
        {
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { Icons.Image(icon, 44), new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.Bold }, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 620 } } } } },
            new Border { Height = 1, Background = Brushes.Silver },
        },
    };

    /// <summary>A label, an input and a grey hint below it.</summary>
    internal static Control Field(string? label, Control input, string hint)
    {
        var panel = new StackPanel { Spacing = 3 };
        if (label is not null) panel.Children.Add(new TextBlock { Text = label });
        panel.Children.Add(input);
        if (hint != "") panel.Children.Add(new TextBlock { Text = hint, Foreground = Brushes.Gray, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        return panel;
    }

    /// <summary>Changes are saved as soon as each account is added, edited or removed.</summary>
    public static async Task ManageAccountsAsync(Window owner, List<Account> accounts, Action save)
    {
        var grid = new DataGrid { Height = 260, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, GridLinesVisibility = DataGridGridLinesVisibility.All };
        grid.Columns.Add(new DataGridTemplateColumn { Header = "Account name", Width = new DataGridLength(1, DataGridLengthUnitType.Star), CellTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string[]>((a, _) => a is null ? null : new StackPanel { Orientation = Orientation.Horizontal, Margin = new(5, 0), Children = { Icons.Image(a[4]), new TextBlock { Text = a[0], VerticalAlignment = VerticalAlignment.Center } } }) });
        string[] columns = ["Account name", "Account type", "Endpoint", "Access key"];
        for (var i = 1; i < columns.Length; i++) grid.Columns.Add(new DataGridTextColumn { Header = columns[i], Binding = new Avalonia.Data.ReflectionBinding($"[{i}]"), CanUserSort = false, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        void Show() => grid.ItemsSource = accounts.Select(a => new[] { a.Name, a.Provider.Name, a.Endpoint, a.AccessKey, a.Provider.Icon }).ToList();
        void Refresh() { save(); Show(); }
        Account? Selected() => grid.SelectedIndex >= 0 && grid.SelectedIndex < accounts.Count ? accounts[grid.SelectedIndex] : null;
        Window Top() => (Window)TopLevel.GetTopLevel(grid)!;
        var add = Button("Add", async () =>
        {
            var a = new Account();
            if (await EditAccountAsync(Top(), a, accounts.Select(x => x.Name))) { accounts.Add(a); Refresh(); }
        }, icon: "add");
        var edit = Button("Edit", async () => { if (Selected() is { } a && await EditAccountAsync(Top(), a, accounts.Where(x => x != a).Select(x => x.Name))) Refresh(); }, icon: "pencil");
        var duplicate = Button("Duplicate", async () =>
        {
            if (Selected() is not { } a) return;
            bool Taken(string n) => accounts.Any(x => x.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
            var name = $"{a.Name} (copy)";
            for (var i = 2; Taken(name); i++) name = $"{a.Name} (copy {i})";
            var copy = a.Copy(name);
            if (!await EditAccountAsync(Top(), copy, accounts.Select(x => x.Name), "Duplicate Account")) return;
            accounts.Add(copy);
            Refresh();
            grid.SelectedIndex = accounts.IndexOf(copy);
        }, icon: "copy");
        var remove = Button("Delete", async () =>
        {
            if (Selected() is { } a && await ConfirmAsync(Top(), "Remove account", $"Remove \"{a.Name}\" from this app? Nothing on the server changes.", "Remove")) { accounts.Remove(a); Refresh(); }
        }, icon: "delete");
        void Gate() => edit.IsEnabled = duplicate.IsEnabled = remove.IsEnabled = Selected() is not null;
        grid.SelectionChanged += (_, _) => Gate();
        Show();
        Gate();
        await FormAsync(owner, "Storage Accounts", "users", "Add, edit, duplicate or delete accounts", grid, null, width: 760, extras: [add, edit, duplicate, remove]);
    }

    /// <summary>
    /// A form with a title area. It stays open and shows the problem when saving fails, so nothing typed is lost.
    /// Without a save action it only has a Close button. Returns true when saved.
    /// </summary>
    public static async Task<bool> FormAsync(Window owner, string title, string icon, string hint, Control view, Func<Task>? save, string saveText = "Save changes", double width = 560, IReadOnlyList<Control>? extras = null, Control? focus = null)
    {
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
        var body = new StackPanel { Spacing = 12, Children = { Title(icon, title, hint), view, error } };
        return await ShowAsync<bool?>(owner, title, body, w =>
        {
            var buttons = new List<Control>(extras ?? []);
            if (save is not null)
            {
                var button = Button(saveText, () => { }, icon: "check");
                button.Click += async (_, _) =>
                {
                    button.IsEnabled = false;
                    error.Text = "";
                    try { await save(); w.Close(true); }
                    catch (Exception e) { error.Text = S3Session.Describe(e); }
                    finally { button.IsEnabled = true; }
                };
                buttons.Add(button);
            }
            buttons.Add(Cancel(w, save is null ? "Close" : "Cancel"));
            return [.. buttons];
        }, focus, width) == true;
    }

    public static Task<string?> ChooseAsync(Window owner, string title, string label, IReadOnlyList<string> options, string? current = null)
    {
        var box = new ComboBox { ItemsSource = options, SelectedItem = current ?? options[0], HorizontalAlignment = HorizontalAlignment.Stretch };
        return ShowAsync<string?>(owner, title, new StackPanel { Spacing = 6, Children = { Text(label), box } },
            w => [Button("OK", () => w.Close(box.SelectedItem as string), isDefault: true), Cancel(w)], box);
    }

    private static TextBlock Text(string s) => new() { Text = s, TextWrapping = TextWrapping.Wrap };

    internal static Button Cancel(Window w, string text = "Cancel")
    {
        var b = Button(text, w.Close, icon: text == "Cancel" ? "cancel" : null);
        b.IsCancel = true;
        return b;
    }

    internal static Button Button(string text, Action click, bool isDefault = false, string? icon = null)
    {
        var b = new Button { Content = icon is null ? text : Icons.Label(icon, text), IsDefault = isDefault, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(b, text);
        b.Click += (_, _) => click();
        return b;
    }

    internal static Task<T> ShowAsync<T>(Window owner, string title, Control body, Func<Window, Control[]> buttons, Control? focus = null, double width = 480)
    {
        var w = new Window
        {
            Title = title, Width = width, SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Classes = { "dialog" }, Icon = owner.Icon,
        };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        bar.Children.AddRange(buttons(w));
        w.Content = new StackPanel { Margin = new(16), Spacing = 14, Children = { body, bar } };
        w.Opened += (_, _) => (focus ?? bar.Children[^1]).Focus();
        return w.ShowDialog<T>(owner);
    }
}
