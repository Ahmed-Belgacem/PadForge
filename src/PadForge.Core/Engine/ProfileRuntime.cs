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

    // The mouse's own movement directions, as reWASD's masks describe them
    // (masks 26..29 on the reference config: MouseStickUp/Down/Left/Right).
    public const int MouseStickUp = 64;
    public const int MouseStickDown = 65;
    public const int MouseStickLeft = 66;
    public const int MouseStickRight = 67;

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

    /// <summary>
    /// Adds an extra keyboard binding on top of what the config already says, the
    /// way reWASD's own "map R to X" guidance does.
    ///
    /// The point is keys the config never mentions: they are not "unmapped" in
    /// reWASD's sense, so they simply leak to the game as real keyboard input. R is
    /// the obvious one — the reference config maps F to X but not R, so R reaches
    /// Warzone as a keyboard event even while everything else is hidden.
    ///
    /// It goes into <b>every</b> layer that remaps something, not just the base
    /// layer, because a key that is hidden in one layer and missing in another is
    /// exactly how a single leaked keystroke slips through. The engine hides the
    /// source key anywhere it appears in <c>Keys</c>, so adding it here also makes
    /// it disappear — one key, one glyph, no double action.
    /// </summary>
    public void AddExtraKeyBinding(int key, PadBinding binding)
    {
        foreach (var layer in _layers.Values)
        {
            if (layer.IsPassthrough)
                continue;

            if (layer.Keys.TryGetValue(key, out var list))
                list.Add(binding);
            else
                layer.Keys[key] = new List<PadBinding> { binding };
        }
    }

    /// <summary>Same as <see cref="AddExtraKeyBinding"/> but for a mouse button.</summary>
    public void AddExtraMouseBinding(int buttonId, PadBinding binding)
    {
        foreach (var layer in _layers.Values)
        {
            if (layer.IsPassthrough)
                continue;

            if (layer.MouseButtons.TryGetValue(buttonId, out var list))
                list.Add(binding);
            else
                layer.MouseButtons[buttonId] = new List<PadBinding> { binding };
        }
    }

    /// <summary>The engine key id for a key by name ("R", "F5", "E0+Home"), or -1.</summary>
    public static int KeyByName(string name) => Input.ScanCode.ByName(name);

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

        // The base layer itself: every mapping with no shiftId.
        foreach (var mapping in profile.Mappings)
        {
            if (mapping.ShiftId is null)
                runtime.AddMapping(profile, mapping, runtime._layers[BaseLayer]);
        }

        // Then every shift. reWASD layers are the base layer plus the shift's own
        // edits: a shift keeps every base mapping whose mask it does not list in
        // unheritableMasks and does not redefine itself. That is what makes the
        // reference config's ADS layer still swallow mouse button 5 (its one
        // inherited mask), and what makes the OFF layer remap nothing at all.
        foreach (var shift in profile.Shifts)
        {
            if (shift.Id == BaseLayer)
                continue;
            runtime.BuildLayer(profile, shift);
        }

        // A shiftId that has mappings but no shift record: treat it as inheriting
        // everything, which is what a shift with no unheritableMasks list means.
        foreach (int id in profile.Mappings
                     .Where(m => m.ShiftId is int s && s != BaseLayer)
                     .Select(m => m.ShiftId!.Value)
                     .Distinct())
        {
            if (!runtime._layers.ContainsKey(id))
                runtime.BuildLayer(profile, new RewasdShift(id, "", "layer " + id, Array.Empty<int>()));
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

    private void BuildLayer(RewasdProfile profile, RewasdShift shift)
    {
        var layer = GetOrAddLayer(shift.Id);

        // Masks the shift defines itself win over the base layer's.
        var overridden = profile.Mappings
            .Where(m => m.ShiftId == shift.Id && m.MaskId is not null)
            .Select(m => m.MaskId!.Value)
            .ToHashSet();

        foreach (var mapping in profile.Mappings)
        {
            if (mapping.ShiftId is not null)
                continue;                              // only base-layer mappings are inherited
            if (mapping.MaskId is not int maskId)
                continue;                              // hardware unmap rule
            if (overridden.Contains(maskId))
                continue;                              // the shift replaces it
            if (!shift.InheritsMask(maskId))
                continue;                              // the shift opts out of this one
            AddMapping(profile, mapping, layer);
        }

        // The shift's own mappings replace the inherited ones for the masks it
        // redefines. The clear is once per mask, not once per mapping: a mask can
        // carry more than one mapping, and reWASD uses that. The reference config's
        // ADS layer has two mappings on RMB — "hold -> LT" and, on release, "jump
        // to 0" — so clearing per mapping threw the LT away and broke aiming.
        foreach (var maskId in overridden)
        {
            if (profile.MaskById(maskId) is not { } mask || mask.Set.Count != 1)
                continue;

            var source = mask.Set[0];
            if (source.DeviceId == MouseDeviceId)
                layer.MouseButtons.Remove(source.ButtonId);
            else
                layer.Keys.Remove(KeyOf((ushort)(source.ButtonId & 0x7F), (source.ButtonId & 0x80) != 0));
        }

        foreach (var mapping in profile.Mappings)
        {
            if (mapping.ShiftId == shift.Id)
                AddMapping(profile, mapping, layer);
        }
    }

    /// <summary>Adds one mapping's bindings to a layer under the mask's physical input.</summary>
    private void AddMapping(RewasdProfile profile, RewasdMapping mapping, ProfileLayer layer)
    {
        // No mask = a hardware "unmap" rule. We never need those: swallowing is
        // decided per input per layer at run time instead of baked into rules.
        if (mapping.MaskId is not int maskId)
            return;

        var mask = profile.MaskById(maskId);

        // A composite mask (two keys at once) would need state we do not track
        // yet. Rather than silently mis-map it, skip it; `audit` counts them.
        if (mask is null || mask.Set.Count != 1)
            return;

        var bindings = Translate(mask, mapping).ToList();
        if (bindings.Count == 0)
            return;

        var source = mask.Set[0];
        var targets = source.DeviceId == MouseDeviceId ? layer.MouseButtons : layer.Keys;
        int key = source.DeviceId == MouseDeviceId
            ? source.ButtonId
            : KeyOf((ushort)(source.ButtonId & 0x7F), (source.ButtonId & 0x80) != 0);

        if (!targets.TryGetValue(key, out var list))
            targets[key] = list = new List<PadBinding>(2);
        list.AddRange(bindings);
    }

    private ProfileLayer GetOrAddLayer(int id)
    {
        if (!_layers.TryGetValue(id, out var layer))
            _layers[id] = layer = new ProfileLayer { Id = id };
        return layer;
    }

    /// <summary>reWASD gamepad button id → the engine's binding, or null if we don't map it.</summary>
    private static PadBinding? Translate(RewasdGamepadAction action, bool sourceIsMouseStickDirection) => action.ButtonId switch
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
        47 => RightStick(action, sourceIsMouseStickDirection, PadAxis.RightStickY, 0, +1),
        48 => RightStick(action, sourceIsMouseStickDirection, PadAxis.RightStickY, 0, -1),
        49 => RightStick(action, sourceIsMouseStickDirection, PadAxis.RightStickX, -1, 0),
        50 => RightStick(action, sourceIsMouseStickDirection, PadAxis.RightStickX, +1, 0),
        _ => null,
    };

    /// <summary>
    /// A right-stick direction. Two very different things wear this id:
    /// reWASD's own mouse-movement directions wire themselves to the right stick
    /// (<c>absolute</c>, full deflection) and PadForge's converter already produces
    /// that axis, so those are skipped; anything else is a real assignment, and an
    /// <c>absolute: false</c> one is a deflection the profile adds on top — which is
    /// what the reference config's ADS recoil pull-down is.
    /// </summary>
    private static PadBinding? RightStick(
        RewasdGamepadAction action,
        bool sourceIsMouseStickDirection,
        PadAxis axis,
        int dx,
        int dy)
    {
        if (sourceIsMouseStickDirection)
            return null;

        return action.Absolute
            ? PadBinding.Dir(axis, dx, dy)
            : PadBinding.Bias(axis, dx, dy, action.Value, absolute: false);
    }

    private static IEnumerable<PadBinding> Translate(RewasdMask mask, RewasdMapping mapping)
    {
        if (mapping.JumpToLayer is int target)
            yield return PadBinding.Jump(target);

        bool sourceIsMouseStickDirection = IsMouseStickDirection(mask);

        foreach (var action in mapping.Gamepad)
        {
            var binding = Translate(action, sourceIsMouseStickDirection);
            if (binding is not null)
                yield return binding;
        }
    }

    /// <summary>
    /// True when the physical input is one of reWASD's mouse-movement directions
    /// (masks 26..29 in the reference config, button ids 64..67 on the mouse).
    /// </summary>
    public static bool IsMouseStickDirection(RewasdMask mask)
        => mask.Set.Count == 1 &&
           mask.Set[0].DeviceId == MouseDeviceId &&
           mask.Set[0].ButtonId is >= MouseStickUp and <= MouseStickRight;

    /// <summary>Human-readable name for a keyboard input key, for console output.</summary>
    public static string KeyName(int key)
        => PadForge.Core.Input.ScanCode.Name(CodeOf(key), IsExtended(key));
}
