using System.Diagnostics;
using PadForge.Core.Input;

namespace PadForge.Core.Identify;

/// <summary>One moment of the passive capture: physical mouse counts and the pad.</summary>
public sealed class PassiveSample
{
    public double TMs { get; set; }
    public int Dx { get; set; }
    public int Dy { get; set; }
    public short Rx { get; set; }
    public short Ry { get; set; }
    public int RxRaw { get; set; }
    public int RyRaw { get; set; }
}

public sealed class PassiveOptions
{
    /// <summary>How long to capture.</summary>
    public double Seconds { get; init; } = 20;

    /// <summary>XInput slot holding the remapper's pad; -1 auto-detects.</summary>
    public int Slot { get; init; } = -1;

    /// <summary>Minimum samples whose motion is counted as "moving".</summary>
    public int MinDelta { get; init; } = 1;

    /// <summary>
    /// Read the mouse straight from its HID collection instead of Raw Input.
    /// Needed while the remapper's active layer has grabbed the pointer, because
    /// that hides the mouse from Raw Input but leaves the HID stream alone.
    /// </summary>
    public bool UseHid { get; init; }
}

public sealed class PassiveReport
{
    public int Slot { get; set; }
    public string PadDescription { get; set; } = "";
    public List<PassiveSample> Samples { get; } = new();

    public void WriteCsv(TextWriter w)
    {
        w.WriteLine("t_ms,dx,dy,rx,ry,rx_raw,ry_raw");
        foreach (var s in Samples)
            w.WriteLine($"{s.TMs:0.000},{s.Dx},{s.Dy},{s.Rx},{s.Ry},{s.RxRaw},{s.RyRaw}");
    }

    public void WriteSummary(TextWriter w)
    {
        // Never call Math.Abs on a raw short/int: short.MinValue (-32768) is a legal
        // stick reading (full deflection) and cannot be negated, so Math.Abs(short)
        // throws OverflowException. Widen before taking the absolute value.
        int moving = Samples.Count(s => Math.Abs((long)s.Dx) >= 1 || Math.Abs((long)s.Dy) >= 1);
        int rightPushed = Samples.Count(s => Math.Abs((int)s.Rx) >= 800);
        double maxRx = Samples.Count == 0 ? 0 : Samples.Max(s => Math.Abs((int)s.Rx));
        double maxRy = Samples.Count == 0 ? 0 : Samples.Max(s => Math.Abs((int)s.Ry));

        w.WriteLine();
        w.WriteLine($"slot {Slot}  ({PadDescription})");
        w.WriteLine($"samples        : {Samples.Count}");
        w.WriteLine($"moving samples : {moving}");
        w.WriteLine($"stick pushed   : {rightPushed} samples with |rx| >= 800");
        w.WriteLine($"peak |rx|      : {maxRx:0}   ({100.0 * maxRx / 32767.0:0.0}% of full scale)");
        w.WriteLine($"peak |ry|      : {maxRy:0}   ({100.0 * maxRy / 32767.0:0.0}% of full scale)");

        // A first-order gain: how much right-stick the mouse produced per count.
        // Smoothing makes the instantaneous pairing lag, so this is a floor, not
        // the whole story — the CSV is where the curve really gets fit.
        var xSlope = Slope(Samples.Where(s => Math.Abs((long)s.Dx) >= 1).Select(s => ((double)s.Dx, (double)s.Rx)));
        var ySlope = Slope(Samples.Where(s => Math.Abs((long)s.Dy) >= 1).Select(s => ((double)s.Dy, (double)s.Ry)));
        w.WriteLine($"~ gain rx/dx   : {xSlope:0.0000}");
        w.WriteLine($"~ gain ry/dy   : {ySlope:0.0000}");
    }

    private static double Slope(IEnumerable<(double X, double Y)> pairs)
    {
        double n = 0, sx = 0, sy = 0, sxx = 0, sxy = 0;
        foreach (var (x, y) in pairs)
        {
            n++; sx += x; sy += y; sxx += x * x; sxy += x * y;
        }
        if (n < 2)
            return 0;
        double denom = n * sxx - sx * sx;
        return denom == 0 ? 0 : (n * sxy - sx * sy) / denom;
    }
}

/// <summary>
/// Passive identification of a running remapper's mouse-to-stick transfer.
///
/// Unlike <see cref="MouseStickProbe"/> this injects nothing and needs no driver.
/// It watches the physical mouse through Raw Input while also reading the
/// remapper's virtual pad through XInput, so the user simply moves the mouse and
/// we log (physical counts, stick output) side by side. Both programs read the
/// same hardware, so the pairs are directly comparable.
///
/// Nothing here reads or modifies the other program's files.
/// </summary>
public sealed class PassiveMouseProbe
{
    /// <summary>Finds the XInput slot that is present. Returns -1 when none is.</summary>
    public static int DetectSlot()
    {
        var slots = XInputReader.ConnectedSlots();
        return slots.Count == 0 ? -1 : slots[0];
    }

    public PassiveReport Run(PassiveOptions o, int slot, string padDescription, TextWriter log,
                             CancellationToken token = default)
    {
        var report = new PassiveReport { Slot = slot, PadDescription = padDescription };

        using IPhysicalMouse mouse = o.UseHid ? HidMouse.Start() : RawMouse.Start();
        if (!mouse.Started)
        {
            log.WriteLine($"  mouse ({mouse.Description}) : FAILED — " + mouse.Error);
            log.WriteLine("  (this is the piece that reads the physical mouse; without it there is nothing to pair)");
            return report;
        }

        log.WriteLine($"  mouse            : {mouse.Description} — listening");
        log.WriteLine($"  xinput           : {XInputReader.Description}");
        log.WriteLine($"  slot             : {slot}");
        log.WriteLine();
        log.WriteLine($"Capturing for {o.Seconds:0.#}s. Move the mouse now — slow pans, fast sweeps, short");
        log.WriteLine("flicks, and brief pauses. Ctrl+C stops early.");
        log.WriteLine();

        var clock = Stopwatch.StartNew();
        double nextTick = 0;
        double nextReport = 1.0;
        int lastCount = 0;

        while (clock.Elapsed.TotalSeconds < o.Seconds && !token.IsCancellationRequested)
        {
            var (dx, dy) = mouse.TakeDeltas();

            short rx = 0, ry = 0;
            bool connected = XInputReader.TryRead(slot, out var pad);
            if (connected)
            {
                rx = pad.RightX;
                ry = pad.RightY;
            }

            report.Samples.Add(new PassiveSample
            {
                TMs = clock.Elapsed.TotalMilliseconds,
                Dx = dx,
                Dy = dy,
                Rx = rx,
                Ry = ry,
                RxRaw = rx,
                RyRaw = ry,
            });

            double now = clock.Elapsed.TotalSeconds;
            if (now >= nextReport)
            {
                int n = report.Samples.Count;
                double sumDx = 0, sumDy = 0;
                int maxRx = 0, maxRy = 0;
                for (int i = lastCount; i < n; i++)
                {
                    sumDx += report.Samples[i].Dx;
                    sumDy += report.Samples[i].Dy;
                    maxRx = Math.Max(maxRx, Math.Abs((int)report.Samples[i].Rx));
                    maxRy = Math.Max(maxRy, Math.Abs((int)report.Samples[i].Ry));
                }
                log.WriteLine($"[{now,5:0.0}s] mouse dx={sumDx,7:0} dy={sumDy,7:0}   stick peak |rx|={maxRx,5} |ry|={maxRy,5}");
                lastCount = n;
                nextReport += 1.0;
            }

            nextTick += 1.0;
            SpinTo(clock, nextTick);
        }

        return report;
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
}
