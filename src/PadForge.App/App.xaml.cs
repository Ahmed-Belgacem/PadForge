using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace PadForge.App;

public partial class App : Application
{
    /// <summary>A .rewasd path passed on the command line, if any.</summary>
    public static string? StartProfile { get; private set; }

    /// <summary>Where an unexpected error is written, next to the executable.</summary>
    public static string CrashLogPath { get; } =
        Path.Combine(AppContext.BaseDirectory, "padforge-crash.log");

    public App()
    {
        // A GUI app that dies silently is impossible to diagnose. Write the
        // exception somewhere the user can find it, say so, and exit.
        DispatcherUnhandledException += OnUnhandled;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length > 0 && File.Exists(e.Args[0]))
            StartProfile = e.Args[0];

        base.OnStartup(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            File.WriteAllText(CrashLogPath,
                DateTimeOffset.Now.ToString("u") + Environment.NewLine +
                e.Exception);
        }
        catch
        {
            // If we cannot even write the log there is nothing left to try.
        }

        MessageBox.Show(
            "PadForge hit an unexpected error and has to close.\n\n" +
            e.Exception.Message +
            "\n\nThe full details were written to:\n" + CrashLogPath,
            "PadForge",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        e.Handled = true;
        Shutdown(1);
    }
}
