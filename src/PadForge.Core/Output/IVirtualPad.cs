namespace PadForge.Core.Output;

/// <summary>
/// The OUTPUT half of the app: something Windows (and therefore games) sees as a
/// real controller. ViGEmBus is one implementation of this; the mapping engine
/// never references ViGEm directly, so the backend can be swapped later.
/// </summary>
public interface IVirtualPad : IDisposable
{
    /// <summary>Plug the virtual device in. After this, Windows enumerates it.</summary>
    void Connect();

    /// <summary>Set one button's state (takes effect on the next <see cref="Update"/>).</summary>
    void SetButton(PadButton button, bool pressed);

    /// <summary>Set one axis. Sticks are -32768..32767; triggers are 0..255.</summary>
    void SetAxis(PadAxis axis, short value);

    /// <summary>Push the current state to the driver. Call once per poll tick.</summary>
    void Update();
}
