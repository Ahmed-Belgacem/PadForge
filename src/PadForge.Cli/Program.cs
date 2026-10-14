using PadForge.Core.Engine;
using PadForge.Core.Input;
using PadForge.Core.Output;
using PadForge.Core.Rewasd;

// PadForge CLI.
//   (no args)                run the output smoke test (virtual pad)
//   import <file.rewasd>     parse and summarise a reWASD config
//   devices                  list the keyboards/mice the Interception driver exposes
//   capture [sec] [--hide]   print raw input for a few seconds (--hide swallows it)
//   run <file.rewasd>        RUN a profile: driver input in, virtual pad out

if (args.Length > 0 && (args[0] == "import" || args[0] == "inspect"))
    return RunImport(args);

if (args.Length > 0 && args[0] == "audit")
    return RunAudit(args);

if (args.Length > 0 && args[0] == "devices")
    return RunDevices();

if (args.Length > 0 && args[0] == "capture")
    return RunCapture(args);

if (args.Length > 0 && (args[0] == "run" || args[0] == "apply"))
    return RunProfile(args);

if (args.Length > 0 && args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine("PadForge CLI");
    Console.WriteLine("  (no args)             run the virtual-pad output smoke test");
    Console.WriteLine("  import <file.rewasd>  parse and summarise a reWASD profile");
    Console.WriteLine("  audit <file.rewasd>   show what the config asks for and what PadForge honours");
    Console.WriteLine("  devices               list keyboards/mice seen by the Interception driver");
    Console.WriteLine("  capture [sec] [--hide]  print raw input for N seconds; --hide swallows it");
        Console.WriteLine("  run <file.rewasd> [sec] [--no-hide-mouse] [--dry-run] [--trace <file>]");
    Console.WriteLine("                        run the profile: driver input -> virtual pad");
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
        Console.WriteLine($"  #{s.Id}  {s.Description}  ({s.Type})" +
                          (s.UnheritableMasks.Count > 0
                              ? $"   inherits base except masks: {string.Join(",", s.UnheritableMasks)}"
                              : ""));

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

// Reports, mapping by mapping, whether PadForge honours what the config asks for.
// "Import a config" should mean "behaves like reWASD", so anything skipped has to
// show up here with a reason rather than quietly doing nothing.
static int RunAudit(string[] args)
{
    if (args.Length < 2)
    {
        Console.WriteLine("usage: audit <file.rewasd>");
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

    var runtime = ProfileRuntime.Build(p, path);

    Console.WriteLine("=== PadForge audit ===");
    Console.WriteLine("what the config asks for, and what PadForge honours");
    Console.WriteLine();
    Console.WriteLine($"file         : {path}");
    Console.WriteLine($"config       : {p.AppName}   by {p.Author ?? "(no author)"}");
    Console.WriteLine($"written by   : reWASD {p.AppVersion}   (schema {p.SchemaVersion})");

    // ---- layers ----
    Console.WriteLine();
    Console.WriteLine($"layers ({runtime.Layers.Count}):");
    foreach (var layer in runtime.Layers.Values.OrderBy(l => l.Id))
    {
        string label = layer.Id == ProfileRuntime.BaseLayer
            ? "base"
            : runtime.ShiftDescription(layer.Id);
        Console.WriteLine($"  layer {layer.Id}  {label,-7} " +
                          (layer.IsPassthrough
                              ? "passes everything through"
                              : "remaps to the pad"));

        var shift = p.Shifts.FirstOrDefault(s => s.Id == layer.Id);
        if (shift is not null && layer.Id != ProfileRuntime.BaseLayer)
        {
            Console.WriteLine(shift.UnheritableMasks.Count == 0
                ? "      takes every base-layer mapping it does not override"
                : "      inherits the base layer except masks " + string.Join(",", shift.UnheritableMasks));
        }

        if (layer.Stick is not null)
        {
            var s = layer.Stick;
            Console.WriteLine($"      mouse to right stick: scaleX={s.ScaleFactorX} scaleY={s.ScaleFactorY} " +
                              $"smoothing={s.Smoothing} noiseFilter={s.NoiseFilter}");
            if (s.InheritedFields.Count > 0)
                Console.WriteLine("      fields the config leaves unset, taken from the base layer: " +
                                  string.Join(", ", s.InheritedFields));
        }

        Console.WriteLine($"      watching {Plural(layer.Keys.Count, "key")} and {Plural(layer.MouseButtons.Count, "mouse button")}");
    }

    // ---- every mapping: honoured or explained ----
    int honoured = 0;
    int unmapRules = 0;
    var skipped = new List<(string Reason, string Input, string Target, int Layer)>();
    var additive = new List<string>();
    var activators = new SortedDictionary<string, int>();

    foreach (var m in p.Mappings)
    {
        if (m.Activator is { } act)
        {
            string key = act.Type + "/" + (act.Mode ?? "-");
            activators.TryGetValue(key, out int n);
            activators[key] = n + 1;
        }

        if (m.MaskId is null)
        {
            unmapRules++;   // "hide this physical input" record
            continue;
        }

        var mask = p.MaskById(m.MaskId.Value);
        bool fromMouseStick = mask is not null && ProfileRuntime.IsMouseStickDirection(mask);

        foreach (var a in m.Gamepad)
        {
            string? reason = TargetGap(a, fromMouseStick);
            if (reason is not null)
                skipped.Add((reason, InputName(mask), a.ToString() ?? "-", m.ShiftId ?? 0));
            else
                honoured++;

            if (reason is null && a.ButtonId is >= 47 and <= 50 && !a.Absolute)
            {
                additive.Add($"layer {m.ShiftId ?? 0}  {InputName(mask)}  ->  {a} " +
                             $"({a.Value} of {32767}, {a.Value * 100.0 / 32767:0.0}% of full travel)");
            }
        }

        if (m.Gamepad.Count == 0 && m.JumpToLayer is null)
            skipped.Add(("the config gives this input no target at all", InputName(mask), "(nothing)", m.ShiftId ?? 0));
    }

    Console.WriteLine();
    Console.WriteLine("mappings:");
    Console.WriteLine($"  honoured             : {honoured} pad targets");
    Console.WriteLine($"  hidden inputs        : {unmapRules} records reWASD stores to keep a remapped key/mouse");
    Console.WriteLine("                         input away from the game; PadForge hides it per layer by itself");
    if (skipped.Count == 0)
    {
        Console.WriteLine("  not honoured         : none");
    }
    else
    {
        Console.WriteLine($"  not honoured         : {skipped.Count}");
        foreach (var group in skipped.GroupBy(s => s.Reason))
        {
            Console.WriteLine("      " + group.Key);
            foreach (var pair in group.GroupBy(s => s.Input + "  ->  " + s.Target))
            {
                var layers = string.Join(",", group
                    .Where(x => x.Input + "  ->  " + x.Target == pair.Key)
                    .Select(x => x.Layer)
                    .Distinct()
                    .OrderBy(x => x));
                Console.WriteLine($"        {pair.Count(),2} x  {pair.Key}   (layer {layers})");
            }
        }
    }

    if (additive.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine("added on top of the mouse (recoil-style stick bias):");
        foreach (var line in additive)
            Console.WriteLine("  " + line);
    }

    if (activators.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine("activators:");
        foreach (var kv in activators)
            Console.WriteLine($"  {kv.Value,3} x {kv.Key}");
        Console.WriteLine("      single/hold_until_release = active while the input is down");
        Console.WriteLine("      release/onetime           = the layer exits when the input comes up");
        Console.WriteLine("      params.macro              = one input driving several pad targets");
    }

    Console.WriteLine();
    Console.WriteLine("mouse to right stick:");
    Console.WriteLine("  the config's own numbers drive it: scale factors, smoothing, noise filter and");
    Console.WriteLine("  the response curve. reWASD does not publish its transfer function, so the exact");
    Console.WriteLine("  mouse-count to deflection step is PadForge's model of it — that is the one part");
    Console.WriteLine("  of the feel that may need calibrating against reWASD.");

    Console.WriteLine();
    Console.WriteLine("done.");

    return 0;
}

/// <summary>Why a pad target cannot be honoured, or null when it can.</summary>
static string? TargetGap(RewasdGamepadAction a, bool fromMouseStick) => a.ButtonId switch
{
    1 or 2 or 3 or 4 or 5 or 6 or 9 or 10 => null,          // face/shoulder/stick buttons
    33 or 34 or 35 or 36 => null,                            // d-pad
    40 or 41 or 42 or 43 => null,                            // left stick directions
    51 or 55 => null,                                        // triggers
    47 or 48 or 49 or 50 when fromMouseStick =>
        "reWASD's own mouse-movement wiring; PadForge's mouse-to-stick converter drives this axis",
    47 or 48 or 49 or 50 => null,                            // right stick from a real input
    _ => "no PadForge binding for gamepad target id " + a.ButtonId,
};

static string InputName(RewasdMask? mask)
{
    if (mask is null)
        return "(unknown mask)";
    string text = string.Join("+", mask.Set);
    return mask.Set.Count > 1 ? text + " (composite)" : text;
}

static string Plural(int n, string word) => n + " " + word + (n == 1 ? "" : "s");

// Lists the devices Interception can see. This never sets a filter, so nothing is
// intercepted and no input is swallowed — safe to run at any time.
static int RunDevices()
{
    InterceptionInput input;
    try
    {
        input = InterceptionInput.Open();
    }
    catch (Exception ex)
    {
        Console.WriteLine("Could not open the Interception driver.");
        Console.WriteLine("  " + ex.GetType().Name + ": " + ex.Message);
        return 1;
    }

    using (input)
    {
        Console.WriteLine("interception.dll : " + InterceptionApi.LoadedPath);
        Console.WriteLine();

        Console.WriteLine($"keyboards ({input.Keyboards.Count}):");
        foreach (var device in input.Keyboards)
            Console.WriteLine($"  #{device,-2} {Shorten(input.HardwareId(device))}");

        Console.WriteLine($"mice ({input.Mice.Count}):");
        foreach (var device in input.Mice)
            Console.WriteLine($"  #{device,-2} {Shorten(input.HardwareId(device))}");

        Console.WriteLine();
        Console.WriteLine("Ids run 1-10 for keyboards and 11-20 for mice. A physical keyboard and");
        Console.WriteLine("mouse normally show up as #1 and #11 — anything else is a virtual device");
        Console.WriteLine("from Logitech G HUB, reWASD, or similar, and the game can still see it.");
    }
    return 0;

    static string Shorten(string id)
    {
        if (string.IsNullOrEmpty(id))
            return "(no hardware id)";
        // The tail carries the VID/PID; the full \\?\HID#...\ path is long and noisy.
        int cut = id.LastIndexOf('#');
        return cut >= 0 && cut + 1 < id.Length ? id[(cut + 1)..] : id;
    }
}

// Prints raw input for a few seconds. With --hide it swallows everything, which is
// the experiment that tells us whether the game watched the real keyboard/mouse.
static int RunCapture(string[] args)
{
    double seconds = 10.0;
    bool hide = false;

    for (int i = 1; i < args.Length; i++)
    {
        if (args[i] == "--hide")
            hide = true;
        else if (double.TryParse(args[i], out var parsed))
            seconds = parsed;
    }

    InterceptionInput input;
    try
    {
        input = InterceptionInput.Open();
    }
    catch (Exception ex)
    {
        Console.WriteLine("Could not open the Interception driver.");
        Console.WriteLine("  " + ex.GetType().Name + ": " + ex.Message);
        return 1;
    }

    using (input)
    {
        input.HideMouse = hide;
        input.HideKeyboard = hide;
        input.StartCapturing();

        Console.WriteLine($"Capturing for {seconds:0.#}s  (hide={hide}).");
        if (hide)
            Console.WriteLine("Input is being swallowed: the desktop mouse/keyboard will not respond.");
        Console.WriteLine("Press keys / move the mouse to see events. Ctrl+C stops early.");
        Console.WriteLine();

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var batch = new List<InputEvent>();
        long total = 0, moves = 0;
        long sumX = 0, sumY = 0;
        double nextSummary = 1.0;

        while (clock.Elapsed.TotalSeconds < seconds)
        {
            batch.Clear();
            int count = input.Poll(batch);
            total += count;

            foreach (var ev in batch)
            {
                if (ev.Kind == InputKind.MouseMove)
                {
                    moves++;
                    sumX += ev.X;
                    sumY += ev.Y;
                    continue; // mouse motion is far too frequent to print line by line
                }
                Console.WriteLine(ev);
            }

            double now = clock.Elapsed.TotalSeconds;
            if (now >= nextSummary)
            {
                Console.WriteLine($"[{now,5:0.0}s] moves={moves,6}  net dx={sumX,7} dy={sumY,7}");
                moves = 0;
                sumX = 0;
                sumY = 0;
                nextSummary += 1.0;
            }

            if (count == 0)
                Thread.Sleep(1);
        }

        Console.WriteLine();
        Console.WriteLine($"Done — {total} raw events in {seconds:0.#}s.");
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
    Console.WriteLine($"  {label}: smoothing={s.Smoothing} noiseFilter={s.NoiseFilter} scaleX={s.ScaleFactorX} scaleY={s.ScaleFactorY}" +
                      (s.InheritedFields.Count > 0 ? "   [inherited: " + string.Join(",", s.InheritedFields) + "]" : ""));
    if (s.CurveX.Count > 0)
        Console.WriteLine("      curve X: " + string.Join(", ", s.CurveX.Select(c => $"{c.Value}@{c.Travel}")));
    if (s.CurveY.Count > 0)
        Console.WriteLine("      curve Y: " + string.Join(", ", s.CurveY.Select(c => $"{c.Value}@{c.Travel}")));
}

static int RunProfile(string[] args)
{
    if (args.Length < 2)
    {
        Console.WriteLine("usage: run <file.rewasd> [seconds] [--no-hide-mouse] [--dry-run] [--trace <file>]");
        return 2;
    }

    string path = args[1];
    double seconds = 0;          // 0 = run until Ctrl+C
    bool hideMouse = true;
    bool dryRun = false;
    string? tracePath = null;

    for (int i = 2; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--no-hide-mouse":
                hideMouse = false;
                break;
            case "--dry-run":
                dryRun = true;
                break;
            case "--trace":
                if (i + 1 < args.Length)
                    tracePath = args[++i];
                break;
            default:
                if (double.TryParse(args[i], out var parsed))
                    seconds = parsed;
                else
                    Console.WriteLine("(ignoring unknown argument '" + args[i] + "')");
                break;
        }
    }

    if (!File.Exists(path))
    {
        Console.WriteLine("file not found: " + path);
        return 2;
    }

    RewasdProfile profile;
    try
    {
        profile = RewasdProfileLoader.Load(path);
    }
    catch (Exception ex)
    {
        Console.WriteLine("could not parse: " + ex.GetType().Name + ": " + ex.Message);
        return 1;
    }

    var runtime = ProfileRuntime.Build(profile, path);
    PrintRuntime(runtime);

    if (dryRun)
    {
        Console.WriteLine();
        Console.WriteLine("(--dry-run: nothing was opened, nothing was captured.)");
        return 0;
    }

    InterceptionInput input;
    try
    {
        input = InterceptionInput.Open();
    }
    catch (Exception ex)
    {
        Console.WriteLine("Could not open the Interception driver.");
        Console.WriteLine("  " + ex.GetType().Name + ": " + ex.Message);
        return 1;
    }

    using (input)
    {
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
            using var engine = new RemapEngine(runtime, pad, input) { HideMouse = hideMouse };
            using var cts = new CancellationTokenSource();

            StreamWriter? trace = null;
            if (tracePath is not null)
            {
                try
                {
                    trace = new StreamWriter(tracePath, append: false) { AutoFlush = true };
                    engine.Trace = trace;
                    Console.WriteLine("tracing to " + Path.GetFullPath(tracePath));
                }
                catch (Exception ex)
                {
                    Console.WriteLine("could not open the trace file: " + ex.Message);
                }
            }

            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;   // stop the loop ourselves, don't kill the process
                cts.Cancel();
            };

            if (seconds > 0)
                cts.CancelAfter(TimeSpan.FromSeconds(seconds));

            engine.LayerChanged += (id, layer) =>
                Console.WriteLine($"  [layer] -> {id} ({runtime.ShiftDescription(id)})" +
                                  (layer.IsPassthrough ? "   [off: real mouse + keyboard]" : ""));

            engine.Status += line => Console.WriteLine($"  [status] {line}");

            Console.WriteLine();
            Console.WriteLine("Running. Mapped keys — and the mouse — are hidden from Windows and the game");
            Console.WriteLine("while a remapping layer is active, and handed straight back in the off layer.");
            Console.WriteLine(hideMouse
                ? "To get your cursor back: press the config's off key (0 / Home) to toggle remapping off, or Ctrl+C here."
                : "(--no-hide-mouse: the real mouse is left alone and does not feed the stick.)");
            if (seconds > 0)
                Console.WriteLine($"Will stop after {seconds:0.#}s.");
            Console.WriteLine();

            engine.Run(cts.Token);

            trace?.Dispose();

            Console.WriteLine();
            Console.WriteLine("Stopped. Input handed back to Windows.");
        }
    }

    return 0;
}

static void PrintRuntime(ProfileRuntime runtime)
{
    Console.WriteLine($"=== profile: {runtime.Name} ===");
    if (!string.IsNullOrEmpty(runtime.SourcePath))
        Console.WriteLine("file    : " + runtime.SourcePath);
    if (runtime.ProcessNames.Count > 0)
        Console.WriteLine("targets : " + string.Join(", ", runtime.ProcessNames));

    foreach (var layer in runtime.Layers.Values.OrderBy(l => l.Id))
    {
        Console.WriteLine();
        Console.WriteLine($"layer {layer.Id} — {runtime.ShiftDescription(layer.Id)}" +
                          (layer.IsPassthrough ? "   [passthrough: nothing is remapped, everything is handed back]" : ""));

        if (layer.Stick is not null)
            Console.WriteLine($"  mouse -> right stick: smoothing={layer.Stick.Smoothing} noise={layer.Stick.NoiseFilter} " +
                              $"scaleX={layer.Stick.ScaleFactorX} scaleY={layer.Stick.ScaleFactorY}");

        foreach (var (key, bindings) in layer.Keys.OrderBy(k => k.Key))
            Console.WriteLine($"  kb  {ProfileRuntime.KeyName(key),-10} -> {Join(bindings)}");

        foreach (var (key, bindings) in layer.MouseButtons.OrderBy(k => k.Key))
            Console.WriteLine($"  ms  {MouseName(key),-10} -> {Join(bindings)}");
    }

    static string Join(List<PadBinding> bindings) => string.Join(" + ", bindings);

    static string MouseName(int id) => id switch
    {
        1 => "LMB", 2 => "RMB", 3 => "MMB", 4 => "X1", 5 => "X2",
        _ => "btn" + id,
    };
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
