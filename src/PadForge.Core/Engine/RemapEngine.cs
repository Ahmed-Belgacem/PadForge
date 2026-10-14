using System.Diagnostics;
using System.Runtime.InteropServices;
using PadForge.Core.Input;
using PadForge.Core.Output;

namespace PadForge.Core.Engine;

/// <summary>
/// The run loop. Reads every keyboard/mouse event from the Interception driver,
/// decides whether it is consumed (hidden) or passed through, keeps the active
/// layer, and drives the virtual pad.
///
/// The design mirrors reWASD's: nothing is "unmapped" up front. Consumption is
/// decided per input, per layer, per tick — so the same physical key can be
/// swallowed in one layer and passed through in another (that is exactly how the
/// config's "off" layer gives the real mouse and keyboard back).
/// </summary>
public sealed class RemapEngine : IDisposable
{
    private static readonly int ButtonCount = Enum.GetValues<PadButton>().Length;
    private static readonly int AxisCount = Enum.GetValues<PadAxis>().Length;

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint ms);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint ms);

    private readonly ProfileRuntime _profile;
    private readonly IVirtualPad _pad;
    private readonly InterceptionInput _input;
    private readonly Dictionary<int, MouseStickConverter> _sticks = new();

    private readonly Dictionary<int, bool> _keyDown = new();
    private readonly Dictionary<int, bool> _mouseDown = new();

    private readonly bool[] _wantButtons = new bool[ButtonCount];
    private readonly short[] _wantAxes = new short[AxisCount];
    private readonly bool[] _sentButtons = new bool[ButtonCount];
    private readonly short[] _sentAxes = new short[AxisCount];

    private int _layer = ProfileRuntime.BaseLayer;
    private bool _disposed;

    public RemapEngine(ProfileRuntime profile, IVirtualPad pad, InterceptionInput input)
    {
        _profile = profile;
        _pad = pad;
        _input = input;

        // Force the very first report to carry every axis, so the pad starts in a
        // known state instead of inheriting whatever the last program left.
        Array.Fill(_sentAxes, short.MinValue);
    }

    /// <summary>Master switch. Off = pass everything through and release the pad.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>When false the real mouse keeps working and does not feed the stick.</summary>
    public bool HideMouse { get; set; } = true;

    /// <summary>How long to sleep when no input is pending.</summary>
    public int IdleSleepMs { get; set; } = 1;

    public int CurrentLayer => Volatile.Read(ref _layer);

    /// <summary>Number of input events the driver has handed us.</summary>
    public long EventsSeen => Volatile.Read(ref _eventsSeen);

    /// <summary>Number of those events the engine consumed instead of passing on.</summary>
    public long EventsCaptured => Volatile.Read(ref _eventsSwallowed);

    /// <summary>Raised whenever the active layer changes.</summary>
    public event Action<int, ProfileLayer>? LayerChanged;

    /// <summary>Raised once per second with a one-line status, when a sink is attached.</summary>
    public event Action<string>? Status;

    private long _eventsSeen;
    private long _eventsSwallowed;
    private double _nextStatus;

    /// <summary>Raised once the driver is capturing and the pad is live.</summary>
    public event Action? Started;

    /// <summary>Raised after the loop exits and the pad has been released.</summary>
    public event Action? Stopped;

    public void Run(CancellationToken token)
    {
        _input.ShouldSwallow = ShouldSwallow;
        _input.StartCapturing();
        _pad.Connect();
        Started?.Invoke();

        // 1 ms system timer: without it Thread.Sleep(1) can be ~15 ms and the first
        // key of a press would feel late. This is the same trick the AHK build used.
        bool timerRaised = false;
        try { timerRaised = TimeBeginPeriod(1) == 0; } catch { /* not fatal */ }

        var clock = Stopwatch.StartNew();
        double lastTick = 0;
        _nextStatus = 1000;
        var batch = new List<InputEvent>(256);

        try
        {
            while (!token.IsCancellationRequested)
            {
                batch.Clear();
                _input.Poll(batch);

                foreach (var ev in batch)
                    Handle(ev);

                double now = clock.Elapsed.TotalMilliseconds;
                if (now - lastTick >= 1.0)
                {
                    Tick(now - lastTick);
                    lastTick = now;
                }

                if (now >= _nextStatus)
                {
                    Status?.Invoke(
                        $"layer={_layer} ({_profile.ShiftDescription(_layer)})  " +
                        $"events={_eventsSeen} swallowed={_eventsSwallowed}");
                    _nextStatus = now + 1000;
                }

                if (batch.Count == 0)
                    Thread.Sleep(Math.Max(1, IdleSleepMs));
                else
                    Thread.Yield();
            }
        }
        finally
        {
            Release();
            _input.ShouldSwallow = null;
            if (timerRaised)
            {
                try { TimeEndPeriod(1); } catch { /* nothing useful to do */ }
            }
            Stopped?.Invoke();
        }
    }

    // ---- input ----

    private void Handle(InputEvent ev)
    {
        if (ev.IsMouse)
        {
            switch (ev.Kind)
            {
                case InputKind.MouseMove:
                    Stick().Add(ev.X, ev.Y);
                    break;
                case InputKind.MouseButtonDown:
                    SetMouse(MouseButtonId(ev), true);
                    break;
                case InputKind.MouseButtonUp:
                    SetMouse(MouseButtonId(ev), false);
                    break;
            }
            return;
        }

        if (ev.Kind == InputKind.KeyDown)
            SetKey(ProfileRuntime.KeyOf(ev.Code, ev.Extended), true);
        else if (ev.Kind == InputKind.KeyUp)
            SetKey(ProfileRuntime.KeyOf(ev.Code, ev.Extended), false);
    }

    private void SetKey(int key, bool down)
    {
        _keyDown[key] = down;
        _eventsSeen++;
    }

    private void SetMouse(int id, bool down)
    {
        if (id == 0)
            return;
        _mouseDown[id] = down;
        _eventsSeen++;
    }

    /// <summary>Decides, for one event, whether it never reaches Windows or the game.</summary>
    private bool ShouldSwallow(InputEvent ev)
    {
        if (!Enabled)
            return false;

        var layer = _profile.Layer(_layer);
        if (layer.IsPassthrough)
            return false; // reWASD's "off" layer: hand everything back

        bool swallow;
        if (ev.IsMouse)
        {
            swallow = ev.Kind switch
            {
                InputKind.MouseMove => HideMouse,
                InputKind.MouseButtonDown or InputKind.MouseButtonUp
                    => layer.MouseButtons.ContainsKey(MouseButtonId(ev)),
                _ => false, // wheel and anything else pass through
            };
        }
        else
        {
            swallow = layer.Keys.ContainsKey(ProfileRuntime.KeyOf(ev.Code, ev.Extended));
        }

        if (swallow)
            _eventsSwallowed++;
        return swallow;
    }

    private void SetLayer(int layer)
    {
        if (layer == _layer)
            return;
        _layer = layer;
        LayerChanged?.Invoke(layer, _profile.Layer(layer));
    }

    /// <summary>
    /// The active layer is decided by the base layer's jump bindings only. The
    /// "jump back to 0" rules that live inside each layer are what reWASD records
    /// for the release edge, which hold-to-activate semantics already give us —
    /// honouring them here would immediately kick us back out of the layer.
    /// </summary>
    private void ResolveLayer()
    {
        if (!Enabled)
        {
            SetLayer(ProfileRuntime.BaseLayer);
            return;
        }

        int best = ProfileRuntime.BaseLayer;
        var baseLayer = _profile.Layer(ProfileRuntime.BaseLayer);

        foreach (var (key, bindings) in baseLayer.Keys)
        {
            if (!IsDown(_keyDown, key))
                continue;
            foreach (var b in bindings)
                if (b.Kind == BindKind.JumpLayer)
                    best = Prefer(best, b.TargetLayer);
        }

        foreach (var (key, bindings) in baseLayer.MouseButtons)
        {
            if (!IsDown(_mouseDown, key))
                continue;
            foreach (var b in bindings)
                if (b.Kind == BindKind.JumpLayer)
                    best = Prefer(best, b.TargetLayer);
        }

        SetLayer(best);
    }

    /// <summary>The "off" layer always wins; otherwise the highest layer id wins.</summary>
    private int Prefer(int current, int candidate)
    {
        if (candidate == current || candidate == ProfileRuntime.BaseLayer)
            return current;
        if (current == ProfileRuntime.BaseLayer)
            return candidate;

        bool candidateIsOff = _profile.Layer(candidate).IsPassthrough;
        bool currentIsOff = _profile.Layer(current).IsPassthrough;
        if (candidateIsOff)
            return candidate;
        if (currentIsOff)
            return current;
        return Math.Max(current, candidate);
    }

    // ---- state ----

    private void Tick(double dtMs)
    {
        ResolveLayer();
        var layer = _profile.Layer(_layer);
        bool active = Enabled && !layer.IsPassthrough;

        Array.Clear(_wantButtons);
        Array.Clear(_wantAxes);

        double lsx = 0, lsy = 0;

        if (active)
        {
            foreach (var (key, bindings) in layer.Keys)
            {
                if (!IsDown(_keyDown, key))
                    continue;
                foreach (var b in bindings)
                    Apply(b, ref lsx, ref lsy);
            }

            foreach (var (key, bindings) in layer.MouseButtons)
            {
                if (!IsDown(_mouseDown, key))
                    continue;
                foreach (var b in bindings)
                    Apply(b, ref lsx, ref lsy);
            }
        }

        _wantAxes[(int)PadAxis.LeftStickX] = ToAxis(lsx);
        _wantAxes[(int)PadAxis.LeftStickY] = ToAxis(lsy);

        var stick = Stick();
        if (active && HideMouse)
        {
            var (rx, ry) = stick.Step(dtMs);
            _wantAxes[(int)PadAxis.RightStickX] = rx;
            _wantAxes[(int)PadAxis.RightStickY] = ry;
        }
        else
        {
            stick.Reset();
            _wantAxes[(int)PadAxis.RightStickX] = 0;
            _wantAxes[(int)PadAxis.RightStickY] = 0;
        }

        Flush();
    }

    private void Apply(PadBinding b, ref double lsx, ref double lsy)
    {
        switch (b.Kind)
        {
            case BindKind.Button:
                _wantButtons[(int)b.Button] = true;
                break;
            case BindKind.Trigger:
                _wantAxes[(int)b.Axis] = 255;
                break;
            case BindKind.StickDirection:
                if (b.Axis == PadAxis.LeftStickX)
                    lsx = Math.Clamp(lsx + b.Dx, -1.0, 1.0);
                else if (b.Axis == PadAxis.LeftStickY)
                    lsy = Math.Clamp(lsy + b.Dy, -1.0, 1.0);
                break;
            case BindKind.JumpLayer:
                break; // handled by ResolveLayer
        }
    }

    /// <summary>Pushes only what changed, then one report — never a half-updated stick.</summary>
    private void Flush()
    {
        for (int i = 0; i < ButtonCount; i++)
        {
            if (_wantButtons[i] == _sentButtons[i])
                continue;
            _pad.SetButton((PadButton)i, _wantButtons[i]);
            _sentButtons[i] = _wantButtons[i];
        }

        for (int i = 0; i < AxisCount; i++)
        {
            if (_wantAxes[i] == _sentAxes[i])
                continue;
            _pad.SetAxis((PadAxis)i, _wantAxes[i]);
            _sentAxes[i] = _wantAxes[i];
        }

        _pad.Update();
    }

    /// <summary>Returns the pad to neutral on the way out.</summary>
    private void Release()
    {
        try
        {
            for (int i = 0; i < ButtonCount; i++)
                if (_sentButtons[i])
                {
                    _pad.SetButton((PadButton)i, false);
                    _sentButtons[i] = false;
                }

            for (int i = 0; i < AxisCount; i++)
                if (_sentAxes[i] != 0)
                {
                    _pad.SetAxis((PadAxis)i, 0);
                    _sentAxes[i] = 0;
                }

            _pad.Update();
        }
        catch
        {
            // the pad may already be gone; nothing useful to do while exiting
        }
    }

    // ---- helpers ----

    /// <summary>Copies the current state for a UI to draw. Safe to call at any time.</summary>
    public PadSnapshot Snapshot()
    {
        var buttons = new bool[ButtonCount];
        var axes = new short[AxisCount];
        Array.Copy(_wantButtons, buttons, ButtonCount);
        Array.Copy(_wantAxes, axes, AxisCount);

        return new PadSnapshot(
            Volatile.Read(ref _layer),
            Enabled,
            HideMouse,
            Volatile.Read(ref _eventsSeen),
            Volatile.Read(ref _eventsSwallowed),
            buttons,
            axes);
    }

    private MouseStickConverter Stick()
    {
        if (_sticks.TryGetValue(_layer, out var converter))
            return converter;

        var settings = _profile.Layer(_layer).Stick ?? _profile.Layer(ProfileRuntime.BaseLayer).Stick;
        converter = new MouseStickConverter(settings ?? new Rewasd.MouseStickSettings());
        _sticks[_layer] = converter;
        return converter;
    }

    private static bool IsDown(Dictionary<int, bool> map, int key)
        => map.TryGetValue(key, out var down) && down;

    private static short ToAxis(double v) => (short)Math.Clamp(v * 32767.0, -32768, 32767);

    /// <summary>reWASD/BTN mouse button id for an event: 1 left, 2 right, 3 middle, 4 X1, 5 X2.</summary>
    private static int MouseButtonId(InputEvent ev)
    {
        ushort s = ev.State;
        if ((s & (InterceptionApi.MouseLeftDown | InterceptionApi.MouseLeftUp)) != 0) return 1;
        if ((s & (InterceptionApi.MouseRightDown | InterceptionApi.MouseRightUp)) != 0) return 2;
        if ((s & (InterceptionApi.MouseMiddleDown | InterceptionApi.MouseMiddleUp)) != 0) return 3;
        if ((s & (InterceptionApi.MouseButton4Down | InterceptionApi.MouseButton4Up)) != 0) return 4;
        if ((s & (InterceptionApi.MouseButton5Down | InterceptionApi.MouseButton5Up)) != 0) return 5;
        return 0;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _input.ShouldSwallow = null;
    }
}
