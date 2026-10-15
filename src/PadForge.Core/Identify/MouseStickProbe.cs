using System.Diagnostics;
using System.Runtime.InteropServices;
using PadForge.Core.Input;

namespace PadForge.Core.Identify;

/// <summary>One recorded moment: what we injected, and what the pad reported.</summary>
public sealed class ProbeSample
{
    public double TMs { get; set; }
    public int Dx { get; set; }
    public int Dy { get; set; }
    public short Rx { get; set; }
    public short Ry { get; set; }
    public string Phase { get; set; } = "";
    public string Axis { get; set; } = "";
    public int Speed { get; set; }
}

/// <summary>A steady-state point: an injection rate and the stick it produced.</summary>
public sealed class ProbePoint
{
    public string Axis { get; set; } = "";
    public int Speed { get; set; }
    public double CountsPerMs { get; set; }
    public double Steady { get; set; }
}

public sealed class ProbeOptions
{
    /// <summary>Injected counts per millisecond to sweep.</summary>
    public int[] Speeds { get; init; } =
        new[] { 1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64, 96, 128, 192, 256 };

    /// <summary>How long to hold each speed (the ramp up is inside this window).</summary>
    public int HoldMs { get; init; } = 600;

    /// <summary>Tail of the hold window that is averaged for the steady-state value.</summary>
    public int AverageMs { get; init; } = 200;

    /// <summary>Rest between speeds, with no injection.</summary>
    public int IdleMs { get; init; } = 300;

    /// <summary>Sweep the Y axis as well as X.</summary>
    public bool TestY { get; init; } = true;

    /// <summary>Counts in the single-tick impulse used for the decay/step response.</summary>
    public int ImpulseCounts { get; init; } = 400;

    /// <summary>How long to watch the impulse decay.</summary>
    public int StepMs { get; init; } = 600;

    /// <summary>XInput slot holding the remapper's pad; -1 auto-detects.</summary>
    public int Slot { get; init; } = -1;
}

public sealed class ProbeReport
{
    public int Slot { get; set; }
    public string PadDescription { get; set; } = "";
    public List<ProbeSample> Samples { get; } = new();
    public List<ProbePoint> Points { get; } = new();
    public List<ProbeSample> Step { get; } = new();
    public int ImpulseCounts { get; set; }
    public double PeakAfterImpulse { get; set; }

    public void WriteCsv(TextWriter w)
    {
        w.WriteLine("section,t_ms,axis,speed,dx,dy,rx,ry");
        foreach (var s in Samples)
            w.WriteLine($"sweep,{s.TMs:0.000},{s.Axis},{s.Speed},{s.Dx},{s.Dy},{s.Rx},{s.Ry}");
        foreach (var s in Step)
            w.WriteLine($"step,{s.TMs:0.000},{s.Axis},{s.Speed},{s.Dx},{s.Dy},{s.Rx},{s.Ry}");
    }

    public void WriteSummary(TextWriter w)
    {
        w.WriteLine();
        w.WriteLine($"slot {Slot}  ({PadDescription})");
        w.WriteLine();
        w.WriteLine("  axis   counts/ms   steady value   % full scale");
        foreach (var p in Points)
            w.WriteLine($"  {p.Axis,-4}  {p.CountsPerMs,9:0.00}   {p.Steady,12:0}   {100.0 * p.Steady / 32767.0,8:0.0}%");

        w.WriteLine();
        w.WriteLine($"  impulse: {ImpulseCounts} counts in one tick -> peak {PeakAfterImpulse:0} "
                    + $"({100.0 * PeakAfterImpulse / 32767.0:0.0}% of full scale)");
    }
}

/// <summary>
/// Black-box identification of a running remapper's mouse-to-stick transfer
/// function.
///
/// It injects known mouse motion at the driver level (so the target remapper sees
/// it as real hardware) and reads back what that remapper sends to its virtual
/// controller. Point reWASD at the reference profile, run this, and the resulting
/// curve is reWASD's actual behaviour — no disassembly, no guessing.
///
/// Nothing here reads or modifies reWASD's files. It only observes input and output.
/// </summary>
public sealed class MouseStickProbe : IDisposable
{
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint period);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint period);

    private readonly InterceptionInjector _inject;
    private int _slot;

    public MouseStickProbe(InterceptionInjector inject) => _inject = inject;

    /// <summary>
    /// Finds the XInput slot whose right stick answers to injected mouse motion.
    /// Returns -1 when nothing responds — the pad is not XInput-visible, or the
    /// remapper is not currently applying a mouse-to-stick mapping.
    /// </summary>
    public int DetectSlot(TextWriter log)
    {
        var slots = XInputReader.ConnectedSlots();
        if (slots.Count == 0)
            return -1;

        var baseline = new Dictionary<int, (short X, short Y)>();
        foreach (var s in slots)
            if (XInputReader.TryRead(s, out var b))
                baseline[s] = (b.RightX, b.RightY);

        var peak = slots.ToDictionary(s => s, _ => 0.0);

        var sw = Stopwatch.StartNew();
        double next = 0;
        while (sw.Elapsed.TotalMilliseconds < 400)
        {
            _inject.MoveRelative(48, 0);
            foreach (var s in slots)
            {
                if (!XInputReader.TryRead(s, out var cur))
                    continue;
                double move = Math.Abs(cur.RightX - baseline[s].X) + Math.Abs(cur.RightY - baseline[s].Y);
                if (move > peak[s])
                    peak[s] = move;
            }

            next += 1.0;
            SpinTo(sw, next);
        }

        Settle(300);

        log.WriteLine($"  xinput        : {XInputReader.Description}");
        log.WriteLine($"  slots present : {string.Join(", ", slots)}");
        foreach (var s in slots)
            log.WriteLine($"  slot {s} motion : {peak[s]:0}");

        int best = -1;
        double bestPeak = 0;
        foreach (var s in slots)
            if (peak[s] > bestPeak)
                (best, bestPeak) = (s, peak[s]);

        return bestPeak < 800 ? -1 : best;
    }

    public ProbeReport Run(ProbeOptions o, int slot, string padDescription, TextWriter log)
    {
        var report = new ProbeReport
        {
            Slot = slot,
            PadDescription = padDescription,
            ImpulseCounts = o.ImpulseCounts,
        };

        bool raised = TimeBeginPeriod(1) == 0;
        var clock = Stopwatch.StartNew();
        _slot = slot;
        try
        {
            foreach (var axis in o.TestY ? new[] { "x", "y" } : new[] { "x" })
            {
                log.WriteLine($"  sweeping {axis.ToUpperInvariant()} axis");

                foreach (var speed in o.Speeds)
                {
                    int dx = axis == "x" ? speed : 0;
                    int dy = axis == "y" ? speed : 0;

                    var hold = new List<ProbeSample>();
                    double counts = HoldWindow(dx, dy, o.HoldMs, axis, speed, clock, report.Samples, hold);
                    double steady = AverageTail(hold, o.AverageMs);

                    report.Points.Add(new ProbePoint
                    {
                        Axis = axis,
                        Speed = speed,
                        CountsPerMs = counts,
                        Steady = steady,
                    });

                    log.WriteLine($"    {speed,4} counts/ms inferred  ->  steady {steady,10:0}");

                    IdleWindow(o.IdleMs, axis, clock, report.Samples);
                }
            }

            // A single impulse, then watch the stick coast down. That decay is the
            // smoothing term, and no steady-state sweep can reveal it.
            log.WriteLine("  step response");
            _inject.MoveRelative(o.ImpulseCounts, 0);
            var swStep = Stopwatch.StartNew();
            double next = 0;
            double peak = 0;
            while (swStep.Elapsed.TotalMilliseconds < o.StepMs)
            {
                if (XInputReader.TryRead(slot, out var s))
                {
                    // s.RightX is a short and may legally be -32768 (full deflection),
                    // which Math.Abs(short) cannot negate — widen it first.
                    if (Math.Abs((int)s.RightX) > Math.Abs(peak))
                        peak = s.RightX;
                    report.Step.Add(new ProbeSample
                    {
                        TMs = clock.Elapsed.TotalMilliseconds,
                        Dx = 0,
                        Dy = 0,
                        Rx = s.RightX,
                        Ry = s.RightY,
                        Phase = "step",
                        Axis = "x",
                    });
                }

                next += 1.0;
                SpinTo(swStep, next);
            }

            report.PeakAfterImpulse = peak;
        }
        finally
        {
            if (raised)
            {
                try { TimeEndPeriod(1); } catch { /* nothing useful to do */ }
            }
        }

        return report;
    }

    /// <summary>
    /// Injects (dx, dy) every millisecond for <paramref name="ms"/> and records the
    /// pad each time. Returns the injected counts per millisecond actually achieved
    /// (the loop can run slower than 1 kHz, and an honest rate matters more than a
    /// nominal one).
    /// </summary>
    private double HoldWindow(int dx, int dy, int ms, string axis, int speed,
                              Stopwatch clock, List<ProbeSample> all, List<ProbeSample> hold)
    {
        var sw = Stopwatch.StartNew();
        double next = 0;
        int injections = 0;

        while (sw.Elapsed.TotalMilliseconds < ms)
        {
            _inject.MoveRelative(dx, dy);
            injections++;

            if (XInputReader.TryRead(_slot, out var s))
            {
                var sample = new ProbeSample
                {
                    TMs = clock.Elapsed.TotalMilliseconds,
                    Dx = dx,
                    Dy = dy,
                    Rx = s.RightX,
                    Ry = s.RightY,
                    Phase = "hold",
                    Axis = axis,
                    Speed = speed,
                };
                all.Add(sample);
                hold.Add(sample);
            }

            next += 1.0;
            SpinTo(sw, next);
        }

        double elapsedMs = Math.Max(1.0, sw.Elapsed.TotalMilliseconds);
        return injections / elapsedMs;
    }

    private void IdleWindow(int ms, string axis, Stopwatch clock, List<ProbeSample> all)
    {
        var sw = Stopwatch.StartNew();
        double next = 0;
        while (sw.Elapsed.TotalMilliseconds < ms)
        {
            if (XInputReader.TryRead(_slot, out var s))
            {
                all.Add(new ProbeSample
                {
                    TMs = clock.Elapsed.TotalMilliseconds,
                    Rx = s.RightX,
                    Ry = s.RightY,
                    Phase = "idle",
                    Axis = axis,
                });
            }

            next += 1.0;
            SpinTo(sw, next);
        }
    }

    private static double AverageTail(List<ProbeSample> samples, int ms)
    {
        if (samples.Count == 0)
            return 0;
        int take = Math.Min(samples.Count, Math.Max(1, ms));
        double sum = 0;
        for (int i = samples.Count - take; i < samples.Count; i++)
            sum += samples[i].Rx;
        return sum / take;
    }

    private static void Settle(int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalMilliseconds < ms)
            Thread.Sleep(1);
    }

    private static void SpinTo(Stopwatch sw, double targetMs)
    {
        while (true)
        {
            double remaining = targetMs - sw.Elapsed.TotalMilliseconds;
            if (remaining <= 0)
                return;
            if (remaining > 1.2)
                Thread.Sleep(1);
            else
                Thread.SpinWait(60);
        }
    }

    public void Dispose() => _inject.Dispose();
}
