using PadForge.Core.Output;

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine("PadForge — milestone 0: output smoke test");
Console.WriteLine("------------------------------------------");

IVirtualPad pad;
try
{
    pad = new Xbox360Pad();
}
catch (Exception ex)
{
    Console.WriteLine("Could not open the virtual pad. Is the ViGEmBus driver installed?");
    Console.WriteLine("  " + ex.GetType().Name + ": " + ex.Message);
    return 1;
}

using (pad)
{
    pad.Connect();
    Console.WriteLine("Virtual Xbox 360 controller connected.");
    Console.WriteLine("Open 'joy.cpl' (Win+R) or any gamepad tester to watch it move.");
    Console.WriteLine("Animating for ~12 seconds...");

    var clock = System.Diagnostics.Stopwatch.StartNew();
    while (clock.Elapsed.TotalSeconds < 12.0)
    {
        double t = clock.Elapsed.TotalSeconds;

        // Left stick X sweeps left <-> right.
        pad.SetAxis(PadAxis.LeftStickX, (short)(Math.Sin(t * 2.0) * 30000));

        // Right stick Y sweeps up <-> down.
        pad.SetAxis(PadAxis.RightStickY, (short)(Math.Cos(t * 2.0) * 30000));

        // Triggers ramp up and down, out of phase.
        pad.SetAxis(PadAxis.LeftTrigger, (short)((Math.Sin(t) + 1.0) / 2.0 * 255));
        pad.SetAxis(PadAxis.RightTrigger, (short)((Math.Cos(t) + 1.0) / 2.0 * 255));

        // Tap A roughly once a second.
        pad.SetButton(PadButton.A, (t % 1.0) < 0.4);

        pad.Update();
        Thread.Sleep(8);   // ~120 Hz
    }

    // Return everything to neutral before removing the device.
    pad.SetButton(PadButton.A, false);
    pad.SetAxis(PadAxis.LeftStickX, 0);
    pad.SetAxis(PadAxis.RightStickY, 0);
    pad.SetAxis(PadAxis.LeftTrigger, 0);
    pad.SetAxis(PadAxis.RightTrigger, 0);
    pad.Update();

    Console.WriteLine("Disconnecting.");
}

Console.WriteLine("Done.");
return 0;
