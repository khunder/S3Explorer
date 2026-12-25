using System.Reflection;
using System.Runtime.Loader;
using S3Explorer.Abstractions;

namespace S3Explorer.App;

/// <summary>Loads plugins/Name/Name.dll, each in its own context. One bad plugin does not stop the others.</summary>
public static class PluginLoader
{
    public static void Load(string folder, IPluginHost host)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var dir in Directory.GetDirectories(folder).Order())
        {
            var dll = Path.Combine(dir, Path.GetFileName(dir) + ".dll");
            if (!File.Exists(dll)) continue;
            try
            {
                var types = new PluginContext(dll).LoadFromAssemblyPath(dll).GetTypes()
                    .Where(t => t is { IsAbstract: false, IsClass: true } && typeof(IPlugin).IsAssignableFrom(t));
                foreach (var type in types)
                {
                    var plugin = (IPlugin)Activator.CreateInstance(type)!;
                    plugin.Initialize(host);
                    host.Log($"Plugin loaded: {plugin.Name}");
                }
            }
            catch (Exception e) { host.Log($"Plugin {Path.GetFileName(dir)} failed to load: {e.GetBaseException().Message}"); }
        }
    }

    private sealed class PluginContext(string path) : AssemblyLoadContext(Path.GetFileNameWithoutExtension(path))
    {
        private readonly AssemblyDependencyResolver _resolver = new(path);

        protected override Assembly? Load(AssemblyName name)
        {
            // Avalonia and the plugin API must be the app's own copies, or their types would not match.
            try { return Default.LoadFromAssemblyName(name); }
            catch (FileNotFoundException) { }
            return _resolver.ResolveAssemblyToPath(name) is { } file ? LoadFromAssemblyPath(file) : null;
        }
    }
}
