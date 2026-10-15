using PadForge.Core.Rewasd;

namespace PadForge.Core.Engine;

/// <summary>
/// PadForge's model of reWASD's mouse-to-right-stick transfer, built out of the
/// config's own numbers (<c>devices.hardware[].…stick</c>): scaleFactorX/Y,
/// smoothing, noiseFilter and the response curve. reWASD does not publish the
/// transfer function, so this is an approximation — the exact maths is the static
/// RE's job (status.md §23n/§26d), and swapping it in is the whole point of
/// <see cref="IMouseStickModel"/>.
///
/// How the approximation works:
/// <list type="number">
///   <item>mouse counts accumulate into a leaky integrator, so its value tracks the
///         mouse <b>velocity</b> (counts per millisecond) and falls back towards
///         zero when the mouse stops — that is what keeps the view from drifting on
///         forever after a flick;</item>
///   <item><c>smoothing</c> sets only the filter's time constant (how long the
///         integrator takes to follow the mouse). The steady response is normalised
///         out, so the smoothing slider does <b>not</b> secretly change
///         sensitivity the way the first cut did;</item>
///   <item><c>noiseFilter</c> is a jitter gate that only bites while the mouse is at
///         rest, so stationary wobble is ignored but a 1-count micro-aim while
///         moving is never dropped (the first cut dropped those and read as
///         stutter);</item>
///   <item>the velocity is scaled by <c>scaleFactor/100</c> (X=400 -&gt; x4) and run
///         through the config's own response curve.</item>
/// </list>
/// </summary>
public sealed class MouseStickConverter : IMouseStickModel
{
    /// <summary>
    /// Counts-per-millisecond of smoothed mouse velocity that would fill the
    /// response curve's x-axis (0..32768), before the config's scale factors. Chosen
    /// so the config's own numbers keep the calibration this model has always had.
    /// The exact constant is precisely what the RE will replace.
    /// </summary>
    private const double TravelPerCountPerMs = 53.7;

    private readonly MouseStickSettings _settings;
    private readonly ResponseCurve _curveX;
    private readonly ResponseCurve _curveY;

    private double _accumX;
    private double _accumY;

    public MouseStickConverter(MouseStickSettings settings)
    {
        _settings = settings;
        _curveX = new ResponseCurve(settings.CurveX);
        _curveY = new ResponseCurve(settings.CurveY);
    }

    public MouseStickSettings Settings => _settings;

    public bool InvertY { get; set; }

    public double Trim { get; set; } = 1.0;

    public void Add(int dx, int dy)
    {
        int noise = _settings.NoiseFilter;

        // A stationary-jitter gate, not a movement dead-band: a sub-threshold event
        // is only swallowed while the integrator is already at rest. Dropping every
        // such event unconditionally (the first cut) ate slow micro-aim.
        // Widen to long: Math.Abs(int) throws OverflowException on int.MinValue, and
        // these deltas come straight from the device.
        if (noise > 0 && Math.Abs((long)dx) <= noise && Math.Abs((long)dy) <= noise && IsAtRest())
            return;

        _accumX += dx;
        _accumY += dy;
    }

    public void Reset()
    {
        _accumX = 0;
        _accumY = 0;
    }

    /// <summary>Advances by <paramref name="dtMs"/> and returns the right-stick axes.</summary>
    public (short X, short Y) Step(double dtMs)
    {
        if (dtMs <= 0)
            dtMs = 1;

        double decay = DecayPerMs(_settings.Smoothing);
        _accumX *= Math.Pow(decay, dtMs);
        _accumY *= Math.Pow(decay, dtMs);

        // Normalise the leaky integrator back to counts-per-millisecond, so smoothing
        // is only a filter on the transient and never a hidden gain. The integrator's
        // fixed point for a constant velocity x is x*d/(1-d), so that is what divides.
        double steady = decay / (1.0 - decay);
        double vx = _accumX / steady;
        double vy = _accumY / steady;

        double x = ToAxis(vx * Gain(_settings.ScaleFactorX) * Trim, _curveX);
        double y = ToAxis(vy * Gain(_settings.ScaleFactorY) * Trim, _curveY);

        // Windows mouse Y grows downwards; the stick's Y grows upwards.
        short stickY = (short)-y;
        if (InvertY)
            stickY = (short)-stickY;

        return ((short)x, stickY);
    }

    private bool IsAtRest()
        => Math.Abs(_accumX) < _settings.NoiseFilter + 0.5 &&
           Math.Abs(_accumY) < _settings.NoiseFilter + 0.5;

    private static double Gain(double scaleFactor) => scaleFactor / 100.0 * TravelPerCountPerMs;

    /// <summary>
    /// How fast the leaky integrator follows the mouse, derived from the config's
    /// <c>smoothing</c> (0 = crisp, 10 = smooth). The first cut used
    /// <c>4 + s*5.6</c> ms (s=6 -&gt; ~38 ms), which coasted long enough to read as
    /// "aiming on glass"; the config only says the slider is at 6, not what it does,
    /// so this is a deliberately crisper approximation pending the RE.
    /// </summary>
    private static double DecayPerMs(int smoothing)
    {
        double halfLifeMs = 1.2 + Math.Clamp(smoothing, 0, 10) * 2.0;   // 1.2 .. 21.2 ms
        return Math.Pow(0.5, 1.0 / halfLifeMs);
    }

    private static double ToAxis(double travel, ResponseCurve curve)
    {
        double input = Math.Clamp(Math.Abs(travel) / 32768.0, 0.0, 1.0);
        double value = curve.Evaluate(input);
        double axis = value * 32767.0;
        return travel < 0 ? -axis : axis;
    }
}
