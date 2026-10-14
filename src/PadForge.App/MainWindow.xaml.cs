using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using PadForge.Core.Engine;
using PadForge.Core.Input;
using PadForge.Core.Output;
using PadForge.Core.Rewasd;

namespace PadForge.App;

/// <summary>
/// The window owns the engine's lifetime: it builds the input, the pad and the
/// run loop when you press Start, and tears all three down when the loop ends —
/// for any reason, including a crash inside the loop. That single teardown path
/// is what guarantees the driver stops swallowing input.
/// </summary>
public partial class MainWindow : Window
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private const int WmHotKey = 0x0312;

    /// <summary>
    /// Keys we will never map, used for the "stop" hotkey. Scan codes, because
    /// that is what the engine speaks. F9 first.
    /// </summary>
    private static readonly (uint Vk, ushort Scan, string Name)[] StopKeyCandidates =
    {
        (0x78, 0x43, "F9"),
        (0x79, 0x44, "F10"),
        (0x7A, 0x57, "F11"),
        (0x7B, 0x58, "F12"),
        (0x77, 0x42, "F8"),
    };

    private readonly MainViewModel _vm = new();
    private readonly DispatcherTimer _timer;

    private ProfileRuntime? _runtime;

    private InterceptionInput? _input;
    private IVirtualPad? _pad;
    private RemapEngine? _engine;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    private IntPtr _hwnd;
    private HwndSource? _source;
    private int _hotkeyId;
    private bool _hotkeyRegistered;

    private StreamWriter? _trace;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;

        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33),
        };
        _timer.Tick += OnTick;

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    // ------------------------------------------------------------- lifecycle

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);

        _timer.Start();

        if (App.StartProfile is { } start)
            LoadProfile(start);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_engine is null || _runtime is null)
            return;

        var snapshot = _engine.Snapshot();
        _vm.Update(snapshot);
        _vm.SetActiveLayer(snapshot.Layer, _runtime);
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _timer.Stop();

        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source = null;
        }

        if (_cts is not null)
        {
            _cts.Cancel();
            try { _loop?.Wait(1500); } catch { /* shutting down anyway */ }
        }

        FinishStop();
    }

    // ---- profile ----

    private void OnToggleTrace(object sender, RoutedEventArgs e) => _vm.TraceEnabled = !_vm.TraceEnabled;

    private void OnOpenProfile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open a reWASD profile",
            Filter = "reWASD profiles (*.rewasd)|*.rewasd|All files (*.*)|*.*",
        };

        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),
            "reWASD", "Profiles");
        if (Directory.Exists(folder))
            dialog.InitialDirectory = folder;

        if (dialog.ShowDialog(this) == true)
            LoadProfile(dialog.FileName);
    }

    private void LoadProfile(string path)
    {
        if (_cts is not null)
        {
            _vm.StatusText = "Stop the engine before loading another profile.";
            return;
        }

        if (!File.Exists(path))
        {
            _vm.StatusText = "That file is not there any more: " + path;
            return;
        }

        try
        {
            var profile = RewasdProfileLoader.Load(path);
            _runtime = ProfileRuntime.Build(profile, path);
            _vm.LoadProfile(_runtime, path);
        }
        catch (Exception ex)
        {
            _vm.StatusText = "Could not read that profile — " + ex.GetType().Name + ": " + ex.Message;
        }
    }

    // ---- engine ----

    private void OnToggleEngine(object sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            _vm.StatusText = "Stopping…";
            _cts.Cancel();
            return;
        }

        StartEngine();
    }

    private void StartEngine()
    {
        if (_runtime is null || _cts is not null)
            return;

        InterceptionInput input;
        try
        {
            input = InterceptionInput.Open();
        }
        catch (Exception ex)
        {
            _vm.StatusText = "The Interception driver would not open — " + ex.Message +
                             "   It has to be installed, and PadForge usually needs to run as administrator.";
            return;
        }

        IVirtualPad pad;
        try
        {
            pad = new Xbox360Pad();
        }
        catch (Exception ex)
        {
            input.Dispose();
            _vm.StatusText = "The virtual pad would not open — " + ex.Message +
                             "   Is the ViGEmBus driver installed?";
            return;
        }

        var engine = new RemapEngine(_runtime, pad, input);
        _input = input;
        _pad = pad;
        _engine = engine;
        _cts = new CancellationTokenSource();

        if (_vm.TraceEnabled)
            engine.Trace = OpenTrace(_runtime);

        engine.LayerChanged += (id, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_runtime is not null)
                _vm.SetActiveLayer(id, _runtime);
        });

        engine.Started += () => Dispatcher.BeginInvoke(() =>
        {
            string toggle = string.IsNullOrEmpty(_vm.ToggleHint) ? "" : "  " + _vm.ToggleHint;
            _vm.StatusText = "Capturing. Every key and mouse move this layer maps is held by PadForge " +
                             "and never reaches Windows or the game. Everything else passes through." + toggle;
        });

        _vm.IsRunning = true;
        _vm.StatusText = "Starting…";
        RegisterStopHotkey();

        var token = _cts.Token;
        _loop = Task.Run(() => engine.Run(token), token);
        _ = _loop.ContinueWith(t =>
        {
            // Read the exception here so it is observed, then show it on the UI
            // thread after teardown (FinishStop writes its own status text).
            var fault = t.IsFaulted ? t.Exception?.GetBaseException().Message : null;

            Dispatcher.BeginInvoke(() =>
            {
                FinishStop();
                if (fault is not null)
                    _vm.StatusText = "The engine stopped on an error — " + fault;
            });
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// The one place the engine is torn down. Runs on the UI thread, after the
    /// loop has finished (whether it was asked to or it threw), and again from
    /// OnClosing — hence the guard.
    /// </summary>
    private void FinishStop()
    {
        if (_engine is null && _pad is null && _input is null && _cts is null)
            return;

        UnregisterStopHotkey();

        try { _engine?.Dispose(); } catch { /* already gone */ }
        try { _pad?.Dispose(); } catch { /* already gone */ }
        try { _input?.Dispose(); } catch { /* already gone */ }
        CloseTrace();

        _engine = null;
        _pad = null;
        _input = null;
        _loop = null;
        _cts?.Dispose();
        _cts = null;

        _vm.IsRunning = false;
        _vm.Reset();
        _vm.StatusText = "Stopped. Every key and the mouse are back with Windows.";
    }

    // ---- trace ----

    /// <summary>
    /// Opens a trace file under %LOCALAPPDATA%\PadForge and returns it as the
    /// engine's sink. The file starts with what the profile resolved to, so a run
    /// can be read back without the config next to it.
    /// </summary>
    private StreamWriter OpenTrace(ProfileRuntime runtime)
    {
        string folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PadForge");
        Directory.CreateDirectory(folder);

        string file = Path.Combine(folder, $"trace-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        var writer = new StreamWriter(file, append: false) { AutoFlush = true };

        writer.WriteLine("PadForge trace");
        writer.WriteLine("profile : " + runtime.Name);
        writer.WriteLine("file    : " + runtime.SourcePath);
        writer.WriteLine("started : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        writer.WriteLine();

        foreach (var layer in runtime.Layers.Values.OrderBy(l => l.Id))
        {
            string label = layer.Id == ProfileRuntime.BaseLayer
                ? "base"
                : runtime.ShiftDescription(layer.Id);

            writer.WriteLine(
                $"layer {layer.Id} ({label})  " +
                (layer.IsPassthrough ? "passes everything through" : "remaps to the pad") +
                $"  keys={layer.Keys.Count} mouse={layer.MouseButtons.Count}" +
                (layer.Stick is { } s
                    ? $"  stick scaleX={s.ScaleFactorX} scaleY={s.ScaleFactorY} " +
                      $"smoothing={s.Smoothing} noise={s.NoiseFilter}"
                    : ""));
        }

        writer.WriteLine();
        writer.WriteLine("  ms  what happened");

        _trace = writer;
        _vm.TracePath = file;
        return writer;
    }

    private void CloseTrace()
    {
        if (_trace is null)
            return;

        try
        {
            _trace.WriteLine();
            _trace.WriteLine("stopped : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            _trace.Dispose();
        }
        catch { /* the run is over either way */ }

        _trace = null;
    }

    // ---- stop hotkey ----
    //
    // Once the engine is capturing, the mouse belongs to the engine, so the
    /// Stop button cannot be clicked. The escape hatch is a key that no layer in
    /// the profile maps: the engine only swallows what the active layer knows
    /// about, so an unmapped key always reaches Windows and the hotkey fires.

    private void RegisterStopHotkey()
    {
        if (_runtime is null || _hotkeyRegistered || _hwnd == IntPtr.Zero)
            return;

        var key = ChooseFreeKey(_runtime);
        if (key is null)
            return;

        _hotkeyId = 0x0B0F;
        if (!RegisterHotKey(_hwnd, _hotkeyId, 0, key.Value.Vk))
            return;

        _hotkeyRegistered = true;
        _vm.HintText = "Press " + key.Value.Name + " to stop";
    }

    private void UnregisterStopHotkey()
    {
        if (_hotkeyRegistered && _hwnd != IntPtr.Zero)
            UnregisterHotKey(_hwnd, _hotkeyId);

        _hotkeyRegistered = false;
        _vm.HintText = "";
    }

    /// <summary>First candidate key that no layer of the profile maps.</summary>
    private static (uint Vk, string Name)? ChooseFreeKey(ProfileRuntime runtime)
    {
        foreach (var (vk, scan, name) in StopKeyCandidates)
        {
            bool used = false;
            foreach (var layer in runtime.Layers.Values)
            {
                if (layer.Keys.ContainsKey(scan) || layer.Keys.ContainsKey(scan | 0x100))
                {
                    used = true;
                    break;
                }
            }

            if (!used)
                return (vk, name);
        }

        return null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotKey && wParam.ToInt32() == _hotkeyId)
        {
            _vm.StatusText = "Stopping…";
            _cts?.Cancel();
            handled = true;
        }

        return IntPtr.Zero;
    }
}
