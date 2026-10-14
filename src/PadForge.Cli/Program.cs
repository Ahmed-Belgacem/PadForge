using PadForge.Core.Output;
using PadForge.Core.Rewasd;

// PadForge CLI.
//   (no args)              run the output smoke test (virtual pad)
//   import <file.rewasd>   parse and summarise a reWASD config

if (args.Length > 0 && (args[0] == "import" || args[0] == "inspect"))
    return RunImport(args);

if (args.Length > 0 && args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine("PadForge CLI");
    Console.WriteLine("  (no args)             run the virtual-pad output smoke test");
    Console.WriteLine("  import <file.rewasd>  parse and summarise a reWASD profile");
    return 0;
}

return RunOutputSmokeTest();

static int RunImport(string[] args)
{
    if (args.Length < 2)
    {
        Console.WriteLine("usage: import <file.rewasd>");
        return 2;
    }

    string path = args[1];
    if (!File.Exists(path))
    {
        Console.WriteLine("file not found: " + path);
        return 2;
    }

    RewasdProfile p;
    try
    {
        p = RewasdProfileLoader.Load(path);
    }
    catch (Exception ex)
    {
        Console.WriteLine("could not parse: " + ex.GetType().Name + ": " + ex.Message);
        return 1;
    }

    Console.WriteLine("=== reWASD profile ===");
    Console.WriteLine($"file        : {path}");
    Console.WriteLine($"appName     : {p.AppName}");
    Console.WriteLine($"author      : {p.Author ?? "-"}");
    Console.WriteLine($"comment     : {p.Comment ?? "-"}");
    Console.WriteLine($"appVersion  : {p.AppVersion}   schemaVersion: {p.SchemaVersion}");
    if (p.ProcessNames.Count > 0)
        Console.WriteLine("processes   : " + string.Join(", ", p.ProcessNames));

    Console.WriteLine();
    Console.WriteLine($"shifts ({p.Shifts.Count}):");
    foreach (var s in p.Shifts)
        Console.WriteLine($"  #{s.Id}  {s.Description}  ({s.Type})");

    Console.WriteLine();
    Console.WriteLine($"masks ({p.Masks.Count}):");
    foreach (var m in p.Masks)
        Console.WriteLine("  " + m);

    int macros = p.Mappings.Count(m => m.Gamepad.Count > 0);
    int jumps = p.Mappings.Count(m => m.JumpToLayer is not null);
    int unmaps = p.Mappings.Count(m => m.UnmapsHardware);
    Console.WriteLine();
    Console.WriteLine($"mappings ({p.Mappings.Count}):  gamepad={macros}  jumpToLayer={jumps}  unmapHardware={unmaps}");

    Console.WriteLine();
    Console.WriteLine("mouse -> right stick:");
    PrintStick("default", p.MouseStick);
    foreach (var kv in p.MouseStickByShift.OrderBy(k => k.Key))
        PrintStick($"shift #{kv.Key} ({p.ShiftDescription(kv.Key)})", kv.Value);

    Console.WriteLine();
    Console.WriteLine("gamepad targets by mask (base):");
    foreach (var group in p.Mappings.Where(m => m.MaskId is not null).GroupBy(m => m.MaskId!.Value).OrderBy(g => g.Key))
    {
        var first = group.First();
        string target = first.Gamepad.Count > 0
            ? string.Join(" + ", first.Gamepad)
            : first.JumpToLayer is not null ? $"JUMP TO LAYER {first.JumpToLayer}" : "-";
        var mask = p.MaskById(group.Key);
        string maskText = mask is null ? "?" : string.Join(" + ", mask.Set);
        Console.WriteLine($"  mask {group.Key,2}  {maskText,-32} -> {target}");
    }

    return 0;
}

static void PrintStick(string label, MouseStickSettings? s)
{
    if (s is null)
    {
        Console.WriteLine($"  {label}: (none)");
        return;
    }
    Console.WriteLine($"  {label}: smoothing={s.Smoothing} noiseFilter={s.NoiseFilter} scaleX={s.ScaleFactorX} scaleY={s.ScaleFactorY}");
    if (s.CurveX.Count > 0)
        Console.WriteLine("      curve X: " + string.Join(", ", s.CurveX.Select(c => $"{c.Value}@{c.Travel}")));
    if (s.CurveY.Count > 0)
        Console.WriteLine("      curve Y: " + string.Join(", ", s.CurveY.Select(c => $"{c.Value}@{c.Travel}")));
}

static int RunOutputSmokeTest()
{
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    Console.WriteLine("PadForge — output smoke test (virtual Xbox 360 pad)");
    Console.WriteLine("-----------------------------------------------------");

    IVirtualPad pad;
    try
    {
        pad = new Xbox360Pad();
    }
    catch (Exception ex)
    {
        Console.WriteLine("Could not open the virtual pad. Is the ViGEmBus driver installed?");
        Console.WriteLine("  " + ex.GetType().Name + ": " + ex.Message);
        return 1;
    }

    using (pad)
    {
        pad.Connect();
        Console.WriteLine("Connected. Open 'joy.cpl' (Win+R) to watch it move.");
        Console.WriteLine("Animating for ~12 seconds...");

        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < 12.0)
        {
            double t = clock.Elapsed.TotalSeconds;
            pad.SetAxis(PadAxis.LeftStickX, (short)(Math.Sin(t * 2.0) * 30000));
            pad.SetAxis(PadAxis.RightStickY, (short)(Math.Cos(t * 2.0) * 30000));
            pad.SetAxis(PadAxis.LeftTrigger, (short)((Math.Sin(t) + 1.0) / 2.0 * 255));
            pad.SetAxis(PadAxis.RightTrigger, (short)((Math.Cos(t) + 1.0) / 2.0 * 255));
            pad.SetButton(PadButton.A, (t % 1.0) < 0.4);
            pad.Update();
            Thread.Sleep(8);
        }

        pad.SetButton(PadButton.A, false);
        pad.SetAxis(PadAxis.LeftStickX, 0);
        pad.SetAxis(PadAxis.RightStickY, 0);
        pad.SetAxis(PadAxis.LeftTrigger, 0);
        pad.SetAxis(PadAxis.RightTrigger, 0);
        pad.Update();
        Console.WriteLine("Disconnecting.");
    }

    Console.WriteLine("Done.");
    return 0;
}
