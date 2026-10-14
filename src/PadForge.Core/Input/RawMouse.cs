using System.Runtime.InteropServices;

namespace PadForge.Core.Input;

/// <summary>
/// Reads the physical mouse through Raw Input.
///
/// This exists for the identification probe's passive mode: a *running* remapper
/// (reWASD) and PadForge can both watch the same physical mouse at once, so we can
/// pair the counts we see with the stick the remapper emits, without injecting
/// anything and without a filter driver. Nothing is swallowed and no driver is
/// required — it registers for raw mouse input with <c>RIDEV_INPUTSINK</c> so the
/// events arrive even while its window is not focused.
/// </summary>
public sealed class RawMouse : IPhysicalMouse
{
    private const int WM_INPUT = 0x00FF;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const ushort HID_USAGE_PAGE_GENERIC = 0x01;
    private const ushort HID_USAGE_GENERIC_MOUSE = 0x02;
    private const int MOUSE_MOVE_ABSOLUTE = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWMOUSE
    {
        public ushort usFlags;
        public ushort usButtonFlags;
        public ushort usButtonData;
        public uint ulRawButtons;
        public int lLastX;
        public int lLastY;
        public uint ulExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUT
    {
        public RAWINPUTHEADER header;
        public RAWMOUSE mouse;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public IntPtr lpszMenuName;
        public IntPtr lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint dwExStyle, IntPtr lpClassName, IntPtr lpWindowName, uint dwStyle,
        int x, int y, int width, int height,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterClass(IntPtr lpClassName, IntPtr hInstance);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern sbyte GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetModuleHandle(IntPtr lpModuleName);

    // The delegate is bound to this instance and kept alive by the field, so the
    // window procedure needs no GWLP_USERDATA round-trip.
    private readonly WndProcDelegate _wndProc;
    private readonly IntPtr _hInstance;
    private readonly IntPtr _className;
    private readonly object _gate = new();
    private Thread? _thread;
    private IntPtr _hwnd;
    private long _pendingX;
    private long _pendingY;
    private bool _disposed;

    private RawMouse()
    {
        _wndProc = WndProc;
        _hInstance = GetModuleHandle(IntPtr.Zero);
        _className = Marshal.StringToHGlobalUni("PadForgeRawMouse_" + Guid.NewGuid().ToString("N"));
    }

    /// <summary>True once the window is up and raw mouse input is registered.</summary>
    public bool Started { get; private set; }

    /// <summary>Fault detail when <see cref="Started"/> is false.</summary>
    public string? Error { get; private set; }

    public string Description => "(Raw Input)";

    public static RawMouse Start()
    {
        var raw = new RawMouse();
        raw.RunMessageLoop();
        return raw;
    }

    /// <summary>Deltas accumulated since the previous call. Reading resets them.</summary>
    public (int Dx, int Dy) TakeDeltas()
    {
        lock (_gate)
        {
            int dx = (int)_pendingX;
            int dy = (int)_pendingY;
            _pendingX = 0;
            _pendingY = 0;
            return (dx, dy);
        }
    }

    private void RunMessageLoop()
    {
        var ready = new ManualResetEventSlim(false);
        _thread = new Thread(() =>
        {
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = _hInstance,
                lpszClassName = _className,
            };

            if (RegisterClassEx(ref wc) == 0)
            {
                Error = "RegisterClassEx failed (" + Marshal.GetLastWin32Error() + ")";
                ready.Set();
                return;
            }

            _hwnd = CreateWindowEx(0, _className, IntPtr.Zero, 0, 0, 0, 0, 0,
                                   IntPtr.Zero, IntPtr.Zero, _hInstance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
            {
                Error = "CreateWindowEx failed (" + Marshal.GetLastWin32Error() + ")";
                ready.Set();
                return;
            }

            var device = new RAWINPUTDEVICE
            {
                usUsagePage = HID_USAGE_PAGE_GENERIC,
                usUsage = HID_USAGE_GENERIC_MOUSE,
                dwFlags = RIDEV_INPUTSINK,
                hwndTarget = _hwnd,
            };

            if (!RegisterRawInputDevices(new[] { device }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
            {
                Error = "RegisterRawInputDevices failed (" + Marshal.GetLastWin32Error() + ")";
                ready.Set();
                return;
            }

            Started = true;
            ready.Set();

            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        })
        {
            IsBackground = true,
            Name = "PadForge.RawMouse",
        };

        _thread.Start();
        ready.Wait(3000);
        if (!Started)
            Error ??= "raw mouse window did not come up in time";
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_INPUT)
        {
            uint size = (uint)Marshal.SizeOf<RAWINPUT>();
            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                uint read = GetRawInputData(lParam, RID_INPUT, buffer, ref size, (uint)Marshal.SizeOf<RAWINPUTHEADER>());
                if (read > 0 && read != uint.MaxValue)
                {
                    var raw = Marshal.PtrToStructure<RAWINPUT>(buffer);
                    if ((raw.mouse.usFlags & MOUSE_MOVE_ABSOLUTE) == 0)
                    {
                        lock (_gate)
                        {
                            _pendingX += raw.mouse.lLastX;
                            _pendingY += raw.mouse.lLastY;
                        }
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            return IntPtr.Zero;
        }

        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_hwnd != IntPtr.Zero)
        {
            PostMessage(_hwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
            _thread?.Join(1000);
            DestroyWindow(_hwnd);
        }
        UnregisterClass(_className, _hInstance);
        Marshal.FreeHGlobal(_className);
    }
}
