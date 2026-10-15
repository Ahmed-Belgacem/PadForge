using System.Runtime.InteropServices;

namespace PadForge.Core.Input;

/// <summary>
/// A physical mouse the identification probe can read. Implemented by
/// <see cref="RawMouse"/> (Raw Input) and <see cref="HidMouse"/> (direct HID).
/// </summary>
public interface IPhysicalMouse : IDisposable
{
    bool Started { get; }
    string? Error { get; }
    string Description { get; }

    /// <summary>Deltas accumulated since the previous call. Reading resets them.</summary>
    (int Dx, int Dy) TakeDeltas();
}

/// <summary>
/// Reads a physical mouse straight from its HID collection, below the Windows
/// mouse class stack.
///
/// This matters for the identification probe: a remapper that has grabbed the
/// pointer (reWASD's active mouse-to-stick layer) hides it from Raw Input, so
/// <see cref="RawMouse"/> sees nothing while the remapper is working. The HID
/// stream underneath is untouched, so this still reports the true counts. No
/// driver and no elevation are required.
/// </summary>
public sealed class HidMouse : IPhysicalMouse
{
    private static readonly Guid GuidDevInterfaceHid = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    private const uint DigcfPresent = 0x02;
    private const uint DigcfDeviceInterface = 0x10;
    private const int HidpInput = 0;
    private const int HidpStatusSuccess = 0x00110000;
    private const uint GenericRead = 0x80000000;
    private const uint FileShareRead = 1;
    private const uint FileShareWrite = 2;
    private const uint OpenExisting = 3;

    private const ushort UsagePageGeneric = 0x01;
    private const ushort UsageMouse = 0x02;
    private const ushort UsageX = 0x30;
    private const ushort UsageY = 0x31;

    private readonly List<Reader> _readers = new();
    private readonly object _gate = new();
    private long _pendingX;
    private long _pendingY;
    private bool _disposed;

    public bool Started { get; private set; }
    public string? Error { get; private set; }
    public string Description { get; private set; } = "(HID)";

    public static HidMouse Start()
    {
        var mouse = new HidMouse();
        mouse.OpenAll();
        return mouse;
    }

    /// <summary>Enumerates HID collections and reports what each looks like.</summary>
    public static List<string> Diagnose()
    {
        var lines = new List<string>();
        Guid hidGuid = GuidDevInterfaceHid;
        IntPtr set = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero,
                                         DigcfPresent | DigcfDeviceInterface);
        if (set == new IntPtr(-1))
        {
            lines.Add("SetupDiGetClassDevs failed (" + Marshal.GetLastWin32Error() + ")");
            return lines;
        }

        try
        {
            var data = new SpDeviceInterfaceData { CbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>() };
            int found = 0;
            int mice = 0, miceSharedDenied = 0, miceExclDenied = 0, keyboards = 0;
            lines.Add($"elevated={Environment.IsPrivilegedProcess}  (mouse takes need an elevated process)");
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out uint needed, IntPtr.Zero);
                if (needed == 0)
                {
                    lines.Add($"[{i}] detail size failed err={Marshal.GetLastWin32Error()}");
                    continue;
                }

                IntPtr buffer = Marshal.AllocHGlobal((int)needed);
                string path;
                try
                {
                    Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, needed, out _, IntPtr.Zero))
                    {
                        lines.Add($"[{i}] detail failed err={Marshal.GetLastWin32Error()}");
                        continue;
                    }
                    path = Marshal.PtrToStringUni(buffer + 4) ?? "";
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }

                found++;

                // Probe 1: open the way everything else does (sharing on).
                ushort up = 0, us = 0;
                int inLen = 0;
                string shared;
                IntPtr h = CreateFile(path, GenericRead, FileShareRead | FileShareWrite,
                                      IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                if (h == new IntPtr(-1))
                {
                    shared = $"FAILED err={Marshal.GetLastWin32Error()}";
                }
                else
                {
                    shared = "ok";
                    if (HidD_GetPreparsedData(h, out IntPtr pp))
                    {
                        var caps = new HidpCaps();
                        if (HidP_GetCaps(pp, ref caps) == HidpStatusSuccess)
                        {
                            up = caps.UsagePage;
                            us = caps.Usage;
                            inLen = caps.InputReportByteLength;
                        }
                        HidD_FreePreparsedData(pp);
                    }
                    CloseHandle(h);
                }

                // Probe 2: open with no sharing at all - what the grab needs.
                string exclusive;
                IntPtr hx = CreateFile(path, GenericRead, 0, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                if (hx == new IntPtr(-1))
                    exclusive = $"FAILED err={Marshal.GetLastWin32Error()}";
                else
                {
                    exclusive = "ok";
                    CloseHandle(hx);
                }

                bool isMouse = up == UsagePageGeneric && us == UsageMouse;
                bool isKbd = up == UsagePageGeneric && us == 0x06;
                if (isMouse) { mice++; if (shared != "ok") miceSharedDenied++; if (exclusive != "ok") miceExclDenied++; }
                if (isKbd) keyboards++;

                lines.Add($"{path}\n    {up:X2}/{us:X2} kind={(isMouse ? "MOUSE" : isKbd ? "keyboard" : "other")} inLen={inLen}" +
                          $"\n    shared={shared}   exclusive={exclusive}{(isMouse ? "   <== this is the one the grab needs" : "")}");
            }

            lines.Add($"({found} HID interface(s); mouse={mice} [shared-denied={miceSharedDenied}, exclusive-denied={miceExclDenied}], keyboard={keyboards})");
            lines.Add(mice == 0
                ? "No collection reports usage 1/2 - the physical mouse is hidden from this process entirely."
                : miceExclDenied > 0
                    ? "The mouse collection exists but cannot be taken exclusively: something already owns it."
                    : "The mouse collection can be taken exclusively right now.");
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }

        return lines;
    }

    private void OpenAll()
    {
        Guid hidGuid = GuidDevInterfaceHid;
        IntPtr set = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero,
                                         DigcfPresent | DigcfDeviceInterface);
        if (set == new IntPtr(-1))
        {
            Error = "SetupDiGetClassDevs failed (" + Marshal.GetLastWin32Error() + ")";
            return;
        }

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
                    // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA is 8 on x64, 6 on x86.
                    Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, needed, out _, IntPtr.Zero))
                        continue;

                    string path = Marshal.PtrToStringUni(buffer + 4) ?? "";
                    if (path.Length > 0)
                        TryOpen(path);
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

        Started = _readers.Count > 0;
        if (!Started)
            Error ??= "no readable mouse HID collection found";

        Description = Started
            ? $"(HID x{_readers.Count})"
            : "(HID, none)";
    }

    private void TryOpen(string path)
    {
        IntPtr handle = CreateFile(path, GenericRead, FileShareRead | FileShareWrite,
                                   IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle == new IntPtr(-1))
            return;

        if (!HidD_GetPreparsedData(handle, out IntPtr preparsed))
        {
            CloseHandle(handle);
            return;
        }

        var caps = new HidpCaps();
        if (HidP_GetCaps(preparsed, ref caps) != HidpStatusSuccess ||
            caps.InputReportByteLength == 0 ||
            caps.UsagePage != UsagePageGeneric ||
            caps.Usage != UsageMouse)
        {
            HidD_FreePreparsedData(preparsed);
            CloseHandle(handle);
            return;
        }

        var reader = new Reader(this, handle, preparsed, caps.InputReportByteLength);
        _readers.Add(reader);
        reader.Start();
    }

    private void Add(int dx, int dy)
    {
        lock (_gate)
        {
            _pendingX += dx;
            _pendingY += dy;
        }
    }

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

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        foreach (var reader in _readers)
            reader.Stop();
        _readers.Clear();
    }

    private sealed class Reader
    {
        private readonly HidMouse _owner;
        private readonly IntPtr _handle;
        private readonly IntPtr _preparsed;
        private readonly byte[] _buffer;
        private readonly Thread _thread;
        private volatile bool _running = true;

        public Reader(HidMouse owner, IntPtr handle, IntPtr preparsed, int length)
        {
            _owner = owner;
            _handle = handle;
            _preparsed = preparsed;
            _buffer = new byte[length];
            _thread = new Thread(Loop) { IsBackground = true, Name = "PadForge.HidMouse" };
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

                if (HidP_GetUsageValue(HidpInput, UsagePageGeneric, 0, UsageX, out uint x, _preparsed, _buffer, read) == HidpStatusSuccess &&
                    HidP_GetUsageValue(HidpInput, UsagePageGeneric, 0, UsageY, out uint y, _preparsed, _buffer, read) == HidpStatusSuccess)
                {
                    _owner.Add(unchecked((short)x), unchecked((short)y));
                }
            }
        }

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
