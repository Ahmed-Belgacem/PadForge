using System.IO;
using System.Text.Json;

namespace PadForge.App;

/// <summary>
/// What the app remembers between visits, kept at
/// <c>%LOCALAPPDATA%\PadForge\settings.json</c>.
///
/// Two things only, both of which the user would otherwise have to set again on
/// every launch:
/// <list type="bullet">
///   <item><c>LastProfile</c> — the .rewasd that was open, so the app can come
///         back up on it without a file dialog;</item>
///   <item><c>HideMouse</c> — whether the physical mouse is hidden from Windows
///         and the game while remapping (this is the switch that decides whether
///         the game sees a controller and nothing else);</item>
///   <item><c>HideKeyboard</c> — the same, for the physical keyboard.</item>
/// </list>
///
/// A missing or corrupt file is never fatal: it just means the defaults, and the
/// defaults are the safe, reWASD-like ones.
/// </summary>
internal sealed class AppSettings
{
    public string? LastProfile { get; set; }

    /// <summary>Hidden by default — that is what lets the game see only a pad.</summary>
    public bool HideMouse { get; set; } = true;

    /// <summary>
    /// Also hidden by default. The config only hides the keys it maps, so an
    /// unmapped key (reload, map, ...) would reach the game and read as
    /// keyboard-and-mouse input — which drops Warzone's aim assist. The stop
    /// hotkey always stays live, so the keyboard can never disappear for good.
    /// </summary>
    public bool HideKeyboard { get; set; } = true;

    private static string FilePath
    {
        get
        {
            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PadForge");
            return Path.Combine(folder, "settings.json");
        }
    }

    public static AppSettings Load()
    {
        try
        {
            string path = FilePath;
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
        }
        catch
        {
            // Unreadable settings simply mean the defaults.
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            string path = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Remembering is a convenience; losing it must not take the app down.
        }
    }
}
