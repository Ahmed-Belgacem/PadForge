using PadForge.Core.Engine;
using PadForge.Core.Identify;
using PadForge.Core.Input;
using PadForge.Core.Output;
using PadForge.Core.Rewasd;
using System.Text.Json;

// PadForge CLI.
//   (no args)                run the output smoke test (virtual pad)
//   import <file.rewasd>     parse and summarise a reWASD config
//   audit <file.rewasd>      what the config asks for vs what PadForge honours
//   sim <file.rewasd>         feed a fixed mouse velocity through the stick model
//   devices                  list the keyboards/mice the Interception driver exposes
//   capture [sec] [--hide]   print raw input for a few seconds (--hide swallows it)
//   run <file.rewasd>        RUN a profile: driver input in, virtual pad out

if (args.Length > 0 && (args[0] == "import" || args[0] == "inspect"))
    return RunImport(args);

if (args.Length > 0 && args[0] == "audit")
    return RunAudit(args);

if (args.Length > 0 && args[0] == "sim")
    return RunSim(args);

if (args.Length > 0 && args[0] == "devices")
    return RunDevices();

if (args.Length > 0 && args[0] == "capture")
    return RunCapture(args);

if (args.Length > 0 && (args[0] == "run" || args[0] == "apply"))
    return RunProfile(args);

if (args.Length > 0 && (args[0] == "measure" || args[0] == "identify"))
    return RunMeasure(args);

if (args.Length > 0 && args[0] == "hidscan")
{
    foreach (var line in HidMouse.Diagnose())
        Console.WriteLine(line);
    return 0;
}

if (args.Length > 0 && args[0] == "grab")
    return RunGrab(args);

if (args.Length > 0 && args[0] == "raw")
    return RunRaw(args);

if (args.Length > 0 && args[0] == "wiggle")
    return RunWiggle(args);

if (args.Length > 0 && args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine("PadForge CLI");
    Console.WriteLine("  (no args)             run the virtual-pad output smoke test");
    Console.WriteLine("  import <file.rewasd>  parse and summarise a reWASD profile");
    Console.WriteLine("  audit <file.rewasd>   show what the config asks for and what PadForge honours");
    Console.WriteLine("  sim <file.rewasd> [--trim X] [--step counts] [--hz ms]");
    Console.WriteLine("                        feed a fixed mouse velocity through each layer's");
    Console.WriteLine("                        mouse-to-stick model and print where it settles");
    Console.WriteLine("  devices               list keyboards/mice seen by the Interception driver");
    Console.WriteLine("  capture [sec] [--hide]  print raw input for N seconds; --hide swallows it");
        Console.WriteLine("  run <file.rewasd> [sec] [--no-hide-mouse] [--dry-run] [--trace <file>]");
    Console.WriteLine("                        run the profile: driver input -> virtual pad");
    Console.WriteLine("  measure [--out <csv>] [--slot N] [--watch [sec]] [--x-only]");
    Console.WriteLine("                        measure a running remapper's mouse->stick output");
    Console.WriteLine("                        (start reWASD on the profile first; PadForge off)");
    Console.WriteLine("  measure --passive [--hid] [--seconds N] [--out <csv>] [--slot N]");
    Console.WriteLine("                        same, but reads the physical mouse instead of");
    Console.WriteLine("                        injecting — no driver, no admin needed. Add --hid");
    Console.WriteLine("                        when the remapper hides the pointer (grabs it)");
    Console.WriteLine("  hidscan               list the HID collections the mouse/keyboard use");
    Console.WriteLine("  grab [sec]            take the mouse's HID collection exclusively (the");
    Console.WriteLine("                        reWASD trick that re-arms aim assist) and report what");
    Console.WriteLine("                        arrives; close reWASD first or the take fails err=5");
    Console.WriteLine("  raw [sec]             read the mouse via Raw Input - exactly what a game");
    Console.WriteLine("                        reads - and say whether it is live or dark");
    Console.WriteLine("  wiggle [sec] [--amplitude N] [--hz N]");
    Console.WriteLine("                        inject synthetic mouse motion at the driver level,");
    Console.WriteLine("                        so a hide test needs nobody at the mouse");
    return 0;
}

return RunOutputSmokeTest();

static int RunGrab(string[] args)
{
    double seconds = 10;
    if (args.Length > 1 && double.TryParse(args[1], out double s) && s > 0)
        seconds = s;

    Console.WriteLine("Taking the physical mouse's HID collection exclusively...");
    using var grab = HidMouseGrab.Start();

    if (!grab.Started)
    {
        Console.WriteLine("FAILED: " + grab.Error);
        Console.WriteLine();
        Console.WriteLine("err=5 means something else already owns the mouse - almost always");
        Console.WriteLine("reWASD. Close reWASD (its tray icon -> Exit) and run this again.");
        return 1;
    }

    Console.WriteLine($"TAKEN: {grab.Collections} collection(s) - Windows no longer sees the mouse.");
    Console.WriteLine($"Move the mouse for {seconds:0} seconds; the deltas below come straight");
    Console.WriteLine("from the HID reports, and no other program should see any movement.");
    Console.WriteLine();

    var events = new List<InputEvent>();
    long dx = 0, dy = 0, moves = 0, buttons = 0;
    double end = Environment.TickCount64 + seconds * 1000;

    while (Environment.TickCount64 < end)
    {
        events.Clear();
        int n = grab.Drain(events);
        foreach (var ev in events)
        {
            switch (ev.Kind)
            {
                case InputKind.MouseMove: moves++; dx += ev.X; dy += ev.Y; break;
                case InputKind.MouseButtonDown:
                case InputKind.MouseButtonUp: buttons++; break;
            }
        }

        if (n == 0)
            Thread.Sleep(2);
    }

    Console.WriteLine($"movement events : {moves}");
    Console.WriteLine($"total X/Y       : {dx} / {dy}");
    Console.WriteLine($"button events   : {buttons}");
    Console.WriteLine();
    Console.WriteLine(moves > 0
        ? "OK - the grab reads the mouse itself. This is the reWASD behaviour."
        : "No movement arrived - did the mouse move? (works only while this runs)");

    return moves > 0 ? 0 : 1;
}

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

// sim <file.rewasd> [--trim X] [--step counts] [--hz ms]
// Feeds a fixed mouse velocity through every layer's mouse-to-stick model and prints
// where it settles. The quickest way to see the config's numbers, the per-layer
// sensitivity trim, and the response shape actually at work.
static int RunSim(string[] args)
{
    if (args.Length < 2 || args[1].StartsWith("--"))
    {
        Console.WriteLine("usage: sim <file.rewasd> [--trim X] [--step counts] [--hz ms]");
        return 2;
    }

    string path = args[1];
    double? trimOverride = null;
    int step = 40;
    double hz = 1.0;

    for (int i = 2; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--trim" when i + 1 < args.Length: trimOverride = double.Parse(args[++i]); break;
            case "--step" when i + 1 < args.Length: step = int.Parse(args[++i]); break;
            case "--hz" when i + 1 < args.Length: hz = Math.Max(0.1, double.Parse(args[++i])); break;
        }
    }

    var profile = RewasdProfileLoader.Load(path);
    var runtime = ProfileRuntime.Build(profile, path);
    var overrides = LoadOverrides(path);

    Console.WriteLine($"{step} counts every {hz:0.#} ms  ({step / hz:0.#} counts/ms)  ->  right stick");
    Console.WriteLine();

    foreach (var layer in runtime.Layers.Values.OrderBy(l => l.Id))
    {
        if (layer.Stick is not { } settings)
            continue;

        double trim = 1.0;
        if (overrides is not null)
        {
            if (overrides.TryGetValue(layer.Id, out var saved)) trim = saved;
            else if (overrides.TryGetValue(-1, out var all)) trim = all;
        }
        if (trimOverride is { } wanted) trim = wanted;

        var model = MouseStickModels.Create(settings);
        model.Trim = trim;

        short rx = 0, ry = 0;
        for (int tick = 0; tick < 80; tick++)
        {
            model.Add(step, 0);
            (rx, ry) = model.Step(hz);
        }

        string label = layer.Id == ProfileRuntime.BaseLayer ? "base" : runtime.ShiftDescription(layer.Id);
        Console.WriteLine(
            $"  layer {layer.Id} {label,-5}  scaleX={settings.ScaleFactorX,5} scaleY={settings.ScaleFactorY,5} " +
            $"smoothing={settings.Smoothing} noise={settings.NoiseFilter}  trim={trim,6:0.00}x  ->  " +
            $"R.x={rx,6}" + (layer.IsPassthrough ? "   (passes through)" : ""));
    }

    Console.WriteLine();
    Console.WriteLine("R.x is the settled right-stick-X for that velocity, through the config's response curve.");
    return 0;
}

// The per-profile, per-layer trims the GUI saved (%LOCALAPPDATA%\PadForge\overrides.json),
// so `sim` reports exactly what the running engine would use.
static Dictionary<int, double>? LoadOverrides(string profilePath)
{
    try
    {
        string file = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PadForge", "overrides.json");
        if (!File.Exists(file))
            return null;

        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        foreach (var profile in doc.RootElement.EnumerateObject())
        {
            if (!string.Equals(profile.Name, profilePath, StringComparison.OrdinalIgnoreCase))
                continue;

            var map = new Dictionary<int, double>();
            foreach (var entry in profile.Value.EnumerateObject())
                if (int.TryParse(entry.Name, out int id))
                    map[id] = entry.Value.GetDouble();
            return map;
        }
    }
    catch
    {
        // A missing or unreadable override file just means "no trim".
    }
    return null;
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

    // Optional extras, exactly as the app applies them: "R=X" etc.
    int extraIndex = Array.IndexOf(args, "--extra");
    if (extraIndex >= 0 && extraIndex + 1 < args.Length)
    {
        var result = ExtraBindings.Apply(runtime, args[extraIndex + 1]);
        Console.WriteLine($"extra keys   : {result.Applied} applied" +
                          (result.Errors.Count > 0 ? "  (" + string.Join("; ", result.Errors) + ")" : ""));
    }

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
static int RunRaw(string[] args)
{
    double seconds = 6.0;
    if (args.Length > 1 && double.TryParse(args[1], out double s) && s > 0)
        seconds = s;

    using var raw = RawMouse.Start();
    if (!raw.Started)
    {
        Console.WriteLine("Raw Input reader failed: " + raw.Error);
        return 1;
    }

    Console.WriteLine($"Reading Raw Input (what a game sees) for {seconds:0} s.");
    Console.WriteLine("Move the mouse continuously until it finishes.");
    Console.WriteLine();

    var clock = System.Diagnostics.Stopwatch.StartNew();
    long dx = 0, dy = 0, updates = 0;
    double nextTick = 1.0;
    while (clock.Elapsed.TotalSeconds < seconds)
    {
        var (mx, my) = raw.TakeDeltas();
        if (mx != 0 || my != 0)
        {
            updates++;
            // dx/dy are long; widen before Math.Abs so a raw value of int.MinValue
            // (which cannot be negated) cannot throw.
            dx += Math.Abs((long)mx);
            dy += Math.Abs((long)my);
        }

        if (clock.Elapsed.TotalSeconds >= nextTick)
        {
            Console.WriteLine($"  t={Math.Floor(nextTick),3:0}s   |dx|={dx,7}  |dy|={dy,7}  updates={updates}");
            nextTick += 1.0;
        }

        Thread.Sleep(1);
    }

    Console.WriteLine();
    Console.WriteLine($"RAW INPUT RESULT:  motion updates={updates}   |dx|={dx}   |dy|={dy}");
    Console.WriteLine(updates == 0
        ? "=> DARK: the Raw Input feed saw nothing - a game would not see the mouse."
        : "=> LIVE: the Raw Input feed saw the mouse - a game WILL see it.");
    return 0;
}

// Injects synthetic mouse motion at the driver level, so a hide experiment can be
// driven automatically instead of needing a hand on the mouse.
//
// Two things make this a fair substitute for a real mouse:
//   * Raw Input does not care where the counts came from, so whatever `raw` reports
//     is the same feed a game would get; and
//   * the stroke goes into the device stack through the Interception driver, i.e.
//     at the same altitude as the hardware, so anything that hides the physical
//     mouse hides this too - which is the property actually under test.
//
// The motion is a small oscillation, so the pointer stays put rather than racing
// off to a screen corner.
static int RunWiggle(string[] args)
{
    double seconds = 6.0;
    int amplitude = 8;
    int hz = 500;

    for (int i = 1; i < args.Length; i++)
    {
        if (args[i] == "--amplitude" && i + 1 < args.Length && int.TryParse(args[++i], out var a) && a > 0)
            amplitude = a;
        else if (args[i] == "--hz" && i + 1 < args.Length && int.TryParse(args[++i], out var h) && h > 0)
            hz = h;
        else if (double.TryParse(args[i], out var s) && s > 0)
            seconds = s;
    }

    InterceptionInjector injector;
    try
    {
        injector = InterceptionInjector.Open();
    }
    catch (Exception ex)
    {
        Console.WriteLine("Could not open the Interception driver.");
        Console.WriteLine("  " + ex.GetType().Name + ": " + ex.Message);
        return 1;
    }

    using (injector)
    {
        Console.WriteLine($"Injecting mouse motion for {seconds:0.#}s at ~{hz} Hz, amplitude {amplitude} counts.");
        Console.WriteLine("(nothing is swallowed unless something else is hiding the mouse)");
        Console.WriteLine();

        var clock = System.Diagnostics.Stopwatch.StartNew();
        long strokes = 0;
        int sign = 1;
        double next = 0;

        while (clock.Elapsed.TotalSeconds < seconds)
        {
            injector.MoveRelative(sign * amplitude, 0);
            strokes++;
            sign = -sign;      // +dx, -dx, +dx ... so the pointer oscillates in place

            next += 1000.0 / hz;
            double wait = next - clock.Elapsed.TotalMilliseconds;
            if (wait > 0)
                Thread.Sleep((int)Math.Min(wait, 50));
        }

        Console.WriteLine($"Sent {strokes} injected motion strokes ({strokes / Math.Max(seconds, 0.001):0} /s).");
    }
    return 0;
}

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

// Black-box identification of a *running* remapper's mouse -> stick behaviour.
//
// PadForge's own mouse-to-stick step is a model of reWASD's, because reWASD does
// not publish its transfer function. This command measures the real thing: it
// injects known mouse motion at the driver level (so the target remapper sees it
// as real hardware) and reads back what that remapper sends to its virtual pad.
//
// It never reads or modifies the other program's files — it only watches its input
// and output. That is ordinary system identification, not reverse engineering.
static int RunMeasure(string[] args)
{
    string? outPath = null;
    string? profilePath = null;
    int slot = -1;
    int holdMs = 600;
    int[]? speedList = null;
    bool watch = false;
    bool xOnly = false;
    bool passive = false;
    bool hid = false;
    double seconds = 20;

    for (int i = 1; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--passive":
                passive = true;
                break;
            case "--hid":
                hid = true;
                break;
            case "--seconds":
                if (i + 1 < args.Length && double.TryParse(args[++i], out var sec)) seconds = sec;
                break;
            case "--out":
                if (i + 1 < args.Length) outPath = args[++i];
                break;
            case "--profile":
                if (i + 1 < args.Length) profilePath = args[++i];
                break;
            case "--slot":
                if (i + 1 < args.Length && int.TryParse(args[++i], out var sl)) slot = sl;
                break;
            case "--hold":
                if (i + 1 < args.Length && int.TryParse(args[++i], out var h)) holdMs = h;
                break;
            case "--speed":
                if (i + 1 < args.Length)
                    speedList = args[++i]
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(s => int.TryParse(s, out var v) ? v : -1)
                        .Where(v => v > 0)
                        .ToArray();
                break;
            case "--watch":
                watch = true;
                break;
            case "--x-only":
                xOnly = true;
                break;
            default:
                // "measure --watch 25" — a bare number after --watch is the watch
                // duration. The main loop used to call it an unknown argument and
                // print noise, even though RunMeasureWatch read it fine.
                if (watch && double.TryParse(args[i], out var watchSec) && watchSec > 0)
                    seconds = watchSec;
                else
                    Console.WriteLine("(ignoring unknown argument '" + args[i] + "')");
                break;
        }
    }

    if (!XInputReader.Available)
    {
        Console.WriteLine("XInput is not available, so the virtual pad cannot be read.");
        return 1;
    }

    // Passive mode needs no driver: it reads the physical mouse with Raw Input and
    // the remapper's pad with XInput, and injects nothing.
    if (passive)
        return RunPassiveMeasure(outPath, slot, seconds, hid);

    // Watch mode only reads XInput back; it injects nothing. So it must not open the
    // Interception driver: while a remapper is running, that driver is the very thing
    // hiding the mouse, and adding a second context to it is at best noise and at
    // worst another filter in the chain. --watch therefore needs no driver and no admin.
    if (watch)
        return RunMeasureWatch(args);

    InterceptionInjector injector;
    try
    {
        injector = InterceptionInjector.Open();
    }
    catch (Exception ex)
    {
        Console.WriteLine("Could not open the Interception driver.");
        Console.WriteLine("  " + ex.GetType().Name + ": " + ex.Message);
        return 1;
    }

    using var probe = new MouseStickProbe(injector);

    var options = new ProbeOptions
    {
        HoldMs = holdMs,
        TestY = !xOnly,
        Slot = slot,
        Speeds = speedList is { Length: > 0 } ? speedList : new ProbeOptions().Speeds,
    };

    Console.WriteLine("PadForge - measure a running remapper's mouse -> right stick");
    Console.WriteLine("------------------------------------------------------------");
    Console.WriteLine("Injects real mouse motion at the driver level and reads the virtual pad");
    Console.WriteLine("back. It does not read or touch reWASD's files.");
    Console.WriteLine();

    if (profilePath is not null)
    {
        if (!File.Exists(profilePath))
        {
            Console.WriteLine("reference config not found: " + profilePath);
        }
        else
        {
            try
            {
                var reference = RewasdProfileLoader.Load(profilePath).MouseStick;
                if (reference is not null)
                    Console.WriteLine($"reference config: scaleX={reference.ScaleFactorX} " +
                                      $"scaleY={reference.ScaleFactorY} smoothing={reference.Smoothing} " +
                                      $"noiseFilter={reference.NoiseFilter}");
            }
            catch (Exception ex)
            {
                Console.WriteLine("(could not read the reference config: " + ex.Message + ")");
            }
        }
    }

    Console.WriteLine();
    Console.WriteLine("Before running: reWASD is on, this profile is applied, remapping is ON,");
    Console.WriteLine("and PadForge is not running. Do not touch the mouse until it finishes.");
    Console.WriteLine();

    int slotIndex = options.Slot;
    if (slotIndex < 0)
    {
        Console.WriteLine("detecting the virtual pad...");
        slotIndex = probe.DetectSlot(Console.Out);
        if (slotIndex < 0)
        {
            Console.WriteLine();
            Console.WriteLine("No XInput controller answered to injected mouse motion.");
            Console.WriteLine("  - is remapping ON in reWASD, with the mouse-to-stick mapping active?");
            Console.WriteLine("  - is the profile's virtual pad an XInput (\"360\") device?");
            Console.WriteLine("  - try 'measure --watch' and move the mouse by hand to see what changes.");
            return 1;
        }
    }

    Console.WriteLine($"using slot {slotIndex}");
    Console.WriteLine();

    var report = probe.Run(options, slotIndex, XInputReader.Description, Console.Out);
    report.WriteSummary(Console.Out);

    outPath ??= Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PadForge",
        $"measure-{DateTime.Now:yyyyMMdd-HHmmss}.csv");

    try
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        using var writer = new StreamWriter(outPath, append: false);
        report.WriteCsv(writer);
        Console.WriteLine();
        Console.WriteLine("raw samples -> " + Path.GetFullPath(outPath));
    }
    catch (Exception ex)
    {
        Console.WriteLine("could not write the CSV: " + ex.Message);
    }

    return 0;
}

static int RunMeasureWatch(string[] args)
{
    double seconds = 0;   // 0 = until Ctrl+C
    for (int i = 1; i < args.Length; i++)
    {
        if (args[i] == "--seconds" && i + 1 < args.Length && double.TryParse(args[++i], out var s) && s > 0)
            seconds = s;
        else if (double.TryParse(args[i], out var bare) && bare > 0)
            seconds = bare;
    }

    var slots = XInputReader.ConnectedSlots();
    if (slots.Count == 0)
    {
        Console.WriteLine("No XInput controllers are connected.");
        return 1;
    }

    Console.WriteLine($"watching slots {string.Join(", ", slots)} via {XInputReader.Description}");
    Console.WriteLine(seconds > 0
        ? $"move the mouse and press buttons; stops after {seconds:0} s."
        : "move the mouse and press buttons; Ctrl+C stops.");
    Console.WriteLine();

    var clock = System.Diagnostics.Stopwatch.StartNew();
    while (seconds <= 0 || clock.Elapsed.TotalSeconds < seconds)
    {
        var line = new System.Text.StringBuilder();
        line.Append($"{clock.Elapsed.TotalSeconds,7:0.0}s ");
        foreach (var s in slots)
        {
            if (!XInputReader.TryRead(s, out var v))
                continue;
            Console.Write(line.ToString());
            Console.Write($" | slot{s} t{s}  L{v.LeftX,6},{v.LeftY,6}  R{v.RightX,6},{v.RightY,6} " +
                          $"T {v.LeftTrigger,3},{v.RightTrigger,3}  btn {v.Buttons:X4}");
        }
        Console.WriteLine();
        Thread.Sleep(60);
    }
    return 0;
}

// Passive identification: no driver, nothing injected, nothing swallowed. PadForge
// reads the physical mouse with Raw Input while reWASD drives its virtual pad; the
// two are logged side by side because both watch the same hardware. This is the
// measurement that works when the Interception driver is not installed.
static int RunPassiveMeasure(string? outPath, int slot, double seconds, bool hid)
{
    Console.WriteLine("PadForge - passive mouse -> right stick capture");
    Console.WriteLine("--------------------------------------------------");
    Console.WriteLine(hid
        ? "Reads the physical mouse straight from HID (below the pointer grab) and a"
        : "Reads the physical mouse via Raw Input and a running remapper's virtual pad");
    Console.WriteLine(hid
        ? "running remapper's virtual pad (XInput). Use --hid when the remapper hides"
        : "(XInput) at the same time. No driver is used, nothing is injected, and");
    Console.WriteLine(hid
        ? "the pointer; it still needs no driver and no admin."
        : "nothing is swallowed, so the real mouse keeps working throughout.");
    Console.WriteLine();
    Console.WriteLine("Setup: reWASD is on, this profile is applied, remapping is ON, PadForge is");
    Console.WriteLine("not running. Then move the mouse as prompted.");
    Console.WriteLine();

    if (slot < 0)
    {
        slot = PassiveMouseProbe.DetectSlot();
        if (slot < 0)
        {
            Console.WriteLine("No XInput controller is present on slots 0-3.");
            Console.WriteLine("Start reWASD with this profile applied and an XInput (\"360\") virtual pad.");
            return 1;
        }
        Console.WriteLine($"auto-detected slot {slot}");
        Console.WriteLine();
    }

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cts.Cancel();
    };

    var probe = new PassiveMouseProbe();
    var report = probe.Run(
        new PassiveOptions { Seconds = seconds, Slot = slot, UseHid = hid },
        slot, XInputReader.Description, Console.Out, cts.Token);

    report.WriteSummary(Console.Out);

    outPath ??= Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PadForge",
        $"passive-{DateTime.Now:yyyyMMdd-HHmmss}.csv");

    try
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        using var writer = new StreamWriter(outPath, append: false);
        report.WriteCsv(writer);
        Console.WriteLine();
        Console.WriteLine("raw samples -> " + Path.GetFullPath(outPath));
    }
    catch (Exception ex)
    {
        Console.WriteLine("could not write the CSV: " + ex.Message);
    }

    return 0;
}

static int RunOutputSmokeTest(){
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
