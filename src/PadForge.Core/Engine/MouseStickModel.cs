using PadForge.Core.Rewasd;

namespace PadForge.Core.Engine;

/// <summary>
/// The one seam between the run loop and "how mouse counts become right-stick
/// deflection". Every other part of the engine is driven straight by the config;
/// this is the part reWASD does not publish, so it is deliberately swappable.
///
/// Today <see cref="MouseStickConverter"/> approximates it from the config's own
/// values. When the static RE lands (status.md §23n/§26d) the exact implementation
/// drops in here — see <see cref="MouseStickModels"/> — and the run loop does not
/// change.
/// </summary>
public interface IMouseStickModel
{
    /// <summary>The values this model was built from (the config's stick block).</summary>
    MouseStickSettings Settings { get; }

    /// <summary>A gain multiplier on the config's own scale factors. 1.0 is the config.</summary>
    double Trim { get; set; }

    /// <summary>Accumulates one mouse movement event, in raw counts with signs.</summary>
    void Add(int dx, int dy);

    /// <summary>Drops the accumulated movement — call when idle or on a layer change.</summary>
    void Reset();

    /// <summary>Advances by <paramref name="dtMs"/> and returns the right-stick axes.</summary>
    (short X, short Y) Step(double dtMs);
}

/// <summary>
/// Builds the model the engine uses. This is the single place the RE's exact
/// transfer function will be swapped in, so nothing else has to move: return a
/// <c>RewasdExactModel</c> here and every layer gains it at once.
/// </summary>
public static class MouseStickModels
{
    public static IMouseStickModel Create(MouseStickSettings settings) => new MouseStickConverter(settings);
}
