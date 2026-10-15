using System.Runtime.InteropServices;

namespace PadForge.Core.Input;

/// <summary>
/// Injects relative mouse movement through the Interception driver, i.e. from
/// inside the same device stack the real mouse uses.
///
/// This is deliberately *not* <c>SendInput</c>. Injected events that arrive via
/// the driver look like a real mouse to everything above it, including other
/// keyboard/mouse filters such as reWASD's. <c>SendInput</c> events carry an
/// "injected" flag and sit at a different altitude, so a remapper is free to
/// ignore them — which would make any measurement of that remapper meaningless.
///
/// Used by the identification probe to feed reWASD precise, known motion.
/// </summary>
public sealed class InterceptionInjector : IDisposable
{
    private readonly IntPtr _context;
    private readonly byte[] _stroke = new byte[InterceptionApi.StrokeSize];
    private GCHandle _strokeHandle;
    private bool _disposed;

    /// <summary>Interception device id of the mouse we inject through.</summary>
    public int MouseDevice { get; }

    private InterceptionInjector(IntPtr context, int mouseDevice)
    {
        _context = context;
        MouseDevice = mouseDevice;
        _strokeHandle = GCHandle.Alloc(_stroke, GCHandleType.Pinned);
    }

    public static InterceptionInjector Open(string? dllPath = null)
    {
        InterceptionApi.EnsureLoaded(dllPath);
        var context = InterceptionApi.CreateContext();
        if (context == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                "Interception could not create a context. The driver must be installed and this " +
                "process must be allowed to open it (run elevated if needed).");
        }

        for (int device = 1; device <= 20; device++)
        {
            if (InterceptionApi.IsMouse(device))
                return new InterceptionInjector(context, device);
        }

        InterceptionApi.DestroyContext(context);
        throw new InvalidOperationException("No mouse device answered on the Interception bus.");
    }

    /// <summary>
    /// Injects one relative move of (dx, dy) counts. The stroke is a plain
    /// InterceptionMouseStroke with no button bits and the relative-move flag, so
    /// it reads as pure motion from the hardware.
    /// </summary>
    public void MoveRelative(int dx, int dy)
    {
        if (dx == 0 && dy == 0)
            return;

        Array.Clear(_stroke);
        // InterceptionMouseStroke carries no #pragma pack in interception.h, so it
        // uses the compiler's default alignment:
        //   state @0 (ushort), flags @2 (ushort), rolling @4 (short),
        //   x @8 (int), y @12 (int), information @16 (uint)   -> 20 bytes.
        // The two bytes at 6-7 are padding.
        //
        // Writing x/y at 6/10 (which this did) put them in that gap: the driver read
        // the injected dx as a WHEEL event, reported x as 0 for a positive value and
        // 0xFFFF for a negative one, and never received y at all. Measured, not
        // guessed - injecting +-400 gave Raw Input exactly 65535 per negative stroke
        // and nothing per positive one.
        BitConverter.TryWriteBytes(_stroke.AsSpan(0), (ushort)0);   // state: no buttons
        BitConverter.TryWriteBytes(_stroke.AsSpan(2), (ushort)0);   // flags: 0 == MOUSE_MOVE_RELATIVE
        BitConverter.TryWriteBytes(_stroke.AsSpan(4), (short)0);    // rolling (wheel) untouched
        BitConverter.TryWriteBytes(_stroke.AsSpan(8), dx);          // x
        BitConverter.TryWriteBytes(_stroke.AsSpan(12), dy);         // y
        BitConverter.TryWriteBytes(_stroke.AsSpan(16), 0u);         // information

        InterceptionApi.Send(_context, MouseDevice, _strokeHandle.AddrOfPinnedObject());
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_strokeHandle.IsAllocated)
            _strokeHandle.Free();
        if (_context != IntPtr.Zero)
            InterceptionApi.DestroyContext(_context);
    }
}
