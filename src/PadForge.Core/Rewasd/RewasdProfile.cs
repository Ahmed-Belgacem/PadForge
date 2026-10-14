namespace PadForge.Core.Rewasd;

/// <summary>
/// A reWASD profile (.rewasd). Those files are plain JSON (schemaVersion 3),
/// so importing a config someone shared is just parsing — which is exactly what
/// this model + <see cref="RewasdProfileLoader"/> do.
/// </summary>
public sealed class RewasdProfile
{
    public double SchemaVersion { get; init; }
    public string AppVersion { get; init; } = "";
    public string AppName { get; init; } = "";
    public string? Author { get; init; }
    public string? Comment { get; init; }

    /// <summary>Games this profile auto-applies to (matched by process name).</summary>
    public IReadOnlyList<string> ProcessNames { get; init; } = Array.Empty<string>();

    public IReadOnlyList<RewasdMask> Masks { get; init; } = Array.Empty<RewasdMask>();
    public IReadOnlyList<RewasdShift> Shifts { get; init; } = Array.Empty<RewasdShift>();
    public IReadOnlyList<RewasdMapping> Mappings { get; init; } = Array.Empty<RewasdMapping>();

    /// <summary>Mouse → right-stick conversion for the default (base) layer.</summary>
    public MouseStickSettings? MouseStick { get; init; }

    /// <summary>Per-shift mouse → stick conversion (keyed by shift id).</summary>
    public IReadOnlyDictionary<int, MouseStickSettings> MouseStickByShift { get; init; }
        = new Dictionary<int, MouseStickSettings>();

    public RewasdMask? MaskById(int id) => Masks.FirstOrDefault(m => m.Id == id);

    public string ShiftDescription(int id)
        => Shifts.FirstOrDefault(s => s.Id == id)?.Description ?? ("#" + id);
}

/// <summary>One physical input (key, mouse button, or mouse-stick direction).</summary>
public sealed record RewasdBinding(int DeviceId, int ButtonId, string? Description)
{
    public override string ToString()
        => Description ?? $"dev{DeviceId}/btn{ButtonId}";
}

/// <summary>A named set of bindings that mappings can trigger on.</summary>
public sealed record RewasdMask(int Id, IReadOnlyList<RewasdBinding> Set)
{
    public override string ToString()
        => $"mask {Id}: " + string.Join(" + ", Set.Select(b => b.ToString()));
}

/// <summary>A layer ("shift"). 1 = default/OFF, others are activated by a mapping.</summary>
public sealed record RewasdShift(int Id, string Type, string Description);

public sealed record RewasdActivator(string Type, string? Mode);

/// <summary>A target on the virtual gamepad (button or stick direction).</summary>
public sealed record RewasdGamepadAction(int ButtonId, string? Description)
{
    public override string ToString()
        => Description ?? ("btnId " + ButtonId);
}

/// <summary>A single mapping rule: when a mask is satisfied, do the following.</summary>
public sealed class RewasdMapping
{
    public int? MaskId { get; init; }

    /// <summary>
    /// The layer ("shift") this mapping belongs to. Null = the default/base layer.
    /// This is how reWASD attributes a mapping to a layer; for this config:
    /// null = normal, 1 = off, 2 = ADS, 3 = "para".
    /// </summary>
    public int? ShiftId { get; init; }

    public RewasdActivator? Activator { get; init; }
    public int? JumpToLayer { get; init; }
    public bool UnmapsHardware { get; init; }
    public IReadOnlyList<RewasdGamepadAction> Gamepad { get; init; } = Array.Empty<RewasdGamepadAction>();
}

/// <summary>One point of a reWASD response curve.</summary>
public sealed record RewasdCurvePoint(int Value, int Travel);

/// <summary>
/// Mouse → stick conversion settings. This is where the aim feel lives:
/// scale factors, smoothing, a noise filter, and a response curve per axis.
/// </summary>
public sealed class MouseStickSettings
{
    public int Smoothing { get; init; }
    public int NoiseFilter { get; init; }
    public int ScaleFactorX { get; init; }
    public int ScaleFactorY { get; init; }
    public IReadOnlyList<RewasdCurvePoint> CurveX { get; init; } = Array.Empty<RewasdCurvePoint>();
    public IReadOnlyList<RewasdCurvePoint> CurveY { get; init; } = Array.Empty<RewasdCurvePoint>();
}
