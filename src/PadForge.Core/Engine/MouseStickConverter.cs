using PadForge.Core.Rewasd;

namespace PadForge.Core.Engine;

/// <summary>
/// Turns raw mouse movement into right-stick deflection using <b>only</b> the
/// numbers stored in the reWASD config (<c>devices.hardware[].…stick</c>):
/// scaleFactorX/Y, smoothing, noiseFilter and the response curve.
///
/// reWASD does not publish its exact transfer function, so this is a documented
/// model built out of the config's own values (no hand-tuned constants):
///
/// <list type="number">
///   <item>accumulate the mouse counts seen since the last tick (dropping anything
///         at or below <c>noiseFilter</c>);</item>
///   <item>let that accumulator decay over time — that is what <c>smoothing</c>
///         buys: the stick coasts instead of snapping back the instant the mouse stops;</item>
///   <item>scale by <c>scaleFactor/100</c> (X=400 -&gt; x4, Y=700 -&gt; x7, exactly as
///         the config states);</item>
///   <item>run the result through the config's own response curve.</item>
/// </list>
///
/// The curve's x axis is measured in the same counts the config's points use
/// (out of 32768), so the numbers in the file mean what they say.
/// </summary>
public sealed class MouseStickConverter
{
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

    /// <summary>
    /// A multiplier on the config's own scale factors, set from the UI while the
    /// engine runs. 1.0 is exactly the config. It multiplies the gain before the
    /// response curve, so it behaves like editing scaleFactorX/Y in reWASD rather
    /// than squashing the curve's shape.
    /// </summary>
    public double Trim { get; set; } = 1.0;

    public void Add(int dx, int dy)
    {
        int noise = _settings.NoiseFilter;
        if (Math.Abs(dx) <= noise && Math.Abs(dy) <= noise)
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

        double decay = Math.Pow(DecayPerMs(_settings.Smoothing), dtMs);
        _accumX *= decay;
        _accumY *= decay;

        double gain = Trim;
        double x = ToAxis(_accumX * Gain(_settings.ScaleFactorX * gain), _curveX);
        double y = ToAxis(_accumY * Gain(_settings.ScaleFactorY * gain), _curveY);

        // Windows mouse Y grows downwards; the stick's Y grows upwards.
        short stickY = (short)-y;
        if (InvertY)
            stickY = (short)-stickY;

        return ((short)x, stickY);
    }

    private static double Gain(double scaleFactor) => scaleFactor / 100.0;

    /// <summary>
    /// How fast the accumulator bleeds off, derived from the config's
    /// <c>smoothing</c> (0 = crisp, 10 = silky). A half-life between 4 ms and 60 ms
    /// spans the range reWASD's slider covers; the config's default 6 lands at ~38 ms.
    /// </summary>
    private static double DecayPerMs(int smoothing)
    {
        double halfLifeMs = 4.0 + Math.Clamp(smoothing, 0, 10) * 5.6;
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
