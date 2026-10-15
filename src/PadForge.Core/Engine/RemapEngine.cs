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
    private readonly Dictionary<int, IMouseStickModel> _sticks = new();

    private readonly Dictionary<int, bool> _keyDown = new();
    private readonly Dictionary<int, bool> _mouseDown = new();

    private readonly bool[] _wantButtons = new bool[ButtonCount];
    private readonly short[] _wantAxes = new short[AxisCount];
    private readonly bool[] _sentButtons = new bool[ButtonCount];
    private readonly short[] _sentAxes = new short[AxisCount];

    private readonly Sticks _stickAccum = new();

    /// <summary>
    /// Per-layer sensitivity multiplier, set from a UI while the engine runs.
    /// 1.0 means "use the config's own scale factors", which is the default. Float
    /// on purpose: reads and writes of a float are atomic, so the UI thread can
    /// change it mid-run without a lock on the hot path.
    /// </summary>
    private readonly float[] _trim;

    private int _layer = ProfileRuntime.BaseLayer;

    /// <summary>
    /// Set while the off (passthrough) layer is engaged by a key press. reWASD
    /// records the off key as "hold to turn remapping off"; PadForge makes it a
    /// toggle, so this holds the layer to return to and -1 means "not off".
    /// </summary>
    private int _offLayer = -1;

    private bool _disposed;

    public RemapEngine(ProfileRuntime profile, IVirtualPad pad, InterceptionInput input)
    {
        _profile = profile;
        _pad = pad;
        _input = input;

        int maxLayer = ProfileRuntime.BaseLayer;
        foreach (var id in profile.Layers.Keys)
            maxLayer = Math.Max(maxLayer, id);
        _trim = new float[maxLayer + 2];
        Array.Fill(_trim, 1f);

        // Force the very first report to carry every axis, so the pad starts in a
        // known state instead of inheriting whatever the last program left.
        Array.Fill(_sentAxes, short.MinValue);
    }

    /// <summary>
    /// Optional trace sink: one line a second, plus one per layer change, so a live
    /// run can be read back afterwards. Null (the default) costs nothing.
    /// </summary>
    public TextWriter? Trace { get; set; }

    /// <summary>Master switch. Off = pass everything through and release the pad.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>When false the real mouse keeps working and does not feed the stick.</summary>
    public bool HideMouse { get; set; } = true;

    /// <summary>
    /// When true the mouse wheel also stays from the game, alongside movement.
    /// Off by default: the wheel is normally a real in-game bind (weapon swap) and
    /// is not what turns aim assist off.
    /// </summary>
    public bool HideWheel { get; set; }

    /// <summary>
    /// When true the engine takes the physical mouse's HID collection exclusively,
    /// the way reWASD does, and reads the mouse itself.
    ///
    /// This is the piece that actually re-arms Warzone's aim assist. Swallowing
    /// strokes inside the mouse <i>class</i> stack (Interception) hides the mouse
    /// from the desktop, but the game reads Raw Input, which is fed below that — so
    /// the add-on can still tell a mouse is there. Holding the collection with no
    /// sharing stops Windows from receiving a report at all, which is exactly what
    /// reWASD does and why it keeps aim assist (§18a, §27).
    ///
    /// Off by default: it republishes nothing, so while it is on the desktop has no
    /// pointer (the pad still works, and the off layer or the stop hotkey gives the
    /// mouse straight back).
    /// </summary>
    public bool GrabMouseAtHid { get; set; }

    /// <summary>One-line state of the HID grab, for the UI status line.</summary>
    public string GrabStatus { get; private set; } = "off";

    private HidMouseGrab? _grab;
    private double _grabRetryAtMs;

    /// <summary>
    /// When true the physical keyboard is hidden whole while remapping, except for
    /// <see cref="EscapeKey"/>. Off by default, because the config only maps part of
    /// the board — the keys it does not map (R for reload, B, V, …) are real in-game
    /// binds. Turning it on leaves only the escape key and the pad reaching the game.
    /// Requires <see cref="EscapeKey"/> to be set; without one it stays off, because
    /// hiding the keyboard with no way back would lock the user out.
    /// </summary>
    public bool HideKeyboard { get; set; }

    /// <summary>
    /// Scan code that always reaches Windows even when <see cref="HideKeyboard"/> is
    /// set — in the app it is the stop hotkey. -1 means "no escape key", which also
    /// disables keyboard hiding.
    /// </summary>
    public int EscapeKey { get; set; } = -1;

    /// <summary>
    /// Smallest and largest sensitivity trim a UI may set. These must stay in step
    /// with the UI's own limits (SensitivityOverrides.Min/Max): a smaller cap here
    /// silently clamps what the UI happily displays.
    /// </summary>
    public const float MinTrim = 0.10f;
    public const float MaxTrim = 20.00f;

    /// <summary>
    /// Per-layer sensitivity multiplier for the mouse-to-stick gain. 1.0 uses the
    /// config's own scaleFactorX/Y. Safe to call from another thread while running.
    /// </summary>
    public float LayerTrim(int layer) =>
        layer >= 0 && layer < _trim.Length ? Volatile.Read(ref _trim[layer]) : 1f;

    public void SetLayerTrim(int layer, float value)
    {
        if (layer < 0 || layer >= _trim.Length)
            return;
        if (float.IsNaN(value) || float.IsInfinity(value))
            return;
        Volatile.Write(ref _trim[layer], Math.Clamp(value, MinTrim, MaxTrim));
    }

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
    private double _nowMs;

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
                EnsureGrab();

                batch.Clear();
                _input.Poll(batch);
                _grab?.Drain(batch);

                foreach (var ev in batch)
                    Handle(ev);

                double now = clock.Elapsed.TotalMilliseconds;
                _nowMs = now;
                if (now - lastTick >= 1.0)
                {
                    Tick(now - lastTick);
                    lastTick = now;
                }

                if (now >= _nextStatus)
                {
                    string line =
                        $"layer={_layer} ({_profile.ShiftDescription(_layer)})  " +
                        $"events={_eventsSeen} swallowed={_eventsSwallowed}  " +
                        $"mouseHid={GrabStatus}  " +
                        $"L={_wantAxes[(int)PadAxis.LeftStickX]},{_wantAxes[(int)PadAxis.LeftStickY]} " +
                        $"R={_wantAxes[(int)PadAxis.RightStickX]},{_wantAxes[(int)PadAxis.RightStickY]}";
                    Status?.Invoke(line);
                    WriteTrace(line);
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
            if (_grab is not null)
            {
                _grab.Dispose();
                _grab = null;
                GrabStatus = "off";
            }
            _input.ShouldSwallow = null;
            if (timerRaised)
            {
                try { TimeEndPeriod(1); } catch { /* nothing useful to do */ }
            }
            Stopped?.Invoke();
        }
    }

    // ---- input ----

    /// <summary>
    /// Takes or gives back the physical mouse's HID collection to match the current
    /// layer. Called once per loop iteration, on the loop thread, so the grab is only
    /// ever touched from one place.
    /// </summary>
    private void EnsureGrab()
    {
        bool want = Enabled && GrabMouseAtHid && !_profile.Layer(_layer).IsPassthrough;

        if (!want)
        {
            if (_grab is not null)
            {
                _grab.Dispose();
                _grab = null;
                _grabRetryAtMs = 0;
                GrabStatus = "released";
                WriteTrace("mouse HID: released (mouse handed back to Windows)");
            }
            else if (!GrabMouseAtHid)
            {
                GrabStatus = "off";
            }
            return;
        }

        if (_grab is not null)
            return;

        // Retry a failed take, but not every millisecond: the usual reason is that
        // something else (reWASD) is holding the mouse, and that will not change
        // between two ticks.
        if (_nowMs < _grabRetryAtMs)
            return;

        var grab = HidMouseGrab.Start();
        if (grab.Started)
        {
            _grab = grab;
            GrabStatus = $"taken x{grab.Collections}";
            WriteTrace($"mouse HID: taken ({grab.Collections} collection(s)) - Windows no longer sees the mouse");
        }
        else
        {
            grab.Dispose();
            _grabRetryAtMs = _nowMs + 2000;
            GrabStatus = "failed: " + (grab.Error ?? "unknown");
            WriteTrace("mouse HID: NOT taken - " + GrabStatus);
        }
    }

    private void Handle(InputEvent ev)
    {
        if (ev.IsMouse)
        {
            // While the grab owns the mouse, its events (Device < 0) are the only
            // mouse truth; anything still arriving down the class stack is stale and
            // must not be counted twice.
            if (_grab is not null && ev.Device >= 0)
                return;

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
        bool was = IsDown(_keyDown, key);
        _keyDown[key] = down;
        _eventsSeen++;
        if (down != was)
            OnEdge(key, isMouse: false, down);
    }

    private void SetMouse(int id, bool down)
    {
        if (id == 0)
            return;
        bool was = IsDown(_mouseDown, id);
        _mouseDown[id] = down;
        _eventsSeen++;
        if (down != was)
            OnEdge(id, isMouse: true, down);
    }

    /// <summary>
    /// Press and release edges. Only the press edge matters here: the base layer's
    /// jumps into the off layer are treated as a <b>toggle</b>, so one press turns
    /// remapping off and the next press turns it back on. That is what the config
    /// describes anyway — a base-layer jump into the OFF layer plus an in-layer jump
    /// back — and because this fires only on a real edge, key auto-repeat cannot
    /// flip it twice.
    /// </summary>
    private void OnEdge(int key, bool isMouse, bool down)
    {
        if (!down || !Enabled)
            return;

        var baseLayer = _profile.Layer(ProfileRuntime.BaseLayer);
        var table = isMouse ? baseLayer.MouseButtons : baseLayer.Keys;
        if (!table.TryGetValue(key, out var bindings))
            return;

        foreach (var b in bindings)
        {
            if (b.Kind != BindKind.JumpLayer)
                continue;
            if (!_profile.Layer(b.TargetLayer).IsPassthrough)
                continue;

            _offLayer = _offLayer == b.TargetLayer ? -1 : b.TargetLayer;
        }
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
            // Hidden per kind, because the pieces are used very differently:
            //   * movement is what turns Warzone's aim assist off, so HideMouse
            //     owns it and it is on by default;
            //   * the wheel is usually a real in-game bind (next/previous weapon)
            //     that has nothing to do with aiming, so it has its own switch and
            //     passes by default;
            //   * buttons follow the config, exactly as before.
            // While the HID grab owns the mouse, everything the class stack still
            // produces is stale, so it all goes.
            swallow = _grab is not null
                ? true
                : ev.Kind switch
                {
                    InputKind.MouseMove => HideMouse,
                    InputKind.MouseWheel => HideWheel,
                    InputKind.MouseButtonDown or InputKind.MouseButtonUp
                        => layer.MouseButtons.ContainsKey(MouseButtonId(ev)),
                    _ => false,
                };
        }
        else
        {
            int key = ProfileRuntime.KeyOf(ev.Code, ev.Extended);

            // The whole keyboard is hidden only when the user asks for it, because
            // the config maps just part of the board — the rest (R for reload, B,
            // V, …) are real in-game binds that must keep working. Off by default.
            // The escape key (the stop hotkey) always passes, so a hidden keyboard
            // can never lock the user out; with no escape key set, fall back to
            // hiding only what the layer maps.
            swallow = HideKeyboard && EscapeKey >= 0 && key != EscapeKey
                ? true
                : layer.Keys.ContainsKey(key);
        }

        if (swallow)
            _eventsSwallowed++;
        return swallow;
    }

    /// <summary>
    /// Writes one trace line, timed by the run loop's clock. Tracing must never be
    /// what takes the engine down, so a dead sink is swallowed.
    /// </summary>
    private void WriteTrace(string text)
    {
        var sink = Trace;
        if (sink is null)
            return;

        try { sink.WriteLine($"{_nowMs,9:0.0} ms  {text}"); }
        catch { /* tracing is best effort */ }
    }

    private void SetLayer(int layer)
    {
        if (layer == _layer)
            return;
        _layer = layer;
        WriteTrace($"layer -> {layer} ({_profile.ShiftDescription(layer)})");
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
            _offLayer = -1;
            SetLayer(ProfileRuntime.BaseLayer);
            return;
        }

        // The toggle beats everything: off means off, whatever else is held.
        if (_offLayer >= 0)
        {
            SetLayer(_offLayer);
            return;
        }

        int best = ProfileRuntime.BaseLayer;
        var baseLayer = _profile.Layer(ProfileRuntime.BaseLayer);

        // Jumps into a passthrough layer are toggles (see OnEdge), so they take no
        // part in the hold resolution below.
        foreach (var (key, bindings) in baseLayer.Keys)
        {
            if (!IsDown(_keyDown, key))
                continue;
            foreach (var b in bindings)
                if (b.Kind == BindKind.JumpLayer && !_profile.Layer(b.TargetLayer).IsPassthrough)
                    best = Prefer(best, b.TargetLayer);
        }

        foreach (var (key, bindings) in baseLayer.MouseButtons)
        {
            if (!IsDown(_mouseDown, key))
                continue;
            foreach (var b in bindings)
                if (b.Kind == BindKind.JumpLayer && !_profile.Layer(b.TargetLayer).IsPassthrough)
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

        var sticks = _stickAccum;
        sticks.Clear();

        if (active)
        {
            foreach (var (key, bindings) in layer.Keys)
            {
                if (!IsDown(_keyDown, key))
                    continue;
                foreach (var b in bindings)
                    Apply(b, sticks);
            }

            foreach (var (key, bindings) in layer.MouseButtons)
            {
                if (!IsDown(_mouseDown, key))
                    continue;
                foreach (var b in bindings)
                    Apply(b, sticks);
            }
        }

        _wantAxes[(int)PadAxis.LeftStickX] = ToAxis(Math.Clamp(sticks.LeftX, -1.0, 1.0));
        _wantAxes[(int)PadAxis.LeftStickY] = ToAxis(Math.Clamp(sticks.LeftY, -1.0, 1.0));

        var stick = Stick();
        short rx = 0, ry = 0;
        if (active && HideMouse)
        {
            stick.Trim = LayerTrim(_layer);
            (rx, ry) = stick.Step(dtMs);
        }
        else
            stick.Reset();

        if (active)
        {
            // An assigned stick direction takes the axis over; an additive one (the
            // ADS recoil pull-down) is layered on whatever the mouse produced.
            if (sticks.HasRightX)
                rx = (short)Math.Clamp(sticks.RightX * 32767.0, -32768, 32767);
            if (sticks.HasRightY)
                ry = (short)Math.Clamp(sticks.RightY * 32767.0, -32768, 32767);
            if (sticks.AddRightX != 0)
                rx = (short)Math.Clamp(rx + sticks.AddRightX, -32768, 32767);
            if (sticks.AddRightY != 0)
                ry = (short)Math.Clamp(ry + sticks.AddRightY, -32768, 32767);
        }

        _wantAxes[(int)PadAxis.RightStickX] = rx;
        _wantAxes[(int)PadAxis.RightStickY] = ry;

        Flush();
    }

    /// <summary>Layers one binding's effect into this tick's wanted pad state.</summary>
    private void Apply(PadBinding b, Sticks sticks)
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
                    sticks.LeftX += b.Dx;
                else if (b.Axis == PadAxis.LeftStickY)
                    sticks.LeftY += b.Dy;
                else if (b.Axis == PadAxis.RightStickX)
                {
                    sticks.RightX += b.Dx;
                    sticks.HasRightX = true;
                }
                else
                {
                    sticks.RightY += b.Dy;
                    sticks.HasRightY = true;
                }
                break;

            case BindKind.StickBias:
                if (b.Axis == PadAxis.RightStickX)
                    sticks.AddRightX += b.Dx * b.Value;
                else
                    sticks.AddRightY += b.Dy * b.Value;
                break;

            case BindKind.JumpLayer:
                break; // handled by ResolveLayer
        }
    }

    /// <summary>This tick's stick accumulation, reused so the loop never allocates.</summary>
    private sealed class Sticks
    {
        public double LeftX, LeftY;

        /// <summary>An input took the right axis over (an absolute stick direction).</summary>
        public double RightX, RightY;
        public bool HasRightX, HasRightY;

        /// <summary>Deflections added on top of whatever else drives the right axis.</summary>
        public double AddRightX, AddRightY;

        public void Clear()
        {
            LeftX = LeftY = RightX = RightY = AddRightX = AddRightY = 0;
            HasRightX = HasRightY = false;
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

    private IMouseStickModel Stick()
    {
        if (_sticks.TryGetValue(_layer, out var model))
            return model;

        var settings = _profile.Layer(_layer).Stick ?? _profile.Layer(ProfileRuntime.BaseLayer).Stick;
        model = MouseStickModels.Create(settings ?? new Rewasd.MouseStickSettings());
        _sticks[_layer] = model;
        return model;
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
