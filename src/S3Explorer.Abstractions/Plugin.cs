using Avalonia.Controls;

namespace S3Explorer.Abstractions;

/// <summary>Entry point of a plugin. Needs a public parameterless constructor.</summary>
public interface IPlugin
{
    string Name { get; }
    void Initialize(IPluginHost host);
}

public interface IPluginHost
{
    /// <summary>The active account, or null when none is connected.</summary>
    S3Connection? Connection { get; }
    event EventHandler? ConnectionChanged;

    void AddCommand(PluginCommand command);
    void AddTab(PluginTab tab);
    void Log(string message);

    Task<bool> ConfirmAsync(string title, string message);
    Task<string?> PromptAsync(string title, string label, bool secret = false);
    Task ShowTextAsync(string title, string text);
}

public enum CommandLocation { PluginsMenu, BucketMenu, FileMenu }

public sealed record CommandContext(S3Connection Connection, string? Bucket, IReadOnlyList<string> Keys);

public sealed record PluginCommand(string Title, CommandLocation Location, Func<CommandContext, Task> Execute);

public sealed record PluginTab(string Title, Func<Control> CreateView)
{
    /// <summary>With a provider id such as "minio", the tab is only shown for accounts of that type.</summary>
    public string? Provider { get; init; }
}

public sealed record S3Connection(string AccountName, Uri Endpoint, string Region, string AccessKey, string SecretKey)
{
    // Keeps the secret out of logs and exception messages.
    public override string ToString() => $"{AccountName} ({Endpoint})";
}
