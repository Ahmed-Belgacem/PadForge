using System.Runtime.InteropServices;

namespace PadForge.Core.Input;

/// <summary>
/// Reads keyboard and mouse through the Interception driver, and can swallow
/// events so neither Windows nor the game ever sees them.
///
/// Swallowing is the "unmap" half of reWASD's design: the physical mouse is
/// hidden so the game only sees the virtual pad (which is what re-arms aim
/// assist), and the physical keys can be hidden so the game never sees real
/// keyboard input either.
/// </summary>
public sealed class InterceptionInput : IDisposable
{
    private readonly IntPtr _context;
    private readonly byte[] _buffer = new byte[InterceptionApi.StrokeSize];
    private GCHandle _bufferHandle;
    private bool _disposed;

    private readonly List<int> _keyboards = new();
    private readonly List<int> _mice = new();

    public IReadOnlyList<int> Keyboards => _keyboards;
    public IReadOnlyList<int> Mice => _mice;

    /// <summary>The device's hardware id string (a HID path), or "" when unavailable.</summary>
    public string HardwareId(int device) => InterceptionApi.HardwareId(_context, device);

    /// <summary>When true, mouse strokes are consumed and never passed on.</summary>
    public bool HideMouse { get; set; }

    /// <summary>When true, keyboard strokes are consumed and never passed on.</summary>
    public bool HideKeyboard { get; set; }

    /// <summary>
    /// Optional per-event decision: return true to consume that one event. Used by
    /// the engine, which has to swallow one key in the ADS layer but let the same
    /// key through in the "off" layer. When null, the coarse
    /// <see cref="HideMouse"/> / <see cref="HideKeyboard"/> flags apply instead.
    /// </summary>
    public Func<InputEvent, bool>? ShouldSwallow { get; set; }

    private InterceptionInput(IntPtr context)
    {
        _context = context;
        _bufferHandle = GCHandle.Alloc(_buffer, GCHandleType.Pinned);
        Enumerate();
    }

    /// <summary>Opens the driver and lists the devices. No filtering yet — nothing is intercepted.</summary>
    public static InterceptionInput Open(string? dllPath = null)
    {
        InterceptionApi.EnsureLoaded(dllPath);
        var context = InterceptionApi.CreateContext();
        if (context == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                "Interception could not create a context. The driver must be installed and the process " +
                "permitted to open it (run as administrator if needed).");
        }
        return new InterceptionInput(context);
    }

    private void Enumerate()
    {
        for (int device = 1; device <= 20; device++)
        {
            if (!InterceptionApi.Exists(_context, device))
                continue;
            if (InterceptionApi.IsKeyboard(device))
                _keyboards.Add(device);
            else if (InterceptionApi.IsMouse(device))
                _mice.Add(device);
        }
    }

    /// <summary>Ask the driver to hand us keyboard + mouse events (nothing is hidden yet).</summary>
    public void StartCapturing()
    {
        InterceptionApi.CaptureKeyboards(_context);
        InterceptionApi.CaptureMice(_context);
    }

    /// <summary>
    /// Drains everything pending from every device. Events we are not hiding are
    /// sent straight back so the desktop keeps working.
    /// </summary>
    public int Poll(List<InputEvent> sink)
    {
        var handle = _bufferHandle.IsAllocated ? _bufferHandle : default;
        if (!handle.IsAllocated)
            return 0;

        var pointer = handle.AddrOfPinnedObject();
        var total = 0;

        foreach (var device in _keyboards)
            total += Drain(device, isMouse: false, pointer, sink);
        foreach (var device in _mice)
            total += Drain(device, isMouse: true, pointer, sink);

        return total;
    }

    private int Drain(int device, bool isMouse, IntPtr pointer, List<InputEvent> sink)
    {
        var count = 0;
        while (InterceptionApi.Receive(_context, device, pointer) > 0)
        {
            var ev = isMouse ? ParseMouse(device) : ParseKey(device);

            bool swallow = ShouldSwallow is not null ? ShouldSwallow(ev) : ShouldHide(ev);
            if (!swallow)
                InterceptionApi.Send(_context, device, pointer);

            sink.Add(ev);

            if (++count >= 4096)
                break; // never spin forever if the driver keeps producing
        }
        return count;
    }

    private bool ShouldHide(InputEvent ev) => ev.IsMouse ? HideMouse : HideKeyboard;

    private InputEvent ParseKey(int device)
    {
        var code = BitConverter.ToUInt16(_buffer, 0);
        var state = BitConverter.ToUInt16(_buffer, 2);
        return new InputEvent
        {
            Device = device,
            IsMouse = false,
            Kind = (state & InterceptionApi.KeyStateUp) != 0 ? InputKind.KeyUp : InputKind.KeyDown,
            Code = code,
            State = state,
            Extended = (state & (InterceptionApi.KeyStateE0 | InterceptionApi.KeyStateE1)) != 0,
        };
    }

    private InputEvent ParseMouse(int device)
    {
        var state = BitConverter.ToUInt16(_buffer, 0);
        var flags = BitConverter.ToUInt16(_buffer, 2);
        var rolling = BitConverter.ToInt16(_buffer, 4);
        var x = BitConverter.ToInt32(_buffer, 8);
        var y = BitConverter.ToInt32(_buffer, 12);

        InputKind kind;
        if ((state & (InterceptionApi.MouseWheel)) != 0)
            kind = InputKind.MouseWheel;
        else if ((state & 0x0FF) != 0)
            kind = (state & (InterceptionApi.MouseLeftUp | InterceptionApi.MouseRightUp |
                             InterceptionApi.MouseMiddleUp | InterceptionApi.MouseButton4Up |
                             InterceptionApi.MouseButton5Up)) != 0
                ? InputKind.MouseButtonUp
                : InputKind.MouseButtonDown;
        else
            kind = InputKind.MouseMove;

        return new InputEvent
        {
            Device = device,
            IsMouse = true,
            Kind = kind,
            State = state,
            X = (flags & InterceptionApi.MouseFlagsAbsolute) != 0 ? 0 : x,
            Y = (flags & InterceptionApi.MouseFlagsAbsolute) != 0 ? 0 : y,
            Rolling = rolling,
        };
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_bufferHandle.IsAllocated)
            _bufferHandle.Free();
        if (_context != IntPtr.Zero)
            InterceptionApi.DestroyContext(_context);
    }
}
