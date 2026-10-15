using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using PadForge.Core.Engine;
using PadForge.Core.Output;

namespace PadForge.App;

/// <summary>One row in the layer list, and whether the engine is in it right now.</summary>
public sealed class LayerRow : INotifyPropertyChanged
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Tag { get; init; } = "";
    public bool IsPassthrough { get; init; }

    private bool _isActive;
    public bool IsActive
    {
        get => _isActive;
        set { if (_isActive == value) return; _isActive = value; Raise(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One pad button in the indicator array.</summary>
public sealed class ButtonCell : INotifyPropertyChanged
{
    public string Label { get; init; } = "";
    public PadButton Button { get; init; }

    /// <summary>False when the profile never uses this button — drawn faint.</summary>
    public bool IsMapped
    {
        get => _isMapped;
        set { if (_isMapped == value) return; _isMapped = value; Raise(); }
    }
    private bool _isMapped;

    private bool _isOn;
    public bool IsOn
    {
        get => _isOn;
        set { if (_isOn == value) return; _isOn = value; Raise(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One stick scope: a grid, a dot, and the numbers under it.</summary>
public sealed class StickScopeVm : INotifyPropertyChanged
{
    public string Title { get; init; } = "";
    public string Source { get; init; } = "";

    private double _dotX, _dotY;
    private string _xText = "0.00", _yText = "0.00";

    public double DotX { get => _dotX; set { if (Math.Abs(_dotX - value) < 0.01) return; _dotX = value; Raise(); } }
    public double DotY { get => _dotY; set { if (Math.Abs(_dotY - value) < 0.01) return; _dotY = value; Raise(); } }
    public string XText { get => _xText; set { if (_xText == value) return; _xText = value; Raise(); } }
    public string YText { get => _yText; set { if (_yText == value) return; _yText = value; Raise(); } }

    public void Reset()
    {
        DotX = 0;
        DotY = 0;
        XText = "0.00";
        YText = "0.00";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// One layer the user may edit the mouse-to-stick gain for. Only layers that
/// actually drive the stick are offered — the OFF/passthrough layer is left out
/// on purpose, because trimming it would do nothing.
/// </summary>
public sealed class TrimTarget : INotifyPropertyChanged
{
    public int Id { get; init; }
    public string Label { get; init; } = "";

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected == value) return; _isSelected = value; Raise(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class MainViewModel : INotifyPropertyChanged
{
    /// <summary>Half a scope, minus the dot's radius — how far the dot can travel.</summary>
    private const double DotTravel = 72.0;

    /// <summary>Width of the trigger bars, in pixels. Must match the XAML track.</summary>
    private const double TriggerTrack = 168.0;

    public ObservableCollection<LayerRow> Layers { get; } = new();
    public ObservableCollection<ButtonCell> Buttons { get; } = new();
    public ObservableCollection<StickScopeVm> Scopes { get; } = new();

    /// <summary>Layers the user can edit the mouse-to-stick gain for (no passthrough layer).</summary>
    public ObservableCollection<TrimTarget> TrimTargets { get; } = new();

    public StickScopeVm LeftStick { get; } = new() { Title = "Left stick", Source = "keyboard" };
    public StickScopeVm RightStick { get; } = new() { Title = "Right stick", Source = "mouse" };

    public MainViewModel()
    {
        Scopes.Add(LeftStick);
        Scopes.Add(RightStick);

        foreach (var (button, label) in ButtonSet)
            Buttons.Add(new ButtonCell { Button = button, Label = label });
    }

    // ------------------------------------------------------------------ profile

    private string _profileName = "No profile loaded";
    public string ProfileName { get => _profileName; private set => Set(ref _profileName, value); }

    private string _profilePath = "Open a .rewasd file to begin.";
    public string ProfilePath { get => _profilePath; private set => Set(ref _profilePath, value); }

    private string _profileMeta = "";
    public string ProfileMeta { get => _profileMeta; private set => Set(ref _profileMeta, value); }

    // ---- engine state ----

    private bool _isRunning;
    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (_isRunning == value) return;
            _isRunning = value;
            Raise(nameof(IsRunning));
            Raise(nameof(IsStopped));
            Raise(nameof(ToggleText));
            Raise(nameof(RunStateText));
            Raise(nameof(CanStart));
        }
    }

    public bool IsStopped => !_isRunning;
    public bool CanStart => !_isRunning && HasProfile;
    public string ToggleText => _isRunning ? "Stop" : "Start";
    public string RunStateText => _isRunning ? "Running" : "Stopped";

    private bool _hasProfile;
    public bool HasProfile
    {
        get => _hasProfile;
        private set
        {
            if (_hasProfile == value) return;
            _hasProfile = value;
            Raise();
            Raise(nameof(CanStart));
            Raise(nameof(CanTrim));
        }
    }

    private string _statusText = "Load a .rewasd profile to begin.";
    public string StatusText { get => _statusText; set { if (_statusText == value) return; _statusText = value; Raise(); } }

    private string _hintText = "";
    public string HintText
    {
        get => _hintText;
        set
        {
            if (_hintText == value) return;
            _hintText = value;
            Raise();
            Raise(nameof(HintVisibility));
        }
    }

    public Visibility HintVisibility
        => string.IsNullOrEmpty(_hintText) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>
    /// Whether the physical mouse is hidden from Windows and the game while
    /// remapping. On the wire this is the one switch that makes the game see only
    /// the virtual pad instead of a real mouse — reWASD's "enhanced mouse mute".
    /// </summary>
    private bool _hideMouse = true;
    public bool HideMouse
    {
        get => _hideMouse;
        set
        {
            if (_hideMouse == value) return;
            _hideMouse = value;
            Raise();
            Raise(nameof(HideMouseDetail));
            HideMouseChanged?.Invoke(value);
        }
    }

    public string HideMouseDetail => _hideMouse
        ? "no mouse movement reaches the game"
        : "the real mouse keeps driving the game too";

    /// <summary>Raised when the user flips the option, so it can be saved and applied live.</summary>
    public event Action<bool>? HideMouseChanged;

    /// <summary>
    /// Whether the physical keyboard is hidden from Windows and the game while
    /// remapping. Only the stop hotkey stays live. This closes the same leak the
    /// mouse switch closes: the config only hides the keys it maps, so an unmapped
    /// key reaching the game reads as keyboard-and-mouse and drops aim assist.
    /// </summary>
    private bool _hideKeyboard;
    public bool HideKeyboard
    {
        get => _hideKeyboard;
        set
        {
            if (_hideKeyboard == value) return;
            _hideKeyboard = value;
            Raise();
            Raise(nameof(HideKeyboardDetail));
            HideKeyboardChanged?.Invoke(value);
        }
    }

    public string HideKeyboardDetail => _hideKeyboard
        ? "only the stop hotkey still reaches Windows"
        : "unmapped keys (reload, map, …) keep working";

    /// <summary>Raised when the user flips the option, so it can be saved and applied live.</summary>
    public event Action<bool>? HideKeyboardChanged;

    /// <summary>
    /// Whether the mouse wheel is hidden from the game along with the movement.
    /// Off by default: the wheel is normally a real in-game bind (weapon swap) and
    /// is not what turns aim assist off.
    /// </summary>
    private bool _hideWheel;
    public bool HideWheel
    {
        get => _hideWheel;
        set
        {
            if (_hideWheel == value) return;
            _hideWheel = value;
            Raise();
            Raise(nameof(HideWheelDetail));
            HideWheelChanged?.Invoke(value);
        }
    }

    public string HideWheelDetail => _hideWheel
        ? "the wheel does not reach the game either"
        : "the wheel still swaps weapons in the game";

    /// <summary>Raised when the user flips the option, so it can be saved and applied live.</summary>
    public event Action<bool>? HideWheelChanged;

    /// <summary>
    /// Whether PadForge takes the mouse away from Windows at the HID level while
    /// remapping. This is the switch that makes Warzone keep aim assist armed: the
    /// game reads Raw Input, which is fed below the mouse class stack, so swallowing
    /// strokes there is not enough. reWASD does exactly this (it opens the physical
    /// mouse collection with no sharing), and it is why reWASD keeps aim assist.
    /// </summary>
    private bool _grabMouseAtHid;
    public bool GrabMouseAtHid
    {
        get => _grabMouseAtHid;
        set
        {
            if (_grabMouseAtHid == value) return;
            _grabMouseAtHid = value;
            Raise();
            Raise(nameof(GrabMouseAtHidDetail));
            GrabMouseAtHidChanged?.Invoke(value);
        }
    }

    public string GrabMouseAtHidDetail => _grabMouseAtHid
        ? "the game gets no mouse at all - this is what re-arms aim assist"
        : "the mouse still reaches Windows below the remapper (aim assist can drop)";

    /// <summary>Raised when the user flips the option, so it can be saved and applied live.</summary>
    public event Action<bool>? GrabMouseAtHidChanged;

    /// <summary>
    /// Extra key → pad bindings on top of the profile, one per comma, e.g. "R=X".
    /// Keys the profile never mentions (R, in the reference config) are not unmapped
    /// in reWASD's sense — they are simply not mappings, so they reach the game as
    /// real keyboard input. A target here hides the key and presses the pad instead.
    /// </summary>
    private string _extraBindings = "";
    public string ExtraBindings
    {
        get => _extraBindings;
        set
        {
            if (_extraBindings == value) return;
            _extraBindings = value;
            Raise();
            ExtraBindingsChanged?.Invoke(value);
        }
    }

    public event Action<string>? ExtraBindingsChanged;

    /// <summary>How to turn remapping off and on again, read from the profile itself.</summary>
    private string _toggleHint = "";
    public string ToggleHint
    {
        get => _toggleHint;
        private set
        {
            if (_toggleHint == value) return;
            _toggleHint = value;
            Raise();
            Raise(nameof(ToggleHintVisibility));
        }
    }

    public Visibility ToggleHintVisibility
        => string.IsNullOrEmpty(_toggleHint) ? Visibility.Collapsed : Visibility.Visible;

    // ---- trace ----

    private bool _traceEnabled;
    public bool TraceEnabled
    {
        get => _traceEnabled;
        set
        {
            if (_traceEnabled == value) return;
            _traceEnabled = value;
            Raise();
            Raise(nameof(TraceText));
        }
    }

    public string TraceText => _traceEnabled ? "Trace file: on" : "Trace file: off";

    private string _tracePath = "";
    public string TracePath
    {
        get => _tracePath;
        set
        {
            if (_tracePath == value) return;
            _tracePath = value;
            Raise();
            Raise(nameof(TraceVisibility));
        }
    }

    public Visibility TraceVisibility
        => string.IsNullOrEmpty(_tracePath) ? Visibility.Collapsed : Visibility.Visible;

    // ---- live layer ----

    private string _activeTitle = "—";
    private string _activeDetail = "no layer active";
    private bool _activePassthrough;

    public string ActiveTitle { get => _activeTitle; private set { if (_activeTitle == value) return; _activeTitle = value; Raise(); } }
    public string ActiveDetail { get => _activeDetail; private set { if (_activeDetail == value) return; _activeDetail = value; Raise(); } }
    public bool ActivePassthrough { get => _activePassthrough; private set { if (_activePassthrough == value) return; _activePassthrough = value; Raise(); } }

    /// <summary>Layer the engine is in right now; the trim control targets this one.</summary>
    public int ActiveLayerId { get; private set; } = ProfileRuntime.BaseLayer;

    // ---- sensitivity trim ----

    private string _sensitivityText = "1.00×";
    public string SensitivityText { get => _sensitivityText; set => Set(ref _sensitivityText, value); }

    private string _sensitivityLayerText = "Base layer";
    public string SensitivityLayerText { get => _sensitivityLayerText; set => Set(ref _sensitivityLayerText, value); }

    private string _sensitivityDetail = "load a profile to trim the mouse-to-stick gain";
    public string SensitivityDetail { get => _sensitivityDetail; set => Set(ref _sensitivityDetail, value); }

    public bool CanTrim => _hasProfile;

    /// <summary>Pseudo-layer id meaning "apply the same trim to every layer".</summary>
    public const int TrimAll = -1;

    /// <summary>
    /// Which layer the +/- edits. This is deliberately <b>not</b> the live layer:
    /// the engine may be sitting in the OFF layer while the user has the cursor
    /// back, and trimming OFF would edit a layer that never drives the stick.
    /// Defaults to "All" and only changes when the user picks a layer.
    /// </summary>
    public int TrimLayerId { get; private set; } = TrimAll;

    public void SelectTrimLayer(int id)
    {
        TrimLayerId = id;
        foreach (var t in TrimTargets)
            t.IsSelected = t.Id == id;
        Raise(nameof(TrimLayerId));
        Raise(nameof(TrimLayerLabel));
    }

    public string TrimLayerLabel
    {
        get
        {
            if (TrimLayerId == TrimAll)
                return "all layers";
            return TrimTargets.FirstOrDefault(t => t.Id == TrimLayerId)?.Label
                ?? (TrimLayerId == ProfileRuntime.BaseLayer ? "Base" : "Layer " + TrimLayerId);
        }
    }

    // ---- counters ----

    private string _seenText = "0";
    private string _capturedText = "0";
    private string _rateText = "0/s";
    private string _capturedShare = "0%";

    public string SeenText { get => _seenText; private set { if (_seenText == value) return; _seenText = value; Raise(); } }
    public string CapturedText { get => _capturedText; private set { if (_capturedText == value) return; _capturedText = value; Raise(); } }
    public string RateText { get => _rateText; private set { if (_rateText == value) return; _rateText = value; Raise(); } }
    public string CapturedShare { get => _capturedShare; private set { if (_capturedShare == value) return; _capturedShare = value; Raise(); } }

    private double _leftTriggerFill, _rightTriggerFill;
    private string _leftTriggerText = "0", _rightTriggerText = "0";

    public double LeftTriggerFill { get => _leftTriggerFill; private set { if (Math.Abs(_leftTriggerFill - value) < 0.5) return; _leftTriggerFill = value; Raise(); } }
    public double RightTriggerFill { get => _rightTriggerFill; private set { if (Math.Abs(_rightTriggerFill - value) < 0.5) return; _rightTriggerFill = value; Raise(); } }
    public string LeftTriggerText { get => _leftTriggerText; private set { if (_leftTriggerText == value) return; _leftTriggerText = value; Raise(); } }
    public string RightTriggerText { get => _rightTriggerText; private set { if (_rightTriggerText == value) return; _rightTriggerText = value; Raise(); } }

    private ProfileRuntime? _runtime;
    private long _lastSeen;
    private long _lastSampleTicks;

    // ---- loading ----

    public void LoadProfile(ProfileRuntime runtime, string path)
    {
        _runtime = runtime;
        HasProfile = true;

        ProfileName = runtime.Name;
        ProfilePath = path;

        var meta = new List<string>();
        meta.Add($"{runtime.Layers.Count} layer{(runtime.Layers.Count == 1 ? "" : "s")}");
        if (runtime.ProcessNames.Count > 0)
            meta.Add("targets " + string.Join(", ", runtime.ProcessNames));
        if (!string.IsNullOrWhiteSpace(runtime.Author))
            meta.Add("by " + runtime.Author);
        ProfileMeta = string.Join("  ·  ", meta);

        // Which pad buttons this profile ever uses (so unused ones stay faint).
        var mapped = new HashSet<PadButton>();
        foreach (var layer in runtime.Layers.Values)
            foreach (var b in layer.AllBindings)
                if (b.Kind == BindKind.Button)
                    mapped.Add(b.Button);

        foreach (var cell in Buttons)
            cell.IsMapped = mapped.Contains(cell.Button);

        // The keys that switch remapping off, straight out of the profile, so the
        // window can say which key it is instead of the user having to guess.
        var toggles = new List<string>();
        foreach (var (key, bindings) in runtime.Layer(ProfileRuntime.BaseLayer).Keys)
        {
            foreach (var b in bindings)
            {
                if (b.Kind != BindKind.JumpLayer)
                    continue;
                if (runtime.TryLayer(b.TargetLayer, out var target) && target.IsPassthrough)
                    toggles.Add(ProfileRuntime.KeyName(key));
            }
        }

        ToggleHint = toggles.Count == 0
            ? ""
            : "Press " + string.Join(" or ", toggles.Distinct()) +
              " to turn remapping off, and again to turn it back on.";

        Layers.Clear();
        foreach (var layer in runtime.Layers.Values.OrderBy(l => l.Id))
        {
            Layers.Add(new LayerRow
            {
                Id = layer.Id,
                Title = layer.Id == ProfileRuntime.BaseLayer ? "Base" : $"Layer {layer.Id}",
                Detail = runtime.ShiftDescription(layer.Id),
                Tag = DescribeLayer(layer),
                IsPassthrough = layer.IsPassthrough,
            });
        }

        // The layers the user may trim: everything that drives the stick, i.e.
        // everything except the OFF/passthrough layer. "All" comes first and is
        // the default, so one knob moves base, ADS and para together.
        TrimTargets.Clear();
        TrimTargets.Add(new TrimTarget { Id = TrimAll, Label = "All" });
        foreach (var layer in runtime.Layers.Values.OrderBy(l => l.Id))
        {
            if (layer.IsPassthrough)
                continue;

            TrimTargets.Add(new TrimTarget
            {
                Id = layer.Id,
                Label = layer.Id == ProfileRuntime.BaseLayer
                    ? "Base"
                    : runtime.ShiftDescription(layer.Id),
            });
        }

        SelectTrimLayer(TrimAll);

        LeftStick.Reset();
        RightStick.Reset();

        StatusText = "Ready. Start the engine to map input.";
        HintText = "";
    }

    private static string DescribeLayer(ProfileLayer layer)
    {
        if (layer.IsPassthrough)
            return "everything passes through";

        int keys = layer.Keys.Count;
        int mouse = layer.MouseButtons.Count;
        var parts = new List<string>();
        if (keys > 0) parts.Add($"{keys} key{(keys == 1 ? "" : "s")}");
        if (mouse > 0) parts.Add($"{mouse} mouse");
        return string.Join(" + ", parts);
    }

    public void SetActiveLayer(int layerId, ProfileRuntime runtime)
    {
        foreach (var row in Layers)
            row.IsActive = row.Id == layerId;

        ActiveLayerId = layerId;

        bool found = runtime.TryLayer(layerId, out var layer);
        ActiveTitle = layerId == ProfileRuntime.BaseLayer
            ? "Base layer"
            : $"Layer {layerId} · {runtime.ShiftDescription(layerId)}";
        ActiveDetail = found
            ? DescribeLayer(layer)
            : "no bindings";
        ActivePassthrough = found && layer.IsPassthrough;
    }

    // ---- per-tick update ----

    public void Update(PadSnapshot snap)
    {
        LeftStick.DotX = snap.Stick(PadAxis.LeftStickX) * DotTravel;
        LeftStick.DotY = -snap.Stick(PadAxis.LeftStickY) * DotTravel;
        LeftStick.XText = snap.Stick(PadAxis.LeftStickX).ToString("+0.00;-0.00;0.00");
        LeftStick.YText = snap.Stick(PadAxis.LeftStickY).ToString("+0.00;-0.00;0.00");

        RightStick.DotX = snap.Stick(PadAxis.RightStickX) * DotTravel;
        RightStick.DotY = -snap.Stick(PadAxis.RightStickY) * DotTravel;
        RightStick.XText = snap.Stick(PadAxis.RightStickX).ToString("+0.00;-0.00;0.00");
        RightStick.YText = snap.Stick(PadAxis.RightStickY).ToString("+0.00;-0.00;0.00");

        foreach (var cell in Buttons)
            cell.IsOn = snap.IsOn(cell.Button);

        SeenText = snap.EventsSeen.ToString("N0");
        CapturedText = snap.EventsCaptured.ToString("N0");
        CapturedShare = snap.EventsSeen == 0
            ? "0%"
            : (100.0 * snap.EventsCaptured / snap.EventsSeen).ToString("0") + "%";

        double lt = snap.Trigger(PadAxis.LeftTrigger);
        double rt = snap.Trigger(PadAxis.RightTrigger);
        LeftTriggerFill = lt * TriggerTrack;
        RightTriggerFill = rt * TriggerTrack;
        LeftTriggerText = ((int)snap.Axis(PadAxis.LeftTrigger)).ToString();
        RightTriggerText = ((int)snap.Axis(PadAxis.RightTrigger)).ToString();

        // events per second, from wall-clock deltas rather than assuming the tick rate
        long now = Environment.TickCount64;
        long dt = now - _lastSampleTicks;
        if (dt >= 500)
        {
            double seconds = dt / 1000.0;
            RateText = ((snap.EventsSeen - _lastSeen) / seconds).ToString("N0") + "/s";
            _lastSeen = snap.EventsSeen;
            _lastSampleTicks = now;
        }
    }

    /// <summary>Clears everything back to a stopped, neutral state.</summary>
    public void Reset()
    {
        LeftStick.Reset();
        RightStick.Reset();
        foreach (var cell in Buttons)
            cell.IsOn = false;
        foreach (var row in Layers)
            row.IsActive = false;

        SeenText = "0";
        CapturedText = "0";
        CapturedShare = "0%";
        RateText = "0/s";
        _lastSeen = 0;
        _lastSampleTicks = Environment.TickCount64;

        LeftTriggerFill = 0;
        RightTriggerFill = 0;
        LeftTriggerText = "0";
        RightTriggerText = "0";

        ActiveTitle = "—";
        ActiveDetail = "engine stopped";
        ActivePassthrough = false;
    }

    private static readonly (PadButton Button, string Label)[] ButtonLayout =
    {
        (PadButton.A, "A"), (PadButton.B, "B"), (PadButton.X, "X"), (PadButton.Y, "Y"),
        (PadButton.LeftShoulder, "LB"), (PadButton.RightShoulder, "RB"),
        (PadButton.LeftThumb, "L3"), (PadButton.RightThumb, "R3"),
        (PadButton.Back, "Back"), (PadButton.Start, "Start"),
        (PadButton.DpadUp, "Up"), (PadButton.DpadDown, "Down"),
        (PadButton.DpadLeft, "Left"), (PadButton.DpadRight, "Right"),
    };

    public static IReadOnlyList<(PadButton Button, string Label)> ButtonSet => ButtonLayout;

    // ---- INotifyPropertyChanged ----

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
    }
}
