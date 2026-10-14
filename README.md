# PadForge

**A free, open-source keyboard + mouse → virtual gamepad mapper for Windows.**

This is the "build our own reWASD" project. It is written from scratch in
**C# / .NET 9** so it can be read, understood and extended — the point is to
learn how this class of software is built, and to end up with a tool that
replaces reWASD for its author's own use.

> The working AutoHotkey version this replaces (`pad_fixed 21.ahk`) is kept
> alongside as a fallback. See `../status.md`.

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

These are the **same building blocks reWASD itself uses** — reWASD is a
.NET/WPF application plus a Windows service plus ViGEmBus plus a filter driver:

| Concern | reWASD uses | PadForge uses |
|---|---|---|
| Virtual gamepad | ViGEmBus class | **ViGEmBus** + `Nefarius.ViGEm.Client` |
| Input capture / hiding | its own filter driver | **Interception** (`keyboard.sys` / `mouse.sys`) |
| App platform | .NET + WPF (Prism) | **.NET 9**, WPF planned |

## Layout

```
PadForge/
├─ PadForge.sln
└─ src/
   ├─ PadForge.Core/        the engine (no UI)
   │  ├─ Input/             keyboard + mouse through the Interception driver
   │  │  ├─ InterceptionApi.cs      P/Invoke over interception.dll
   │  │  ├─ InterceptionInput.cs    read, and swallow, key/mouse events
   │  │  └─ InputEvent.cs           one raw event + scan-code names
   │  ├─ Engine/            the remapper
   │  │  ├─ ResponseCurve.cs        stick curve, from the config's own points
   │  │  ├─ MouseStickConverter.cs  mouse -> right stick
   │  │  ├─ Bindings.cs             PadBinding / ProfileLayer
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

### The stop hotkey

While the engine runs, the mouse belongs to it, so the **Stop** button cannot be
clicked. PadForge registers a Windows hotkey on the first key that *no layer* in the
profile maps — normally **F9**, then F10, F11, F12, F8 — and shows it in the footer.
It works because the engine only swallows what the active layer knows about, so an
unmapped key always reaches Windows and the hotkey fires.

The profile's own "off" layer still works as well: in the reference config, hold `0`.

If the app ever exits unexpectedly it writes `padforge-crash.log` next to the exe.

## Build & run

The .NET SDK is installed user-local at `C:\Users\FSOS\.dotnet` (no admin needed).

```powershell
# build everything
C:\Users\FSOS\.dotnet\dotnet.exe build .\PadForge.sln -c Release

# run the output smoke test (creates a virtual pad for ~12 seconds)
C:\Users\FSOS\.dotnet\dotnet.exe run --project .\src\PadForge.Cli -c Release
```

Open **joy.cpl** (Win+R → `joy.cpl`) or any gamepad tester while it runs.

The build produces three things: `PadForge.Core` (the engine), `PadForge.Cli`
(the console harness) and `PadForge.exe` (the GUI). The native Interception DLL is
copied next to the app on build, so the GUI is self-contained; override its source
with `-p:InterceptionSource=<path>`, or set `PADFORGE_INTERCEPTION_DLL` at run time.

## Roadmap

- [x] **M0** — virtual Xbox 360 pad via ViGEmBus (verified end-to-end)
- [x] **M0b** — `.rewasd` importer: load any reWASD profile, including ones other people share (verified on 4 configs)
- [x] **M1** — input capture: read keyboard + mouse with Interception (P/Invoke), and hide them from Windows and the game
- [x] **M2** — profile runtime: layers (`condition.shiftId`), masks, per-layer bindings, per-layer mouse-stick settings
- [x] **M3** — `run`: drive the pad from the imported profile (mouse→right stick, keys→buttons, mapped inputs swallowed)
- [x] **M4** — WPF GUI: pick a profile, Start/Stop, live layer + stick + traffic readout, no CLI needed
- [ ] **M5** — run as a Windows service, per-game profile switching, DualShock/DualSense output

## Ground rules

- We read reWASD's own files, config and install metadata on this machine (our
  machine, our data). We do **not** decompile or copy its binaries.
- Tuning comes from **the reWASD config's declared parameters**, not from
  hand-tuned constants.
