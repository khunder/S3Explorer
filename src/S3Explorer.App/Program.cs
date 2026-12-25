using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace S3Explorer.App;

public static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont();
}

public partial class App : Application
{
    public static string DefaultDataFolder => Environment.GetEnvironmentVariable("S3EXPLORER_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "S3Explorer");

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        GridFill.Register();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow(DefaultDataFolder, Path.Combine(AppContext.BaseDirectory, "plugins"), desktop.Args);
        base.OnFrameworkInitializationCompleted();
    }
}
