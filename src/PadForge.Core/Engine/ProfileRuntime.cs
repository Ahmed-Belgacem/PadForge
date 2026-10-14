using PadForge.Core.Output;
using PadForge.Core.Rewasd;

namespace PadForge.Core.Engine;

/// <summary>
/// A loaded profile, resolved into the shape the run loop actually wants:
/// one <see cref="ProfileLayer"/> per reWASD layer, each holding the physical
/// inputs it watches and what they do.
///
/// The layer a mapping belongs to comes from <c>condition.shiftId</c>; null is the
/// base layer. For the reference config that is: base = normal, 1 = off,
/// 2 = ADS (right mouse held), 3 = "para" (mouse button 5 held).
/// </summary>
public sealed class ProfileRuntime
{
    public const int BaseLayer = 0;

    // reWASD device ids as they appear in this schema: keyboard and mouse.
    public const int KeyboardDeviceId = 11;
    public const int MouseDeviceId = 23;

    // E0-prefixed keys are stored with 0x80 set in the button id (HOME = 0xC7);
    // we normalise all keyboard input to "code | 0x100 when extended".
    private const int ExtendedFlag = 0x100;

    private readonly Dictionary<int, ProfileLayer> _layers = new();

    public string Name { get; init; } = "";
    public string SourcePath { get; init; } = "";
    public string? Author { get; init; }
    public string? Comment { get; init; }
    public IReadOnlyList<string> ProcessNames { get; init; } = Array.Empty<string>();
    public IReadOnlyList<RewasdShift> Shifts { get; init; } = Array.Empty<RewasdShift>();

    public IReadOnlyDictionary<int, ProfileLayer> Layers => _layers;

    public ProfileLayer Layer(int id)
        => _layers.TryGetValue(id, out var layer) ? layer : new ProfileLayer { Id = id };

    public bool TryLayer(int id, out ProfileLayer layer) => _layers.TryGetValue(id, out layer!);

    public string ShiftDescription(int id)
        => Shifts.FirstOrDefault(s => s.Id == id)?.Description ?? ("layer " + id);

    /// <summary>Turns a reWASD button id into the engine's keyboard input key.</summary>
    public static int KeyOf(ushort code, bool extended)
        => extended ? ExtendedFlag | (code & 0x7F) : code;

    /// <summary>True when a keyboard input key is an E0-extended key.</summary>
    public static bool IsExtended(int key) => (key & ExtendedFlag) != 0;

    public static ushort CodeOf(int key) => (ushort)(key & 0x7F);

    public static ProfileRuntime Build(RewasdProfile profile, string? sourcePath = null)
    {
        var runtime = new ProfileRuntime
        {
            Name = string.IsNullOrWhiteSpace(profile.AppName) ? "(unnamed)" : profile.AppName,
            SourcePath = sourcePath ?? "",
            Author = profile.Author,
            Comment = profile.Comment,
            ProcessNames = profile.ProcessNames,
            Shifts = profile.Shifts,
        };

        runtime._layers[BaseLayer] = new ProfileLayer { Id = BaseLayer, Stick = profile.MouseStick };

        foreach (var mapping in profile.Mappings)
        {
            // No mask = a hardware "unmap" rule. We never need those: swallowing is
            // decided per input per layer at run time instead of baked into rules.
            if (mapping.MaskId is not int maskId)
                continue;

            var mask = profile.MaskById(maskId);

            // A composite mask (two keys at once) would need state we do not track
            // yet. This config has none, so rather than silently mis-map it, skip it
            // and let the loader report count them.
            if (mask is null || mask.Set.Count != 1)
                continue;

            var bindings = Translate(mapping).ToList();
            if (bindings.Count == 0)
                continue;

            int layerId = mapping.ShiftId ?? BaseLayer;
            var layer = runtime.GetOrAddLayer(layerId);

            var source = mask.Set[0];
            var targets = source.DeviceId == MouseDeviceId ? layer.MouseButtons : layer.Keys;
            int key = source.DeviceId == MouseDeviceId
                ? source.ButtonId
                : KeyOf((ushort)(source.ButtonId & 0x7F), (source.ButtonId & 0x80) != 0);

            if (!targets.TryGetValue(key, out var list))
                targets[key] = list = new List<PadBinding>(2);
            list.AddRange(bindings);
        }

        // Per-layer mouse → stick settings, falling back to the base layer's.
        foreach (var layer in runtime._layers.Values)
        {
            if (layer.Stick is null &&
                profile.MouseStickByShift.TryGetValue(layer.Id, out var perShift))
                layer.Stick = perShift;
            layer.Stick ??= profile.MouseStick;
        }

        return runtime;
    }

    private ProfileLayer GetOrAddLayer(int id)
    {
        if (!_layers.TryGetValue(id, out var layer))
            _layers[id] = layer = new ProfileLayer { Id = id };
        return layer;
    }

    /// <summary>reWASD gamepad button id → the engine's binding, or null if we don't map it.</summary>
    private static PadBinding? Translate(int buttonId) => buttonId switch
    {
        1 => PadBinding.Btn(PadButton.A),
        2 => PadBinding.Btn(PadButton.B),
        3 => PadBinding.Btn(PadButton.X),
        4 => PadBinding.Btn(PadButton.Y),
        5 => PadBinding.Btn(PadButton.LeftShoulder),
        6 => PadBinding.Btn(PadButton.RightShoulder),
        9 => PadBinding.Btn(PadButton.LeftThumb),
        10 => PadBinding.Btn(PadButton.RightThumb),
        33 => PadBinding.Btn(PadButton.DpadUp),
        34 => PadBinding.Btn(PadButton.DpadDown),
        35 => PadBinding.Btn(PadButton.DpadLeft),
        36 => PadBinding.Btn(PadButton.DpadRight),
        // Left stick from the movement keys. Note the sign convention: screen Y is
        // inverted relative to the stick, so "up" is +1.
        40 => PadBinding.Dir(PadAxis.LeftStickY, 0, +1),
        41 => PadBinding.Dir(PadAxis.LeftStickY, 0, -1),
        42 => PadBinding.Dir(PadAxis.LeftStickX, -1, 0),
        43 => PadBinding.Dir(PadAxis.LeftStickX, +1, 0),
        51 => PadBinding.Trig(PadAxis.LeftTrigger),
        55 => PadBinding.Trig(PadAxis.RightTrigger),
        // 47..50 = right-stick directions. Those are produced by the mouse → stick
        // converter, so mapping them here would just fight it.
        _ => null,
    };

    private static IEnumerable<PadBinding> Translate(RewasdMapping mapping)
    {
        if (mapping.JumpToLayer is int target)
            yield return PadBinding.Jump(target);

        foreach (var action in mapping.Gamepad)
        {
            var binding = Translate(action.ButtonId);
            if (binding is not null)
                yield return binding;
        }
    }

    /// <summary>Human-readable name for a keyboard input key, for console output.</summary>
    public static string KeyName(int key)
        => PadForge.Core.Input.ScanCode.Name(CodeOf(key), IsExtended(key));
}
