using PadForge.Core.Output;

namespace PadForge.Core.Engine;

/// <summary>
/// The "extra bindings" text: one <c>Key=Target</c> per comma, applied on top of the
/// profile. It exists for keys the config never mentions.
///
/// The reference config maps <c>F</c> to the pad's X but not <c>R</c>, so in reWASD
/// R is not "unmapped" — it is simply not a mapping at all, which means it reaches
/// the game as a real keyboard event (in Warzone: reload still works, but any key
/// the game sees in the middle of a controller session is one more thing that can
/// drop aim assist). Giving R a pad target fixes both halves at once: the engine now
/// hides R (<c>ShouldSwallow</c> hides anything in <c>layer.Keys</c>) and the pad
/// presses X, so reload works through the controller instead.
///
/// Targets are <see cref="PadButton"/> names (<c>X</c>, <c>Y</c>, <c>A</c>, <c>B</c>,
/// <c>LeftShoulder</c>, <c>LeftThumb</c>, <c>DpadUp</c>, ...) plus <c>LT</c> and
/// <c>RT</c> for the triggers. Keys are the <c>ScanCode</c> names (<c>R</c>, <c>F5</c>,
/// <c>E0+Home</c>, <c>SC04B</c>).
/// </summary>
public static class ExtraBindings
{
    public sealed record Result(int Applied, IReadOnlyList<string> Errors);

    public static Result Apply(ProfileRuntime runtime, string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
            return new Result(0, Array.Empty<string>());

        int applied = 0;
        var errors = new List<string>();

        foreach (var raw in spec.Split(',', ';', '\n'))
        {
            string entry = raw.Trim();
            if (entry.Length == 0)
                continue;

            int eq = entry.IndexOf('=');
            if (eq <= 0 || eq == entry.Length - 1)
            {
                errors.Add($"\"{entry}\": expected Key=Target");
                continue;
            }

            string left = entry[..eq].Trim();
            string right = entry[(eq + 1)..].Trim();

            if (!TryTarget(right, out var binding))
            {
                errors.Add($"{right}: unknown pad target");
                continue;
            }

            int key = ProfileRuntime.KeyByName(left);
            if (key < 0)
            {
                errors.Add($"{left}: unknown key");
                continue;
            }

            runtime.AddExtraKeyBinding(key, binding!);
            applied++;
        }

        return new Result(applied, errors);
    }

    private static bool TryTarget(string text, out PadBinding? binding)
    {
        binding = null;

        switch (text.ToUpperInvariant())
        {
            case "LT":
                binding = PadBinding.Trig(PadAxis.LeftTrigger);
                return true;
            case "RT":
                binding = PadBinding.Trig(PadAxis.RightTrigger);
                return true;
        }

        if (Enum.TryParse<PadButton>(text, ignoreCase: true, out var button))
        {
            binding = PadBinding.Btn(button);
            return true;
        }

        return false;
    }
}
