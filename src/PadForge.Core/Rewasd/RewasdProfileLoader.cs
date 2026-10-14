using System.Text.Json;

namespace PadForge.Core.Rewasd;

/// <summary>
/// Reads reWASD profile files (.rewasd). The file is plain JSON whose top-level
/// keys are: schemaVersion, appVersion, config, devices, shifts, masks, mappings.
/// We only decode what the engine needs, and stay tolerant of schema drift so
/// configs shared by other people still load.
/// </summary>
public static class RewasdProfileLoader
{
    public static RewasdProfile Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Load(stream);
    }

    public static RewasdProfile Load(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
        var root = doc.RootElement;
        var config = root.TryGetProperty("config", out var c) ? c : default;

        var (mouseStick, mouseStickByShift) = ReadMouseStick(root);

        return new RewasdProfile
        {
            SchemaVersion = GetDouble(root, "schemaVersion"),
            AppVersion = GetString(root, "appVersion") ?? "",
            AppName = GetString(config, "appName") ?? "",
            Author = GetString(config, "author"),
            Comment = GetString(config, "comment"),
            ProcessNames = ReadStringArray(config, "processNames"),
            Masks = ReadMasks(root),
            Shifts = ReadShifts(root),
            Mappings = ReadMappings(root),
            MouseStick = mouseStick,
            MouseStickByShift = mouseStickByShift,
        };
    }

    private static List<RewasdMask> ReadMasks(JsonElement root)
    {
        var list = new List<RewasdMask>();
        if (!root.TryGetProperty("masks", out var masks) || masks.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var mask in masks.EnumerateArray())
        {
            var set = new List<RewasdBinding>();
            if (mask.TryGetProperty("set", out var s) && s.ValueKind == JsonValueKind.Array)
            {
                foreach (var b in s.EnumerateArray())
                    set.Add(new RewasdBinding(GetInt(b, "deviceId"), GetInt(b, "buttonId"), GetString(b, "description")));
            }
            list.Add(new RewasdMask(GetInt(mask, "id"), set));
        }
        return list;
    }

    private static List<RewasdShift> ReadShifts(JsonElement root)
    {
        var list = new List<RewasdShift>();
        if (!root.TryGetProperty("shifts", out var shifts) || shifts.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var s in shifts.EnumerateArray())
        {
            // Masks a shift does NOT inherit from the base layer. The OFF layer
            // lists nearly every mask, which is what makes it remap nothing.
            var unheritable = new List<int>();
            if (s.TryGetProperty("unheritableMasks", out var um) && um.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in um.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.Number)
                        unheritable.Add(item.GetInt32());
            }

            list.Add(new RewasdShift(
                GetInt(s, "id"),
                GetString(s, "type") ?? "",
                GetString(s, "description") ?? "",
                unheritable));
        }
        return list;
    }

    private static List<RewasdMapping> ReadMappings(JsonElement root)
    {
        var list = new List<RewasdMapping>();
        if (!root.TryGetProperty("mappings", out var mappings) || mappings.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var m in mappings.EnumerateArray())
        {
            int? maskId = null;
            int? shiftId = null;
            RewasdActivator? activator = null;
            if (m.TryGetProperty("condition", out var cond))
            {
                // shiftId is how reWASD says which layer a mapping lives in.
                if (cond.TryGetProperty("shiftId", out var sid) && sid.ValueKind == JsonValueKind.Number)
                    shiftId = sid.GetInt32();

                if (cond.TryGetProperty("mask", out var mask))
                {
                    if (mask.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number)
                        maskId = id.GetInt32();
                    if (mask.TryGetProperty("activator", out var act))
                        activator = new RewasdActivator(GetString(act, "type") ?? "", GetString(act, "mode"));
                }
            }

            int? jumpToLayer = null;
            if (m.TryGetProperty("jumpToLayer", out var jump) && jump.TryGetProperty("layer", out var layer))
                jumpToLayer = layer.GetInt32();

            var gamepad = new List<RewasdGamepadAction>();
            var unmap = false;

            // "hardware": { "unmap": true } sits at the mapping top level.
            if (m.TryGetProperty("hardware", out var hwTop) &&
                hwTop.TryGetProperty("unmap", out var uTop) && uTop.ValueKind == JsonValueKind.True)
            {
                unmap = true;
            }

            if (m.TryGetProperty("macros", out var macros) && macros.ValueKind == JsonValueKind.Array)
            {
                foreach (var macro in macros.EnumerateArray())
                {
                    if (macro.TryGetProperty("gamepad", out var gp))
                    {
                        // 47..50 = stick directions. absolute:true means "put the stick
                        // here", false means "add this deflection" (the ADS recoil bias).
                        bool absolute = true;
                        if (gp.TryGetProperty("absolute", out var ab) &&
                            ab.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            absolute = ab.GetBoolean();
                        }

                        gamepad.Add(new RewasdGamepadAction(
                            GetInt(gp, "buttonId"),
                            GetString(gp, "description"),
                            GetInt(gp, "value"),
                            absolute));
                    }

                    if (macro.TryGetProperty("hardware", out var hw) &&
                        hw.TryGetProperty("unmap", out var u) && u.ValueKind == JsonValueKind.True)
                        unmap = true;
                }
            }

            list.Add(new RewasdMapping
            {
                MaskId = maskId,
                ShiftId = shiftId,
                Activator = activator,
                JumpToLayer = jumpToLayer,
                Gamepad = gamepad,
                UnmapsHardware = unmap,
            });
        }
        return list;
    }

    /// <summary>
    /// Finds the mouse device's stick tuning: base + one entry per shift.
    ///
    /// A shift's stick block is a <b>sparse override</b>: reWASD writes only the
    /// fields it wants to change and inherits the rest from the base block. The
    /// reference config's "para" layer is exactly that — it sets
    /// <c>scaleFactorX</c> to 5000 and says nothing about <c>scaleFactorY</c>, so
    /// vertical keeps the base 700 rather than dropping to zero.
    /// </summary>
    private static (MouseStickSettings? Base, Dictionary<int, MouseStickSettings> ByShift) ReadMouseStick(JsonElement root)
    {
        var byShift = new Dictionary<int, MouseStickSettings>();

        if (!root.TryGetProperty("devices", out var devices) ||
            !devices.TryGetProperty("hardware", out var hardware) ||
            hardware.ValueKind != JsonValueKind.Array)
        {
            return (null, byShift);
        }

        MouseStickSettings? baseStick = null;
        foreach (var device in hardware.EnumerateArray())
        {
            if (device.TryGetProperty("default", out var def) && def.TryGetProperty("stick", out var stick))
                baseStick = ReadStick(stick, null);
        }

        foreach (var device in hardware.EnumerateArray())
        {
            if (!device.TryGetProperty("shifts", out var shifts) || shifts.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var s in shifts.EnumerateArray())
            {
                if (s.TryGetProperty("shiftId", out var sid) && s.TryGetProperty("stick", out var h))
                    byShift[sid.GetInt32()] = ReadStick(h, baseStick);
            }
        }
        return (baseStick, byShift);
    }

    private static MouseStickSettings ReadStick(JsonElement stick, MouseStickSettings? inherit)
    {
        var inherited = new List<string>();

        var curveX = new List<RewasdCurvePoint>();
        var curveY = new List<RewasdCurvePoint>();
        bool hasCurves = false;
        if (stick.TryGetProperty("curves", out var curves) &&
            curves.TryGetProperty("points", out var points))
        {
            hasCurves = true;
            curveX = ReadPoints(points, "horizontal");
            curveY = ReadPoints(points, "vertical");
        }

        if (!hasCurves)
            inherited.Add("curves");

        IReadOnlyList<RewasdCurvePoint> outX = hasCurves
            ? curveX
            : inherit?.CurveX ?? Array.Empty<RewasdCurvePoint>();
        IReadOnlyList<RewasdCurvePoint> outY = hasCurves
            ? curveY
            : inherit?.CurveY ?? Array.Empty<RewasdCurvePoint>();

        return new MouseStickSettings
        {
            Smoothing = OrInherit(stick, "smoothing", inherit?.Smoothing, "smoothing", inherited),
            NoiseFilter = OrInherit(stick, "noiseFilter", inherit?.NoiseFilter, "noiseFilter", inherited),
            ScaleFactorX = OrInherit(stick, "scaleFactorX", inherit?.ScaleFactorX, "scaleFactorX", inherited),
            ScaleFactorY = OrInherit(stick, "scaleFactorY", inherit?.ScaleFactorY, "scaleFactorY", inherited),
            CurveX = outX,
            CurveY = outY,
            InheritedFields = inherited,
        };
    }

    /// <summary>Reads an int, falling back to the base layer's value when absent.</summary>
    private static int OrInherit(
        JsonElement e,
        string name,
        int? fallback,
        string label,
        List<string> inherited)
    {
        if (e.ValueKind == JsonValueKind.Object &&
            e.TryGetProperty(name, out var v) &&
            v.ValueKind == JsonValueKind.Number)
        {
            return v.GetInt32();
        }

        if (fallback is int value)
        {
            inherited.Add(label);
            return value;
        }
        return 0;
    }

    private static List<RewasdCurvePoint> ReadPoints(JsonElement points, string axis)
    {
        var list = new List<RewasdCurvePoint>();
        if (!points.TryGetProperty(axis, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var p in arr.EnumerateArray())
            list.Add(new RewasdCurvePoint(GetInt(p, "value"), GetInt(p, "travel")));
        return list;
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object ||
            !e.TryGetProperty(name, out var arr) ||
            arr.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }
        var list = new List<string>();
        foreach (var item in arr.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String)
                list.Add(item.GetString()!);
        return list;
    }

    private static string? GetString(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object &&
           e.TryGetProperty(name, out var v) &&
           v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static int GetInt(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object &&
           e.TryGetProperty(name, out var v) &&
           v.ValueKind == JsonValueKind.Number
            ? v.GetInt32()
            : 0;

    private static double GetDouble(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object &&
           e.TryGetProperty(name, out var v) &&
           v.ValueKind == JsonValueKind.Number
            ? v.GetDouble()
            : 0;
}
