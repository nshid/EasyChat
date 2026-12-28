using System.Windows;

namespace EasyChat;

public sealed record LaunchOptions(
    string? DataDirectory,
    int? PortOverride,
    string? DisplayNameOverride,
    bool NoSplash,
    string? InitialTab);

/// <summary>
/// Application entry point supporting portable profiles (--data-dir), port overrides, and theme switching.
/// </summary>
public partial class App : Application
{
    public static LaunchOptions StartupOptions { get; private set; } = new(null, null, null, false, null);

    public static void ApplyTheme(bool darkMode)
    {
        if (Current is null)
        {
            return;
        }

        var sourceUri = new Uri(darkMode ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml", UriKind.Relative);
        var themeDict = new ResourceDictionary { Source = sourceUri };

        var merged = Current.Resources.MergedDictionaries;
        if (merged.Count > 0)
        {
            merged[0] = themeDict;
        }
        else
        {
            merged.Add(themeDict);
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        StartupOptions = ParseArgs(e.Args);

        SplashScreen? splash = null;
        if (!StartupOptions.NoSplash)
        {
            try
            {
                splash = new SplashScreen("Assets/chat_splash.png");
                splash.Show(autoClose: false, topMost: true);
            }
            catch
            {
                splash = null;
            }
        }

        var mainWindow = new MainWindow(StartupOptions);
        MainWindow = mainWindow;
        mainWindow.Show();

        splash?.Close(TimeSpan.FromMilliseconds(350));
    }

    private static LaunchOptions ParseArgs(string[] args)
    {
        string? dataDir = null;
        int? port = null;
        string? displayName = null;
        var noSplash = false;
        string? initialTab = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.Equals("--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                dataDir = args[++i];
            }
            else if (arg.Equals("--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length &&
                     int.TryParse(args[++i], out var parsedPort))
            {
                port = parsedPort;
            }
            else if (arg.Equals("--name", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                displayName = args[++i];
            }
            else if (arg.Equals("--no-splash", StringComparison.OrdinalIgnoreCase))
            {
                noSplash = true;
            }
            else if (arg.Equals("--tab", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                initialTab = args[++i];
            }
        }

        return new LaunchOptions(dataDir, port, displayName, noSplash, initialTab);
    }
}
