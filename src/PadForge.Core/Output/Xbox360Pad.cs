using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace PadForge.Core.Output;

/// <summary>
/// A virtual Xbox 360 controller backed by the ViGEmBus kernel driver — the same
/// bus reWASD exposes to games. The device is created on Connect() and removed on
/// Dispose(), so no driver-level cleanup leaks when the app exits.
/// </summary>
public sealed class Xbox360Pad : IVirtualPad
{
    private readonly ViGEmClient _client;
    private readonly IXbox360Controller _pad;
    private bool _connected;
    private bool _disposed;

    public Xbox360Pad()
    {
        _client = new ViGEmClient();                       // opens a handle to ViGEmBus
        _pad = _client.CreateXbox360Controller();          // reserves the virtual device
    }

    public void Connect()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_connected) return;
        _pad.Connect();
        _connected = true;
    }

    public void SetButton(PadButton button, bool pressed)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _pad.SetButtonState(Map(button), pressed);
    }

    public void SetAxis(PadAxis axis, short value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        switch (axis)
        {
            case PadAxis.LeftTrigger:
                _pad.SetSliderValue(Xbox360Slider.LeftTrigger, ClampTrigger(value));
                break;
            case PadAxis.RightTrigger:
                _pad.SetSliderValue(Xbox360Slider.RightTrigger, ClampTrigger(value));
                break;
            default:
                _pad.SetAxisValue(Map(axis), value);
                break;
        }
    }

    public void Update()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _pad.SubmitReport();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_connected) _pad.Disconnect();
        _client.Dispose();
    }

    private static byte ClampTrigger(short v) => (byte)Math.Clamp((int)v, 0, 255);

    private static Xbox360Button Map(PadButton b) => b switch
    {
        PadButton.A => Xbox360Button.A,
        PadButton.B => Xbox360Button.B,
        PadButton.X => Xbox360Button.X,
        PadButton.Y => Xbox360Button.Y,
        PadButton.LeftShoulder => Xbox360Button.LeftShoulder,
        PadButton.RightShoulder => Xbox360Button.RightShoulder,
        PadButton.LeftThumb => Xbox360Button.LeftThumb,
        PadButton.RightThumb => Xbox360Button.RightThumb,
        PadButton.Back => Xbox360Button.Back,
        PadButton.Start => Xbox360Button.Start,
        PadButton.Guide => Xbox360Button.Guide,
        PadButton.DpadUp => Xbox360Button.Up,
        PadButton.DpadDown => Xbox360Button.Down,
        PadButton.DpadLeft => Xbox360Button.Left,
        PadButton.DpadRight => Xbox360Button.Right,
        _ => throw new ArgumentOutOfRangeException(nameof(b), b, null),
    };

    private static Xbox360Axis Map(PadAxis a) => a switch
    {
        PadAxis.LeftStickX => Xbox360Axis.LeftThumbX,
        PadAxis.LeftStickY => Xbox360Axis.LeftThumbY,
        PadAxis.RightStickX => Xbox360Axis.RightThumbX,
        PadAxis.RightStickY => Xbox360Axis.RightThumbY,
        _ => throw new ArgumentOutOfRangeException(nameof(a), a, null),
    };
}
