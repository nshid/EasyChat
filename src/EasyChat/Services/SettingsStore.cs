using System.IO;
using System.Text.Json;
using EasyChat.Models;

namespace EasyChat.Services;

/// <summary>
/// Loads and persists EasyChat user settings as JSON in %AppData%\EasyChat (or a custom portable data folder).
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _settingsPath;

    public string DataDirectory { get; }

    public SettingsStore(string? baseDirectory = null)
    {
        DataDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? GetDefaultDataDirectory()
            : baseDirectory;

        _settingsPath = Path.Combine(DataDirectory, "settings.json");
    }

    public static string GetDefaultDataDirectory()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "EasyChat");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.Normalize();
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to clean defaults if settings file is corrupted.
        }

        var defaults = new AppSettings();
        defaults.Normalize();
        return defaults;
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Normalize();
        Directory.CreateDirectory(DataDirectory);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(_settingsPath, json);
    }
}
