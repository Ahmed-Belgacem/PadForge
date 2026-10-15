using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace PadForge.Core.Input;

/// <summary>
/// Takes the physical mouse's HID collection <b>exclusively</b> and reads it here,
/// which is what actually makes Warzone keep aim assist armed.
///
/// Why this exists (measured on the user's PC, status §18a / §27):
/// reWASD does not run a mouse filter driver — it has no kernel mouse/keyboard
/// filter at all (its only drivers are the virtual Bluetooth pad `wjl19drv` and an
/// NDIS "xboxwirelessinput" filter). Instead it <b>opens the physical mouse and
/// keyboard HID collections with no sharing</b>, so Windows itself — the mouse
/// class stack and therefore Raw Input, which is what Warzone reads — never
/// receives a report. `hidscan` shows exactly that: while reWASD runs, the mouse
/// collection (usagePage 1 / usage 2) and every keyboard collection fail with
/// <c>err=5 ACCESS_DENIED</c>, Raw Input sees 0 packets, and the cursor is pinned.
///
/// Interception sits in the mouse <i>class</i> stack. It can swallow strokes that
/// reach it, but it cannot make the game's Raw Input feed go dark, because that
/// feed is taken below it. Holding the collection exclusively can, and it needs no
/// driver at all — so this is the one piece that brings PadForge level with reWASD.
///
/// The keyboard is deliberately left alone: reWASD keeps its keyboard unmuted
/// (`EnhancedKeyboardMute: 0`) and still gets aim assist, so only the mouse matters
/// (§27g). Keys keep working through Interception as they always have.
/// </summary>
public sealed class HidMouseGrab : IDisposable
{
    private static readonly Guid GuidDevInterfaceHid = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    private const uint DigcfPresent = 0x02;
    private const uint DigcfDeviceInterface = 0x10;
    private const int HidpInput = 0;
    private const int HidpStatusSuccess = 0x00110000;
    private const uint GenericRead = 0x80000000;
    private const uint OpenExisting = 3;
    private const uint FileShareReadWrite = 0x00000003;
    private const int ErrorAccessDenied = 5;

    private const ushort UsagePageGeneric = 0x01;
    private const ushort UsagePageButton = 0x09;
    private const ushort UsageMouse = 0x02;
    private const ushort UsageX = 0x30;
    private const ushort UsageY = 0x31;

    private readonly List<Reader> _readers = new();
    private readonly ConcurrentQueue<InputEvent> _events = new();
    private bool _disposed;

    /// <summary>How many collections we actually own; 0 means the grab failed.</summary>
    public int Collections => _readers.Count;

    public bool Started => _readers.Count > 0;

    /// <summary>Why we could not take the mouse, when we could not.</summary>
    public string? Error { get; private set; }

    /// <summary>
    /// Takes every physical mouse collection exclusively. Fails (returns a grab with
    /// <see cref="Started"/> false and a reason) when something else — typically
    /// reWASD — already holds them, or when the process is not allowed to.
    /// </summary>
    public static HidMouseGrab Start()
    {
        var grab = new HidMouseGrab();

        Guid hidGuid = GuidDevInterfaceHid;
        IntPtr set = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero,
                                         DigcfPresent | DigcfDeviceInterface);
        if (set == new IntPtr(-1))
        {
            grab.Error = "SetupDiGetClassDevs failed (" + Marshal.GetLastWin32Error() + ")";
            return grab;
        }

        int denied = 0;
        try
        {
            var data = new SpDeviceInterfaceData { CbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out uint needed, IntPtr.Zero);
                if (needed == 0)
                    continue;

                IntPtr buffer = Marshal.AllocHGlobal((int)needed);
                try
                {
                    Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, needed, out _, IntPtr.Zero))
                        continue;
                    string path = Marshal.PtrToStringUni(buffer + 4) ?? "";
                    if (path.Length == 0)
                        continue;
                    var (reader, deniedOpen) = grab.TryTake(path);
                    if (reader is not null)
                        grab._readers.Add(reader);
                    else if (deniedOpen)
                        denied++;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }

        if (!grab.Started)
            grab.Error = denied > 0
                ? "the mouse's HID collection is already held exclusively by another program (err=5) - is reWASD running?"
                : "no mouse HID collection could be taken exclusively";

        return grab;
    }

    /// <summary>
    /// Takes one collection, if it is a mouse. It is inspected with sharing on first,
    /// so a keyboard collection is handed straight back without ever being taken away
    /// from Windows even for a moment; only the mouse is then reopened exclusively.
    /// </summary>
    private (Reader? Reader, bool Denied) TryTake(string path)
    {
        if (!IsMouseCollection(path, out bool denied))
            return (null, denied);

        IntPtr handle = CreateFile(path, GenericRead, 0 /* no sharing: ours alone */,
                                   IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle == new IntPtr(-1))
            return (null, Marshal.GetLastWin32Error() == ErrorAccessDenied);

        if (!HidD_GetPreparsedData(handle, out IntPtr preparsed))
        {
            CloseHandle(handle);
            return (null, false);
        }

        var caps = new HidpCaps();
        int length = HidP_GetCaps(preparsed, ref caps) == HidpStatusSuccess
            ? caps.InputReportByteLength
            : 0;

        if (length <= 0)
        {
            HidD_FreePreparsedData(preparsed);
            CloseHandle(handle);
            return (null, false);
        }

        var reader = new Reader(this, handle, preparsed, length);
        reader.Start();
        return (reader, false);
    }

    /// <summary>Opens a collection just long enough to read its capabilities.</summary>
    private static bool IsMouseCollection(string path, out bool denied)
    {
        denied = false;

        IntPtr handle = CreateFile(path, GenericRead, FileShareReadWrite,
                                   IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle == new IntPtr(-1))
        {
            denied = Marshal.GetLastWin32Error() == ErrorAccessDenied;
            return false;
        }

        try
        {
            if (!HidD_GetPreparsedData(handle, out IntPtr preparsed))
                return false;

            try
            {
                var caps = new HidpCaps();
                return HidP_GetCaps(preparsed, ref caps) == HidpStatusSuccess &&
                       caps.InputReportByteLength > 0 &&
                       caps.UsagePage == UsagePageGeneric &&
                       caps.Usage == UsageMouse;
            }
            finally
            {
                HidD_FreePreparsedData(preparsed);
            }
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private void Emit(InputEvent ev) => _events.Enqueue(ev);

    /// <summary>
    /// Hands the events decoded since the last call to the sink and clears them.
    /// Called from the engine's own loop, so the engine's state is only ever touched
    /// from one thread.
    /// </summary>
    public int Drain(List<InputEvent> sink)
    {
        int count = 0;
        while (_events.TryDequeue(out var ev))
        {
            sink.Add(ev);
            count++;
        }
        return count;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        foreach (var reader in _readers)
            reader.Stop();
        _readers.Clear();
    }

    /// <summary>Reads one owned collection and turns reports into engine events.</summary>
    private sealed class Reader
    {
        private readonly HidMouseGrab _owner;
        private readonly IntPtr _handle;
        private readonly IntPtr _preparsed;
        private readonly byte[] _buffer;
        private readonly Thread _thread;
        private volatile bool _running = true;

        private readonly ushort[] _usages = new ushort[16];
        private readonly bool[] _down = new bool[6]; // 1..5 = L, R, M, X1, X2

        public Reader(HidMouseGrab owner, IntPtr handle, IntPtr preparsed, int length)
        {
            _owner = owner;
            _handle = handle;
            _preparsed = preparsed;
            _buffer = new byte[length];
            _thread = new Thread(Loop) { IsBackground = true, Name = "PadForge.HidMouseGrab" };
        }

        public void Start() => _thread.Start();

        private void Loop()
        {
            while (_running)
            {
                if (!ReadFile(_handle, _buffer, (uint)_buffer.Length, out uint read, IntPtr.Zero))
                    break;
                if (read == 0)
                    continue;

                Decode(read);
            }
        }

        /// <summary>X/Y and the five standard buttons, straight out of the report.</summary>
        private void Decode(uint reportLength)
        {
            if (HidP_GetUsageValue(HidpInput, UsagePageGeneric, 0, UsageX, out uint x, _preparsed, _buffer, reportLength) == HidpStatusSuccess &&
                HidP_GetUsageValue(HidpInput, UsagePageGeneric, 0, UsageY, out uint y, _preparsed, _buffer, reportLength) == HidpStatusSuccess)
            {
                int dx = unchecked((short)x);
                int dy = unchecked((short)y);
                if (dx != 0 || dy != 0)
                {
                    _owner.Emit(new InputEvent
                    {
                        Device = -1,
                        IsMouse = true,
                        Kind = InputKind.MouseMove,
                        X = dx,
                        Y = dy,
                    });
                }
            }

            var pressed = ReadButtons(reportLength);
            for (int id = 1; id <= 5; id++)
            {
                bool now = pressed[id];
                if (now == _down[id])
                    continue;
                _down[id] = now;

                _owner.Emit(new InputEvent
                {
                    Device = -1,
                    IsMouse = true,
                    Kind = now ? InputKind.MouseButtonDown : InputKind.MouseButtonUp,
                    // The engine reads the button identity out of State, the same way
                    // it does for a stroke that came from Interception.
                    State = ButtonState(id, now),
                });
            }
        }

        private bool[] ReadButtons(uint reportLength)
        {
            var result = new bool[6];
            uint length = (uint)_usages.Length;
            Array.Clear(_usages);
            if (HidP_GetUsages(HidpInput, UsagePageButton, 0, _usages, ref length, _preparsed, _buffer, reportLength) != HidpStatusSuccess)
                return result;

            for (uint i = 0; i < length; i++)
            {
                ushort u = _usages[i];
                if (u >= 1 && u <= 5)
                    result[u] = true;
            }
            return result;
        }

        private static ushort ButtonState(int id, bool down) => id switch
        {
            1 => down ? InterceptionApi.MouseLeftDown : InterceptionApi.MouseLeftUp,
            2 => down ? InterceptionApi.MouseRightDown : InterceptionApi.MouseRightUp,
            3 => down ? InterceptionApi.MouseMiddleDown : InterceptionApi.MouseMiddleUp,
            4 => down ? InterceptionApi.MouseButton4Down : InterceptionApi.MouseButton4Up,
            _ => down ? InterceptionApi.MouseButton5Down : InterceptionApi.MouseButton5Up,
        };

        public void Stop()
        {
            _running = false;
            CancelIoEx(_handle, IntPtr.Zero);
            CloseHandle(_handle);
            HidD_FreePreparsedData(_preparsed);
            _thread.Join(500);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public uint CbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidpCaps
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData,
        ref Guid interfaceClassGuid, uint memberIndex, ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData, IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(IntPtr hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, ref HidpCaps capabilities);

    [DllImport("hid.dll")]
    private static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort linkCollection,
        ushort usage, out uint usageValue, IntPtr preparsedData, byte[] report, uint reportLength);

    [DllImport("hid.dll")]
    private static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort linkCollection,
        ushort[] usageList, ref uint usageLength, IntPtr preparsedData, byte[] report, uint reportLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(IntPtr file, byte[] buffer, uint bytesToRead, out uint bytesRead, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(IntPtr file, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
