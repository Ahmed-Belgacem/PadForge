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
///   <item><c>HideWheel</c> — whether the mouse wheel is hidden as well.</item>
///   <item><c>GrabMouseAtHid</c> — whether the physical mouse is taken away from
///         Windows entirely (its HID collection held with no sharing), which is
///         the switch that actually keeps aim assist armed;</item>
///   <item><c>ExtraBindings</c> — key → pad bindings added on top of the profile,
///         e.g. <c>R=X</c> for keys the config never mentions.</item>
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
    /// Off by default. The config only maps part of the board, so the keys it does
    /// not map (R for reload, B, V, …) are real in-game binds that must keep
    /// working. Turn it on to hide the whole keyboard except the stop hotkey.
    /// </summary>
    public bool HideKeyboard { get; set; }

    /// <summary>
    /// Off by default: the wheel is normally a real in-game bind (weapon swap) and
    /// is not what turns aim assist off. Turn it on when <see cref="HideMouse"/> is
    /// on to keep the wheel from the game too.
    /// </summary>
    public bool HideWheel { get; set; }

    /// <summary>
    /// Off by default. When on, PadForge takes the physical mouse's HID collection
    /// exclusively while remapping, the way reWASD does, so Windows — and therefore
    /// the game's Raw Input — never sees a mouse report at all. This is the switch
    /// that actually re-arms Warzone's aim assist. While it is on the desktop has no
    /// pointer, so it is opt-in; the off layer and the stop hotkey give it back.
    /// </summary>
    public bool GrabMouseAtHid { get; set; }

    /// <summary>
    /// Extra key → pad bindings applied on top of the profile, one per comma, written
    /// "R=X". Default "R=X": the reference config maps F to X but never mentions R, so
    /// R would otherwise reach the game as a real keyboard event. Clear the box to
    /// turn the extras off.
    /// </summary>
    public string ExtraBindings { get; set; } = "R=X";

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
