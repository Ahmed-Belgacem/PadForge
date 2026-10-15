using System.Runtime.InteropServices;

namespace PadForge.Core.Input;

/// <summary>
/// P/Invoke layer over Interception (github.com/oblitum/Interception) — the
/// keyboard/mouse filter driver that plays the same role for PadForge that
/// reWASD's own driver plays for it.
///
/// Key codes are PC scan-code set 1 make codes, i.e. the same numbers AutoHotkey
/// calls SC0xx (F = 0x21, W = 0x11, and so on). The driver is what lets us read
/// input AND stop it from reaching the game — that second half is what reWASD
/// calls "unmap", and it is the part the AutoHotkey script never did for keys.
/// </summary>
public static class InterceptionApi
{
    // ---- filter bits (what we ask the driver to hand us) ----
    public const ushort FilterKeyAll = 0x0F;     // down | up | E0 | E1
    public const ushort FilterMouseAll = 0xFFFF; // every mouse event

    // ---- keyboard stroke.state bits (these are NOT the filter bits) ----
    public const ushort KeyStateUp = 0x01;
    public const ushort KeyStateE0 = 0x02;
    public const ushort KeyStateE1 = 0x04;

    // ---- mouse stroke.state bits ----
    public const ushort MouseLeftDown = 0x001;
    public const ushort MouseLeftUp = 0x002;
    public const ushort MouseRightDown = 0x004;
    public const ushort MouseRightUp = 0x008;
    public const ushort MouseMiddleDown = 0x010;
    public const ushort MouseMiddleUp = 0x020;
    public const ushort MouseButton4Down = 0x040;
    public const ushort MouseButton4Up = 0x080;
    public const ushort MouseButton5Down = 0x100;
    public const ushort MouseButton5Up = 0x200;
    public const ushort MouseWheel = 0x400;

    /// <summary>
    /// Any mouse button bit, down or up, buttons 1 to 5. Buttons 4 and 5 live in
    /// bits 0x040..0x200, above the low byte that only covers the first three — a
    /// mask that stops at 0x0FF silently mistakes X2 for a mouse move.
    /// </summary>
    public const ushort MouseButtonsAny =
        MouseLeftDown | MouseLeftUp | MouseRightDown | MouseRightUp |
        MouseMiddleDown | MouseMiddleUp | MouseButton4Down | MouseButton4Up |
        MouseButton5Down | MouseButton5Up;

    /// <summary>The "button came up" half of <see cref="MouseButtonsAny"/>.</summary>
    public const ushort MouseButtonsUp =
        MouseLeftUp | MouseRightUp | MouseMiddleUp | MouseButton4Up | MouseButton5Up;

    public const ushort MouseFlagsAbsolute = 0x01;

    /// <summary>sizeof(InterceptionMouseStroke) == 20; 24 gives headroom.</summary>
    public const int StrokeSize = 24;

    private delegate IntPtr CreateContextFn();
    private delegate void DestroyContextFn(IntPtr context);
    private delegate void SetFilterFn(IntPtr context, IntPtr predicate, ushort filter);
    private delegate int ReceiveFn(IntPtr context, int device, IntPtr stroke, uint count);
    private delegate int SendFn(IntPtr context, int device, IntPtr stroke, uint count);
    private delegate int IsKeyboardFn(int device);
    private delegate int IsMouseFn(int device);
    private delegate uint GetHardwareIdFn(IntPtr context, int device, IntPtr buffer, uint size);

    private static bool _loaded;
    private static CreateContextFn _create = null!;
    private static DestroyContextFn _destroy = null!;
    private static SetFilterFn _setFilter = null!;
    private static ReceiveFn _receive = null!;
    private static SendFn _send = null!;
    private static IsKeyboardFn _isKeyboard = null!;
    private static IsMouseFn _isMouse = null!;
    private static GetHardwareIdFn _getHardwareId = null!;
    private static IntPtr _isKeyboardAddr;
    private static IntPtr _isMouseAddr;

    public static string LoadedPath { get; private set; } = "";

    private static IEnumerable<string> CandidatePaths(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            yield return explicitPath!;

        var fromEnv = Environment.GetEnvironmentVariable("PADFORGE_INTERCEPTION_DLL");
        if (!string.IsNullOrWhiteSpace(fromEnv))
            yield return fromEnv!;

        yield return Path.Combine(AppContext.BaseDirectory, "interception.dll");
        yield return Path.Combine(AppContext.BaseDirectory, "native", "interception.dll");
        yield return Path.Combine(AppContext.BaseDirectory, "native", "x64", "interception.dll");

        // Dev-tree fallback: walk up from the output folder to the repo root,
        // where the vendored DLL lives at native\x64\interception.dll. This is
        // what lets a bare `dotnet run` work without -p:InterceptionSource, and
        // it replaces a hard-coded absolute path that only existed on one PC.
        foreach (var probe in RepoRelativeProbes())
            yield return probe;

        yield return "interception.dll";
    }

    /// <summary>
    /// Candidate paths for the vendored native DLL, found by walking up from the
    /// running assembly's folder to the repository root.
    /// </summary>
    private static IEnumerable<string> RepoRelativeProbes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 8 && dir is not null; depth++, dir = dir.Parent)
            yield return Path.Combine(dir.FullName, "native", "x64", "interception.dll");
    }

    /// <summary>
    /// First candidate path that actually exists on disk, falling back to the
    /// last-resort bare name. (Previously this returned the first *listed*
    /// candidate whether or not it existed, which contradicted the name.)
    /// </summary>
    public static string ResolveDllPath(string? explicitPath = null)
    {
        var candidates = CandidatePaths(explicitPath).ToList();
        return candidates.FirstOrDefault(File.Exists) ?? candidates[^1];
    }

    public static void EnsureLoaded(string? explicitPath = null)
    {
        if (_loaded)
            return;

        Exception? last = null;
        foreach (var candidate in CandidatePaths(explicitPath))
        {
            try
            {
                var lib = NativeLibrary.Load(candidate);
                _create = Get<CreateContextFn>(lib, "interception_create_context");
                _destroy = Get<DestroyContextFn>(lib, "interception_destroy_context");
                _setFilter = Get<SetFilterFn>(lib, "interception_set_filter");
                _receive = Get<ReceiveFn>(lib, "interception_receive");
                _send = Get<SendFn>(lib, "interception_send");
                _isKeyboard = Get<IsKeyboardFn>(lib, "interception_is_keyboard");
                _isMouse = Get<IsMouseFn>(lib, "interception_is_mouse");
                _getHardwareId = Get<GetHardwareIdFn>(lib, "interception_get_hardware_id");
                _isKeyboardAddr = NativeLibrary.GetExport(lib, "interception_is_keyboard");
                _isMouseAddr = NativeLibrary.GetExport(lib, "interception_is_mouse");
                LoadedPath = candidate;
                _loaded = true;
                return;

                T Get<T>(IntPtr handle, string name) where T : Delegate
                    => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(handle, name));
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }

        throw new InvalidOperationException(
            "Could not load interception.dll (searched next to the app, PADFORGE_INTERCEPTION_DLL, " +
            "and the repo's native\\x64 folder). Is the Interception driver installed? " + last?.Message, last);
    }

    public static IntPtr CreateContext()
    {
        EnsureLoaded();
        return _create();
    }

    public static void DestroyContext(IntPtr context) => _destroy(context);

    /// <summary>Ask the driver for every keyboard event (predicate: interception_is_keyboard).</summary>
    public static void CaptureKeyboards(IntPtr context) => _setFilter(context, _isKeyboardAddr, FilterKeyAll);

    /// <summary>Ask the driver for every mouse event.</summary>
    public static void CaptureMice(IntPtr context) => _setFilter(context, _isMouseAddr, FilterMouseAll);

    public static int Receive(IntPtr context, int device, IntPtr stroke)
        => _receive(context, device, stroke, 1);

    public static int Send(IntPtr context, int device, IntPtr stroke)
        => _send(context, device, stroke, 1);

    public static bool IsKeyboard(int device) => _isKeyboard(device) != 0;
    public static bool IsMouse(int device) => _isMouse(device) != 0;

    /// <summary>True when a device of that id actually answers on this machine.</summary>
    public static bool Exists(IntPtr context, int device)
    {
        var buffer = new byte[512];
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            return _getHardwareId(context, device, handle.AddrOfPinnedObject(), 512) > 0;
        }
        finally
        {
            handle.Free();
        }
    }

    /// <summary>The device's hardware id (a UTF-16 HID path), or "" when unavailable.</summary>
    public static string HardwareId(IntPtr context, int device)
    {
        var buffer = new byte[1024];
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            var written = _getHardwareId(context, device, handle.AddrOfPinnedObject(), 1024);
            if (written == 0)
                return "";
            return Marshal.PtrToStringUni(handle.AddrOfPinnedObject()) ?? "";
        }
        finally
        {
            handle.Free();
        }
    }
}
