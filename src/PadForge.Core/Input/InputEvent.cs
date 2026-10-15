using System.Globalization;

namespace PadForge.Core.Input;

public enum InputKind
{
    KeyDown,
    KeyUp,
    MouseButtonDown,
    MouseButtonUp,
    MouseMove,
    MouseWheel,
}

/// <summary>One raw input event read from the Interception driver.</summary>
public sealed class InputEvent
{
    public int Device { get; init; }
    public bool IsMouse { get; init; }
    public InputKind Kind { get; init; }

    /// <summary>Keyboard scan code (F = 0x21, W = 0x11, ...).</summary>
    public ushort Code { get; init; }
    public ushort State { get; init; }
    public bool Extended { get; init; }

    public int X { get; init; }
    public int Y { get; init; }
    public short Rolling { get; init; }

    public override string ToString()
    {
        if (!IsMouse)
            return $"kb#{Device} {Kind,-5} code=0x{Code:X2} {ScanCode.Name(Code, Extended)}";

        return Kind switch
        {
            InputKind.MouseMove => $"mouse#{Device} move  dx={X,5} dy={Y,5}",
            InputKind.MouseWheel => $"mouse#{Device} wheel {Rolling}",
            _ => $"mouse#{Device} {Kind,-5} state=0x{State:X3} {InterceptionApi_Names.ButtonName(State)}",
        };
    }
}

/// <summary>Scan-code set 1 names, so console output reads like AutoHotkey's SC0xx.</summary>
public static class ScanCode
{
    private static readonly Dictionary<ushort, string> Names = new()
    {
        [0x01] = "Esc", [0x0E] = "Backspace", [0x0F] = "Tab", [0x1C] = "Enter", [0x39] = "Space",
        [0x0B] = "0", [0x02] = "1", [0x03] = "2", [0x04] = "3", [0x05] = "4", [0x06] = "5",
        [0x07] = "6", [0x08] = "7", [0x09] = "8", [0x0A] = "9", [0x0C] = "-", [0x0D] = "=",
        [0x10] = "Q", [0x11] = "W", [0x12] = "E", [0x13] = "R", [0x14] = "T", [0x15] = "Y",
        [0x16] = "U", [0x17] = "I", [0x18] = "O", [0x19] = "P", [0x1A] = "[", [0x1B] = "]",
        [0x1E] = "A", [0x1F] = "S", [0x20] = "D", [0x21] = "F", [0x22] = "G", [0x23] = "H",
        [0x24] = "J", [0x25] = "K", [0x26] = "L", [0x27] = ";", [0x28] = "'", [0x29] = "`",
        [0x2B] = "\\", [0x2C] = "Z", [0x2D] = "X", [0x2E] = "C", [0x2F] = "V", [0x30] = "B",
        [0x31] = "N", [0x32] = "M", [0x33] = ",", [0x34] = ".", [0x35] = "/",
        [0x1D] = "LCtrl", [0x2A] = "LShift", [0x38] = "LAlt", [0x3A] = "CapsLock",
        [0x3B] = "F1", [0x3C] = "F2", [0x3D] = "F3", [0x3E] = "F4", [0x3F] = "F5", [0x40] = "F6",
        [0x41] = "F7", [0x42] = "F8", [0x43] = "F9", [0x44] = "F10", [0x57] = "F11", [0x58] = "F12",
        [0x47] = "Home", [0x48] = "Up", [0x49] = "PageUp", [0x4B] = "Left", [0x4D] = "Right",
        [0x4F] = "End", [0x50] = "Down", [0x51] = "PageDown", [0x52] = "Insert", [0x53] = "Delete",
    };

    public static string Name(ushort code, bool extended)
    {
        if (!Names.TryGetValue(code, out var name))
            return $"SC{code:X3}";
        return extended ? "E0+" + name : name;
    }

    /// <summary>E0 keys carry 0x100, the same convention the engine's key ids use.</summary>
    private const int ExtendedFlag = 0x100;

    /// <summary>
    /// Reverse of <see cref="Name"/>: a key name back to an engine key id, with
    /// 0x100 set for an "E0+" name. Accepts "R", "F5", "E0+Home" and "SC04B".
    /// Returns -1 when the name is not one we know.
    /// </summary>
    public static int ByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return -1;

        string wanted = name.Trim();
        bool extended = false;
        if (wanted.StartsWith("E0+", StringComparison.OrdinalIgnoreCase))
        {
            extended = true;
            wanted = wanted[3..].Trim();
        }

        if (wanted.StartsWith("SC", StringComparison.OrdinalIgnoreCase) &&
            ushort.TryParse(wanted.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort raw))
            return extended ? ExtendedFlag | raw : raw;

        foreach (var (code, label) in Names)
        {
            if (string.Equals(label, wanted, StringComparison.OrdinalIgnoreCase))
                return extended ? ExtendedFlag | code : code;
        }

        return -1;
    }
}

/// <summary>Small helper to name mouse button bits for console output.</summary>
internal static class InterceptionApi_Names
{
    public static string ButtonName(ushort state)
    {
        var parts = new List<string>();
        if ((state & InterceptionApi.MouseLeftDown) != 0) parts.Add("LMB");
        if ((state & InterceptionApi.MouseLeftUp) != 0) parts.Add("LMB-up");
        if ((state & InterceptionApi.MouseRightDown) != 0) parts.Add("RMB");
        if ((state & InterceptionApi.MouseRightUp) != 0) parts.Add("RMB-up");
        if ((state & InterceptionApi.MouseMiddleDown) != 0) parts.Add("MMB");
        if ((state & InterceptionApi.MouseMiddleUp) != 0) parts.Add("MMB-up");
        if ((state & InterceptionApi.MouseButton4Down) != 0) parts.Add("X1");
        if ((state & InterceptionApi.MouseButton4Up) != 0) parts.Add("X1-up");
        if ((state & InterceptionApi.MouseButton5Down) != 0) parts.Add("X2");
        if ((state & InterceptionApi.MouseButton5Up) != 0) parts.Add("X2-up");
        return parts.Count == 0 ? "" : string.Join("|", parts);
    }
}
