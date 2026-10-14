namespace PadForge.Core.Output;

/// <summary>
/// Logical buttons. Deliberately controller-agnostic, so a future DualShock /
/// DualSense output can implement the same interface without touching the engine.
/// </summary>
public enum PadButton
{
    A, B, X, Y,
    LeftShoulder, RightShoulder,
    LeftThumb, RightThumb,      // stick clicks: L3 / R3
    Back, Start, Guide,
    DpadUp, DpadDown, DpadLeft, DpadRight,
}

/// <summary>
/// Logical axes. Sticks are signed (-32768..32767, centre 0);
/// triggers are unsigned (0..255).
/// </summary>
public enum PadAxis
{
    LeftStickX, LeftStickY,
    RightStickX, RightStickY,
    LeftTrigger, RightTrigger,
}
