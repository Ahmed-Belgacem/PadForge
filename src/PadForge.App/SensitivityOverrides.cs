using System.IO;
using System.Text.Json;

namespace PadForge.App;

/// <summary>
/// The user's own per-profile, per-layer multiplier for the mouse-to-stick gain.
///
/// This is deliberately an *override*, not part of the profile: 1.00 means "use
/// exactly the scaleFactorX/Y the .rewasd file states", and anything else is the
/// user asking for more or less than reWASD's number. It is kept outside the
/// .rewasd file so importing a profile never has to rewrite the original.
///
/// Stored at %LOCALAPPDATA%\PadForge\overrides.json, keyed by profile path then
/// layer id, so two profiles that share a layer number do not share a trim.
/// </summary>
internal sealed class SensitivityOverrides
{
    public const double Min = 0.10;
    public const double Max = 20.00;
    public const double Step = 0.05;

    /// <summary>Ratio one +/- click moves the trim by (multiplicative, so it is even across the range).</summary>
    public const double Ratio = 1.15;

    private readonly Dictionary<string, Dictionary<int, double>> _profiles =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _path;

    public SensitivityOverrides()
    {
        string folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PadForge");
        _path = Path.Combine(folder, "overrides.json");

        try
        {
            if (File.Exists(_path))
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<string, Dictionary<int, double>>>(
                    File.ReadAllText(_path));
                if (loaded is not null)
                    foreach (var (key, value) in loaded)
                        _profiles[key] = value;
            }
        }
        catch
        {
            // A corrupt or unreadable file just means no overrides; never fatal.
        }
    }

    public double Get(string profilePath, int layer)
    {
        if (!string.IsNullOrEmpty(profilePath) &&
            _profiles.TryGetValue(profilePath, out var layers) &&
            layers.TryGetValue(layer, out var value))
        {
            return Clamp(value);
        }

        return 1.0;
    }

    public void Set(string profilePath, int layer, double value)
    {
        if (string.IsNullOrEmpty(profilePath))
            return;

        if (!_profiles.TryGetValue(profilePath, out var layers))
            _profiles[profilePath] = layers = new Dictionary<int, double>();

        if (Math.Abs(value - 1.0) < 0.0005)
            layers.Remove(layer);         // 1.00 is the default; do not store noise
        else
            layers[layer] = Clamp(value);

        Save();
    }

    private static double Clamp(double value)
        => double.IsNaN(value) || double.IsInfinity(value) ? 1.0 : Math.Clamp(value, Min, Max);

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_profiles,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Persisting is a convenience; losing it must not take the app down.
        }
    }
}
