using PadForge.Core.Rewasd;

namespace PadForge.Core.Engine;

/// <summary>
/// The stick response curve exactly as the reWASD config stores it
/// (<c>devices.hardware[].default.stick.curves.points</c>).
///
/// Each point is <c>(travel, value)</c> out of 32768 (a signed-16 axis). The
/// x axis of the curve is <b>travel</b> (mouse movement) and the y axis is
/// <b>value</b> (stick deflection). The curve is anchored at (0,0) and (1,1),
/// and interpolated linearly between the config's points — which for this config
/// reproduces: 0.0625-&gt;0.2, 0.25-&gt;0.4, 0.5-&gt;0.6, 0.75-&gt;0.8.
/// </summary>
public sealed class ResponseCurve
{
    private readonly double[] _x;
    private readonly double[] _y;

    /// <summary>Straight 1:1 line (used when a config has no curve).</summary>
    public static ResponseCurve Linear { get; } = new(Array.Empty<RewasdCurvePoint>(), 32768.0);

    public ResponseCurve(IReadOnlyList<RewasdCurvePoint> points, double fullScale = 32768.0)
    {
        var xs = new List<double> { 0.0 };
        var ys = new List<double> { 0.0 };

        foreach (var point in points.OrderBy(p => p.Travel))
        {
            double x = point.Travel / fullScale;
            double y = point.Value / fullScale;
            if (x <= 0 || x >= 1)
                continue;
            if (x <= xs[^1])
                continue;
            xs.Add(x);
            ys.Add(y);
        }

        if (xs[^1] < 1.0)
        {
            xs.Add(1.0);
            ys.Add(1.0);
        }

        _x = xs.ToArray();
        _y = ys.ToArray();
        IsLinear = _x.Length == 2;
    }

    public bool IsLinear { get; }

    public int PointCount => _x.Length;

    /// <summary>Maps an input fraction (0..1) to an output fraction (0..1).</summary>
    public double Evaluate(double input)
    {
        if (input <= 0)
            return 0;
        if (input >= 1)
            return 1;

        for (int i = 1; i < _x.Length; i++)
        {
            if (input > _x[i])
                continue;

            double span = _x[i] - _x[i - 1];
            if (span <= 0)
                return _y[i];
            double t = (input - _x[i - 1]) / span;
            return _y[i - 1] + t * (_y[i] - _y[i - 1]);
        }
        return 1.0;
    }

    public override string ToString()
        => IsLinear
            ? "linear"
            : string.Join(" ", _x.Zip(_y, (x, y) => $"{x:0.###}->{y:0.###}"));
}
