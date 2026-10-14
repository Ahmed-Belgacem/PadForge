using PadForge.Core.Output;
using PadForge.Core.Rewasd;

namespace PadForge.Core.Engine;

public enum BindKind
{
    Button,
    Trigger,
    StickDirection,
    StickBias,
    JumpLayer,
}

/// <summary>
/// One thing a physical input does on the virtual pad — the engine's own
/// vocabulary, built from a reWASD mapping so the runtime never has to think in
/// reWASD's numeric button ids again.
/// </summary>
public sealed class PadBinding
{
    public required BindKind Kind { get; init; }
    public PadButton Button { get; init; }
    public PadAxis Axis { get; init; }
    public int Dx { get; init; }
    public int Dy { get; init; }
    public int TargetLayer { get; init; }

    /// <summary>Deflection for a <see cref="BindKind.StickBias"/>, in axis units.</summary>
    public int Value { get; init; }

    /// <summary>
    /// For <see cref="BindKind.StickBias"/>: true = put the stick here, false = add
    /// this deflection on top of whatever else is already driving the axis.
    /// </summary>
    public bool Absolute { get; init; }

    public static PadBinding Btn(PadButton b) => new() { Kind = BindKind.Button, Button = b };
    public static PadBinding Trig(PadAxis a) => new() { Kind = BindKind.Trigger, Axis = a };
    public static PadBinding Dir(PadAxis axis, int dx, int dy)
        => new() { Kind = BindKind.StickDirection, Axis = axis, Dx = dx, Dy = dy };
    public static PadBinding Bias(PadAxis axis, int dx, int dy, int value, bool absolute)
        => new()
        {
            Kind = BindKind.StickBias,
            Axis = axis,
            Dx = dx,
            Dy = dy,
            Value = value,
            Absolute = absolute,
        };
    public static PadBinding Jump(int layer) => new() { Kind = BindKind.JumpLayer, TargetLayer = layer };

    private string Sign => Dx != 0 ? (Dx > 0 ? "+" : "-") : (Dy > 0 ? "+" : "-");

    public override string ToString() => Kind switch
    {
        BindKind.Button => Button.ToString(),
        BindKind.Trigger => Axis + " (trigger)",
        BindKind.StickDirection => $"{Axis} {Sign}",
        BindKind.StickBias => $"{Axis} {Sign}{Value}{(Absolute ? " (absolute)" : " (added)")}",
        BindKind.JumpLayer => "-> layer " + TargetLayer,
        _ => "?",
    };
}

/// <summary>
/// One layer ("shift") of the profile: which physical inputs it watches, what
/// each of them does, and the mouse → stick settings in force while it is active.
/// </summary>
public sealed class ProfileLayer
{
    public required int Id { get; init; }

    /// <summary>Keyboard inputs, keyed by scan code with 0x100 set for E0 keys.</summary>
    public Dictionary<int, List<PadBinding>> Keys { get; } = new();

    /// <summary>Mouse buttons, keyed by reWASD/BTN id (1 = left, 2 = right, 3 = middle, 4 = X1, 5 = X2).</summary>
    public Dictionary<int, List<PadBinding>> MouseButtons { get; } = new();

    /// <summary>The mouse → stick settings for this layer (falls back to the base layer's).</summary>
    public MouseStickSettings? Stick { get; set; }

    public IEnumerable<PadBinding> AllBindings
        => Keys.Values.Concat(MouseButtons.Values).SelectMany(v => v);

    public IEnumerable<KeyValuePair<int, List<PadBinding>>> AllInputs
        => Keys.Concat(MouseButtons);

    /// <summary>
    /// True when the layer maps nothing to the pad — reWASD's "remap off" layer.
    /// In that state the engine steps aside completely: the real mouse and
    /// keyboard work normally.
    /// </summary>
    public bool IsPassthrough => !AllBindings.Any(b => b.Kind != BindKind.JumpLayer);
}
