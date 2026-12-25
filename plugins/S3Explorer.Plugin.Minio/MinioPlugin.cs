using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using S3Explorer.Abstractions;

namespace S3Explorer.Plugin.Minio;

public sealed class MinioPlugin : IPlugin
{
    public string Name => "MinIO administration";
    public void Initialize(IPluginHost host) => host.AddTab(new PluginTab("MinIO", () => new MinioView(host)) { Provider = "minio" });
}

/// <summary>Contacts the server only when Load is pressed, so other servers are never probed.</summary>
public sealed class MinioView : UserControl
{
    private readonly IPluginHost _host;
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _info = new() { Margin = new(8), TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _keys = new(), _users = new(), _policies = new(), _groups = new();
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly TabControl _tabs;
    private bool _busy;

    public MinioView(IPluginHost host)
    {
        _host = host;
        _tabs = new TabControl
        {
            ItemsSource = new[]
            {
                Tab("Access keys", _keys), Tab("Users", _users), Tab("Policies", _policies), Tab("Groups", _groups),
                Tab("Server", new ScrollViewer { Content = _info }),
            },
        };
        _tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, _tabs)) ShowActions(); };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(6, 4), Children = { Button("Load", LoadAsync), _actions, _status } };
        DockPanel.SetDock(bar, Dock.Bottom);
        Content = new DockPanel { Children = { bar, _tabs } };
        host.ConnectionChanged += (_, _) => Clear();
        ShowActions();
        Clear();
    }

    private static TabItem Tab(string header, Control content) => new() { Header = header, Content = content, FontSize = 13, MinHeight = 28 };

    private MinioAdminClient Client => new(_host.Connection ?? throw new InvalidOperationException("Connect to an account first."));

    private void Clear()
    {
        _keys.ItemsSource = _users.ItemsSource = _policies.ItemsSource = _groups.ItemsSource = null;
        _info.Text = "";
        _status.Text = "Press Load to read from the MinIO server. Needs admin credentials.";
    }

    private void ShowActions()
    {
        _actions.Children.Clear();
        if (_tabs.SelectedIndex <= 0)
            _actions.Children.AddRange([Button("Create access key", CreateKeyAsync), Button("Enable / disable", ToggleKeyAsync), Button("Delete", DeleteKeyAsync)]);
        else if (_tabs.SelectedIndex == 1)
            _actions.Children.AddRange([Button("Create user", CreateUserAsync), Button("Attach policy", AttachPolicyAsync),
                Button("Enable / disable", ToggleUserAsync), Button("Delete", DeleteUserAsync)]);
    }

    private Button Button(string text, Func<Task> action)
    {
        var b = new Button { Content = text };
        b.Click += async (_, _) =>
        {
            if (_busy) return;
            _busy = true;
            try { await action(); }
            catch (Exception e) { _status.Text = e.Message; _host.Log($"MinIO: {text} failed: {e.Message}"); }
            finally { _busy = false; }
        };
        return b;
    }

    public async Task LoadAsync()
    {
        var connection = _host.Connection;
        var client = Client;
        _status.Text = "Loading...";
        var info = await client.GetInfoAsync();
        var keys = await client.GetAccessKeysAsync();
        var users = await client.GetUsersAsync();
        var policies = await client.GetPoliciesAsync();
        var groups = await client.GetGroupsAsync();
        if (!Equals(connection, _host.Connection)) return; // the account changed while loading
        _keys.ItemsSource = keys.Select(k => new Row<AccessKey>(k, $"{k.Id}   {k.Name}   {k.Status}{(k.Expires == "" ? "" : "   expires " + k.Expires)}")).ToList();
        _users.ItemsSource = users.Select(u => new Row<MinioUser>(u, $"{u.Name}   {u.Status}   {(u.Policy == "" ? "(no policy)" : u.Policy)}")).ToList();
        _policies.ItemsSource = policies;
        _groups.ItemsSource = groups;
        var servers = info["servers"]?.AsArray().Select(s => $"{s?["endpoint"]}   {s?["state"]}   version {s?["version"]}") ?? [];
        _info.Text = $"Mode: {info["mode"]}\nBuckets: {info["buckets"]?["count"]}\nObjects: {info["objects"]?["count"]}\n" + string.Join("\n", servers);
        _status.Text = $"{keys.Count} access keys, {users.Count} users, {policies.Count} policies, {groups.Count} groups";
    }

    private async Task CreateKeyAsync()
    {
        if (await _host.PromptAsync("Create access key", "Name for the new key (it inherits your permissions)") is not { Length: > 0 } name) return;
        var key = await Client.CreateAccessKeyAsync(name);
        _host.Log($"MinIO: created access key {key.Id}");
        await _host.ShowTextAsync("Save this secret now. It cannot be shown again.", $"Access key: {key.Id}\nSecret key: {key.Secret}");
        await LoadAsync();
    }

    private async Task ToggleKeyAsync()
    {
        if (Selected<AccessKey>(_keys) is not { } key) return;
        await Client.SetAccessKeyEnabledAsync(key.Id, key.Status == "off");
        await LoadAsync();
    }

    private async Task DeleteKeyAsync()
    {
        if (Selected<AccessKey>(_keys) is not { } key) return;
        if (!await _host.ConfirmAsync("Delete access key", $"Delete access key {key.Id}? Applications using it lose access immediately.")) return;
        await Client.DeleteAccessKeyAsync(key.Id);
        _host.Log($"MinIO: deleted access key {key.Id}");
        await LoadAsync();
    }

    private async Task CreateUserAsync()
    {
        if (await _host.PromptAsync("Create user", "User name (access key)") is not { Length: > 0 } name) return;
        // Creating an existing user would silently reset its password.
        if ((await Client.GetUsersAsync()).Any(u => u.Name == name)) { _status.Text = $"User {name} already exists."; return; }
        if (await _host.PromptAsync("Create user", "Secret key (at least 8 characters)", secret: true) is not { Length: > 0 } secret) return;
        await Client.CreateUserAsync(name, secret);
        _host.Log($"MinIO: created user {name}");
        await LoadAsync();
    }

    private async Task AttachPolicyAsync()
    {
        if (Selected<MinioUser>(_users) is not { } user) return;
        if (await _host.PromptAsync("Attach policy", $"Policy to attach to {user.Name}") is not { Length: > 0 } policy) return;
        await Client.AttachPolicyAsync(user.Name, policy);
        _host.Log($"MinIO: attached policy {policy} to {user.Name}");
        await LoadAsync();
    }

    private async Task ToggleUserAsync()
    {
        if (Selected<MinioUser>(_users) is not { } user) return;
        await Client.SetUserEnabledAsync(user.Name, user.Status != "enabled");
        await LoadAsync();
    }

    private async Task DeleteUserAsync()
    {
        if (Selected<MinioUser>(_users) is not { } user) return;
        if (!await _host.ConfirmAsync("Delete user", $"Delete user {user.Name} and its access keys?")) return;
        await Client.DeleteUserAsync(user.Name);
        _host.Log($"MinIO: deleted user {user.Name}");
        await LoadAsync();
    }

    private T? Selected<T>(ListBox list) where T : class
    {
        if (list.SelectedItem is Row<T> row) return row.Value;
        _status.Text = "Select an entry first.";
        return null;
    }

    private sealed record Row<T>(T Value, string Text) { public override string ToString() => Text; }
}
