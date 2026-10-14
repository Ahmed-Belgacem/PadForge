using PadForge.Core.Output;

namespace PadForge.Core.Engine;

/// <summary>
/// A copy of the pad state, for a UI to draw. The engine thread writes its state
/// arrays every tick; <see cref="RemapEngine.Snapshot"/> copies them so the UI
/// never reads a half-written frame. A value may be one tick old, which is what
/// a monitor wants anyway.
/// </summary>
public sealed record PadSnapshot(
    int Layer,
    bool Enabled,
    bool MouseHidden,
    long EventsSeen,
    long EventsCaptured,
    bool[] Buttons,
    short[] Axes)
{
    public bool IsOn(PadButton button) => Buttons[(int)button];

    public short Axis(PadAxis axis) => Axes[(int)axis];

    /// <summary>Stick position as a fraction of full deflection, -1..1.</summary>
    public double Stick(PadAxis axis)
    {
        short v = Axes[(int)axis];
        return v < 0 ? v / 32768.0 : v / 32767.0;
    }

    /// <summary>Trigger position, 0..1.</summary>
    public double Trigger(PadAxis axis) => Math.Clamp(Axes[(int)axis] / 255.0, 0.0, 1.0);
}
