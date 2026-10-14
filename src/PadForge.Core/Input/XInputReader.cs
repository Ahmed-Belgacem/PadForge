using System.Runtime.InteropServices;

namespace PadForge.Core.Input;

/// <summary>One XInput reading, in the same units the engine uses (short axes).</summary>
public readonly record struct XInputSample(
    bool Connected,
    short LeftX,
    short LeftY,
    short RightX,
    short RightY,
    byte LeftTrigger,
    byte RightTrigger,
    ushort Buttons);

/// <summary>
/// Reads XInput controller slots. The identification probe uses this to watch
/// what reWASD's virtual controller actually outputs, because for a "360" profile
/// that pad is an XInput device and the right stick is exactly what we are trying
/// to model.
///
/// Prefers <c>XInputGetStateEx</c> (ordinal 100 of xinput1_4/1_3), which reports
/// the guide button too; falls back to the plain named export on xinput9_1_0.
/// </summary>
public static class XInputReader
{
    private const uint ErrorSuccess = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short LeftX;
        public short LeftY;
        public short RightX;
        public short RightY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint PacketNumber;
        public XInputGamepad Gamepad;
    }

    private delegate uint GetStateFn(uint index, ref XInputState state);

    private static readonly GetStateFn? GetState;
    private static readonly string LibraryName;

    /// <summary>Number of slots XInput exposes.</summary>
    public const int SlotCount = 4;

    static XInputReader()
    {
        foreach (var name in new[] { "xinput1_4.dll", "xinput1_3.dll", "xinput9_1_0.dll" })
        {
            if (!NativeLibrary.TryLoad(name, out var lib))
                continue;

            if (name != "xinput9_1_0.dll")
            {
                if (NativeLibrary.TryGetExport(lib, "#100", out var ex))
                {
                    GetState = Marshal.GetDelegateForFunctionPointer<GetStateFn>(ex);
                    LibraryName = name + " (XInputGetStateEx)";
                    return;
                }
            }

            if (NativeLibrary.TryGetExport(lib, "XInputGetState", out var named))
            {
                GetState = Marshal.GetDelegateForFunctionPointer<GetStateFn>(named);
                LibraryName = name;
                return;
            }
        }

        LibraryName = "";
    }

    public static bool Available => GetState is not null;

    public static string Description =>
        GetState is null ? "(XInput unavailable)" : LibraryName;

    public static bool TryRead(int index, out XInputSample sample)
    {
        sample = default;
        if (GetState is null || index < 0 || index >= SlotCount)
            return false;

        var state = default(XInputState);
        if (GetState((uint)index, ref state) != ErrorSuccess)
            return false;

        var g = state.Gamepad;
        sample = new XInputSample(
            Connected: true,
            LeftX: g.LeftX,
            LeftY: g.LeftY,
            RightX: g.RightX,
            RightY: g.RightY,
            LeftTrigger: g.LeftTrigger,
            RightTrigger: g.RightTrigger,
            Buttons: g.Buttons);
        return true;
    }

    /// <summary>Slots that currently answer.</summary>
    public static List<int> ConnectedSlots()
    {
        var slots = new List<int>();
        for (int i = 0; i < SlotCount; i++)
            if (TryRead(i, out _))
                slots.Add(i);
        return slots;
    }
}
