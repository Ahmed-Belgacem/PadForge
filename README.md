# PadForge

**A free, open-source keyboard + mouse → virtual gamepad mapper for Windows.**

This is the "build our own reWASD" project. It is written from scratch in
**C# / .NET 9** so it can be read, understood and extended — the point is to
learn how this class of software is built, and to end up with a tool that
replaces reWASD for its author's own use.

## Download

Prebuilt, self-contained Windows binaries are attached to the
[latest release](https://github.com/Ahmed-Belgacem/PadForge/releases/latest).
No .NET install is required.

1. Download `PadForge.exe` from the release.
2. Run it (Windows will ask for administrator rights — that is expected).
3. If PadForge reports the Interception driver is missing, run
   `install-interception.exe` from `docs/driver/` as administrator, then reboot.

See [`docs/START-HERE.txt`](docs/START-HERE.txt) for the full first-run guide.

## Build from source

Requires the .NET 9 SDK. From the repository root:

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1
```

The GUI is produced at `src/PadForge.App/bin/Release/net9.0-windows/PadForge.exe`.
`tools/build.ps1` also verifies every binary is x64, which the Interception
DLL requires.

## Scope

PadForge is a general **keyboard/mouse → controller remapper**. It is *not* an
anti-cheat evasion tool: it does not — and will not — try to make its virtual pad
pass as genuine hardware to a game's anti-cheat, or to obtain controller aim assist
in a game that reserves it for controllers. Games that simply accept a standard
virtual pad (the large majority) are the target.

## How it is meant to work (the shape of it)

```
  keyboard + mouse                    mapping engine                      game
         │                                   │                             │
   ┌─────▼─────────┐   key/button events  ┌───▼───────────────┐   ┌─────────▼────────┐
   │  INPUT layer  │ ──────────────────▶ │  layers, shifts,  │   │  virtual Xbox    │
   │  Interception │                     │  tap/hold/toggle  │──▶│  360 controller  │
   │  (raw, and it │                     │  activators,      │   │  via ViGEmBus    │
   │  can hide the │ ◀─── we never ───── │  stick curves     │   │  (XnaComposite)  │
   │  real device) │      pass it through └───────────────────┘   └──────────────────┘
   └───────────────┘
```

These are the **same class of building blocks reWASD uses** — reWASD is a
.NET/WPF application plus a Windows service plus a filter driver, and (for its
strongest "looks like real hardware" mode) a GIMX-class USB adapter:

| Concern | reWASD uses | PadForge uses |
|---|---|---|
| Virtual gamepad | its own signed kernel driver (`wjl19drv`); optionally a GIMX-style USB adapter that streams raw USB descriptors | **ViGEmBus** + `Nefarius.ViGEm.Client` |
| Input capture / hiding | its own filter driver | **Interception** (`keyboard.sys` / `mouse.sys`) |
| App platform | .NET + WPF (Prism) | **.NET 9**, WPF |

The virtual-gamepad row is the one that matters, and it is a real difference rather
than a detail: ViGEmBus is a root-enumerated software bus that Windows names
`Virtual Gamepad Emulation Bus`, so anything inspecting devices can tell that it is
not physical hardware. See `../status.md` §39 for what that implies, and why this
project does not try to hide it.

## Layout

```
PadForge/
├─ PadForge.sln
└─ src/
   ├─ PadForge.Core/        the engine (no UI)
   │  ├─ Input/             keyboard + mouse through the Interception driver
   │  │  ├─ InterceptionApi.cs      P/Invoke over interception.dll
   │  │  ├─ InterceptionInput.cs    read, and swallow, key/mouse events
   │  │  ├─ InterceptionInjector.cs inject synthetic hardware mouse motion
   │  │  ├─ XInputReader.cs         read a pad reWASD is presenting
   │  │  └─ InputEvent.cs           one raw event + scan-code names
   │  ├─ Identify/
   │  │  └─ MouseStickProbe.cs      measure reWASD's mouse->stick curve
   │  ├─ Engine/            the remapper
   │  │  ├─ ResponseCurve.cs        stick curve, from the config's own points
   │  │  ├─ MouseStickConverter.cs  mouse -> right stick
   │  │  ├─ Bindings.cs             PadBinding / ProfileLayer
   │  │  ├─ PadSnapshot.cs          a copy of the pad state, for a UI
   │  │  ├─ ProfileRuntime.cs       a .rewasd resolved into layers
   │  │  └─ RemapEngine.cs          the run loop
   │  ├─ Output/
   │  │  ├─ PadTypes.cs     PadButton / PadAxis — controller-agnostic names
   │  │  ├─ IVirtualPad.cs  the output interface
   │  │  └─ Xbox360Pad.cs   ViGEmBus implementation      ← done, verified
   │  └─ Rewasd/
   │     ├─ RewasdProfile.cs        model of a .rewasd file
   │     └─ RewasdProfileLoader.cs  JSON reader            ← done, verified
   ├─ PadForge.Cli/         console harness for testing the core
   └─ PadForge.App/         WPF GUI (PadForge.exe)        ← done
```

## Importing reWASD configs

`.rewasd` files are **plain JSON**, so PadForge can load any config — including
ones other people share — with no conversion:

```powershell
C:\Users\FSOS\.dotnet\dotnet.exe run --project .\src\PadForge.Cli -c Release -- import "C:\path\to\profile.rewasd"
```

It prints the shifts (layers), masks, mappings, and the mouse→stick tuning
(scale factors, smoothing, noise filter, response curve) per layer.

To see **what the config asks for and what PadForge does with it** — including
anything it deliberately does not re-apply, and why:

```powershell
C:\Users\FSOS\.dotnet\dotnet.exe run --project .\src\PadForge.Cli -c Release -- audit "C:\path\to\profile.rewasd"
```

## Running a profile

```powershell
# show how a profile resolves into layers; touches no input at all
C:\Users\FSOS\.dotnet\dotnet.exe run --project .\src\PadForge.Cli -c Release -- run "C:\path\to\profile.rewasd" --dry-run

# run it for real
C:\Users\FSOS\.dotnet\dotnet.exe run --project .\src\PadForge.Cli -c Release -- run "C:\path\to\profile.rewasd"
```

While running, keys and the mouse that the **active layer** maps are swallowed by the
driver, so neither Windows nor the game ever sees them; everything else is passed
straight through. A layer whose only bindings are "jump" rules (reWASD's *off* layer)
is treated as passthrough, which is how the real mouse and keyboard come back.

| flag | meaning |
|---|---|
| `--dry-run` | print the resolved layers and exit |
| `--no-hide-mouse` | leave the real mouse alone (it then does not feed the stick either) |
| `--trace <file>` | write one line a second, plus every layer change, to a file |
| `<seconds>` | stop automatically after N seconds |

Stop with **Ctrl+C**, which hands all input back to Windows.

## The window (`PadForge.exe`)

The GUI is the normal way to run it — no command line needed.

```powershell
.\src\PadForge.App\bin\Release\net9.0-windows\PadForge.exe
# or hand it a profile to open straight away:
.\src\PadForge.App\bin\Release\net9.0-windows\PadForge.exe "C:\path\to\profile.rewasd"
```

Press **Open a profile…**, pick a `.rewasd`, then **Start**. Nothing touches your
input until you press Start.

In the window, colour is a status, not decoration:

- **amber** — the engine is holding this input (it never reaches Windows or the game)
- **teal** — this passed straight through

What is on screen:

- **Two stick scopes.** A grid and a phosphor dot per stick. The left one is fed by
  the WASD cluster, the right one by the mouse. This is the quickest way to judge
  whether the mouse→stick transfer feels right, without a game running.
- **Layer list.** Every layer in the profile, with the live one lit. A layer is teal
  when it is passthrough (nothing remapped) — that is the config's own "off" layer.
- **Pad buttons.** Lit while the engine is pressing them; faint when the profile
  never uses them.
- **Traffic.** Events in, how many the engine held, what share that is, and the rate.
- **Trace file: on/off.** Turn it on before Start and PadForge writes a trace to
  `%LOCALAPPDATA%\PadForge\trace-<timestamp>.txt`: one line a second with the active
  layer, the event counters and both stick values, plus a line every time the layer
  changes. The file opens with what the profile resolved to, so a run can be read
  back without the config next to it.

### Turning it off

Press the key the profile uses to switch remapping off — **`0`** (or **Home**) in the
reference config — and the engine hands everything back: the real mouse and keyboard
work normally and the pad goes neutral. Press it again to turn remapping back on.
The window reads that key out of the profile and shows it under the layer list.

That is a **toggle**, not a hold. reWASD records the off key as "hold to turn off"
plus a "jump back" rule inside the off layer; as a toggle the second press is what
brings remapping back, which is what the key effectively does in reWASD and what the
old AutoHotkey build did.

### Start / stop hotkey

While the engine runs, the mouse belongs to it, so the **Stop** button cannot be
clicked. PadForge registers a Windows hotkey on the first key that *no layer* in the
profile maps — normally **F9**, then F10, F11, F12, F8 — and shows it in the footer.

It is registered as soon as a profile loads, so it is a **start/stop toggle**: one
press starts remapping, the next press stops it. It works while running because the
engine only swallows what the active layer knows about, so an unmapped key always
reaches Windows and the hotkey fires.

The profile's own off key still works as well: in the reference config, `0` (or Home).

### Sensitivity trim

The mouse→stick gain (`scaleFactorX` / `scaleFactorY`) comes from the profile, but the
*feel* also depends on how the engine turns that number into stick travel. Under
**Stick sensitivity** the active layer's gain can be nudged **live** — `-` and `+`
step by 0.05, `Reset` returns to 1.00× — and the readout shows the effective scale, for
example `scaleX 400 → 480`. It is a multiplier on the config's own numbers: **1.00× is
exactly what the `.rewasd` file says**. The value is remembered per profile and layer
in `%LOCALAPPDATA%\PadForge\overrides.json`, so the original file is never rewritten.

If the app ever exits unexpectedly it writes `padforge-crash.log` next to the exe.

## How faithfully does it follow a config?

The rule is: **the `.rewasd` file is the settings.** There is no second PadForge
config; importing a profile means behaving like reWASD does with that profile. Where
the two can differ, `audit` says so out loud instead of quietly doing nothing.

What the reference config (`!vortex1M-BO7 & WZ`) exercised, and what was done:

| In the config | What PadForge does |
|---|---|
| 4 shifts, mappings tagged `condition.shiftId` | one layer per shift; the base layer's jump bindings decide which is active |
| shifts inherit the base layer, minus `unheritableMasks` | inherited the same way, with the shift's own mappings overriding. This is what keeps the ADS layer swallowing the one mask it does not redefine |
| "hold to enter" activators (`RMB` → ADS, `X2` → para) | hold, as written |
| the off layer (`0` / Home) | toggle, see above |
| multiple targets from one input (`X` → LB + RB) | both, from one press |
| `RightStickDown value:1966 absolute:false` on LMB in ADS | a recoil pull-down added on top of the mouse, at 1966 of 32767 |
| per-shift mouse→stick settings that leave fields out (para sets `scaleFactorX` and not `scaleFactorY`) | the missing fields inherit the base layer's, so para keeps 700 |
| `ButtonId 47..50` fed by `MouseStickUp/Down/Left/Right` masks | not re-applied: that is reWASD's own mouse wiring, and PadForge's converter already drives the right stick |

The one thing that is a **model rather than a port** is the mouse-count → stick
deflection step. reWASD does not publish its transfer function, so PadForge builds
one out of the config's own numbers (scale factors, smoothing, noise filter, response
curve) — see `MouseStickConverter`. If the feel is off, that is the part to calibrate,
and the way to calibrate it is to **measure reWASD itself** rather than guess (below).

## Measuring reWASD's own mouse→stick curve

The transfer function is the only part of the feel that is not written down in the
config, so PadForge measures it: feed the machine a known mouse motion, read what
reWASD writes to its virtual pad, and fit the curve from the numbers.

The harness is deliberately **out of process and black-box**. It drives reWASD's
already-installed, already-signed stack; it does not read or modify reWASD's binaries.

| Piece | What it does |
|---|---|
| `Core/Input/InterceptionInjector.cs` | injects mouse motion **through the driver**, so reWASD's filter sees it as real hardware (not `SendInput`) |
| `Core/Input/XInputReader.cs` | reads the pad reWASD is presenting (`XInputGetStateEx`, ordinal 100) |
| `Core/Identify/MouseStickProbe.cs` | runs the known motions, pairs them with the observed sticks, writes the CSV + summary |

```powershell
# sanity check: print every XInput slot's sticks/triggers, live
C:\Users\FSOS\.dotnet\dotnet.exe run --project .\src\PadForge.Cli -c Release -- measure --watch

# capture the curve (reWASD running with the profile applied and remapping ON,
# PadForge itself NOT running)
C:\Users\FSOS\.dotnet\dotnet.exe run --project .\src\PadForge.Cli -c Release -- measure `
    --profile "C:\path\to\profile.rewasd" `
    --out "$env:LOCALAPPDATA\PadForge\rewasd-mouse-stick.csv"
```

The `measure` command needs both sides: reWASD applying the profile, and nothing of
ours touching the mouse. `--x-only` drives a single axis, `--speed` sets counts/second,
`--slot` picks an XInput slot, and `--hold` waits before it starts so there is time to
focus the game window.

## Build & run

The easiest path is the build script, which builds both projects and then *proves*
the result is 64-bit (a 32-bit build dies on the first P/Invoke into
`interception.dll` with `0x8007000B`, and dies quietly):

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1
```

It locates a .NET SDK itself rather than assuming an install path. To build by hand:

```powershell
# build everything (any SDK that can target net9.0 works)
dotnet build .\PadForge.sln -c Release

# run the output smoke test (creates a virtual pad for ~12 seconds)
dotnet run --project .\src\PadForge.Cli -c Release
```

Open **joy.cpl** (Win+R → `joy.cpl`) or any gamepad tester while it runs.

The build produces three things: `PadForge.Core` (the engine), `PadForge.Cli`
(the console harness) and `PadForge.exe` (the GUI). The native Interception DLL is
**vendored** in this repo at `native\x64\interception.dll` (see `native/README.md`)
and is copied next to both the GUI and the CLI, so no build depends on a path on one
particular machine; override the source with `-p:InterceptionSource=<path>`, or set
`PADFORGE_INTERCEPTION_DLL` at run time. Only the *client* DLL is vendored — the
kernel driver is still a per-machine install (`install-interception.exe`).

## Roadmap

- [x] **M0** — virtual Xbox 360 pad via ViGEmBus (verified end-to-end)
- [x] **M0b** — `.rewasd` importer: load any reWASD profile, including ones other people share (verified on 4 configs)
- [x] **M1** — input capture: read keyboard + mouse with Interception (P/Invoke), and hide them from Windows and the game
- [x] **M2** — profile runtime: layers (`condition.shiftId`), masks, per-layer bindings, per-layer mouse-stick settings
- [x] **M3** — `run`: drive the pad from the imported profile (mouse→right stick, keys→buttons, mapped inputs swallowed)
- [x] **M4** — WPF GUI: pick a profile, Start/Stop, live layer + stick + traffic readout, no CLI needed
- [x] **M4b** — config fidelity: layer inheritance (`unheritableMasks`), the off key as a toggle, additive stick bias (recoil), stick-setting inheritance, and `audit` to prove what is honoured
- [x] **M4c** — feel: fix mouse-button parsing (the LT/para layers), fix multi-target masks, add live per-layer sensitivity trim, make the stop hotkey a start/stop toggle, and add the reWASD measurement harness (`measure` / `identify`)
- [ ] **M5** — run as a Windows service, per-game profile switching, DualShock/DualSense output

## Ground rules

- We read reWASD's own files, config and install metadata on this machine (our
  machine, our data). We do **not** decompile or copy its binaries.
- Tuning comes from **the reWASD config's declared parameters**, not from
  hand-tuned constants.

## License

PadForge is released under the [MIT License](LICENSE).

It bundles or depends on third-party components with their own licenses:
Interception (LGPL-3.0), Nefarius.ViGEm.Client (MIT), ViGEmBus (BSD-3-Clause)
and the .NET runtime (MIT). See [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)
for the full texts and source links.
