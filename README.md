# PadForge

**A free, open-source keyboard + mouse → virtual gamepad mapper for Windows.**

This is the "build our own reWASD" project. It is written from scratch in
**C# / .NET 9** so it can be read, understood and extended — the point is to
learn how this class of software is built, and to end up with a tool that
replaces reWASD for its author's own use.

> The working AutoHotkey version this replaces (`pad_fixed 20.ahk`) is kept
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
   │  ├─ Output/
   │  │  ├─ PadTypes.cs     PadButton / PadAxis — controller-agnostic names
   │  │  ├─ IVirtualPad.cs  the output interface
   │  │  └─ Xbox360Pad.cs   ViGEmBus implementation      ← done, verified
   │  └─ Rewasd/
   │     ├─ RewasdProfile.cs        model of a .rewasd file
   │     └─ RewasdProfileLoader.cs  JSON reader            ← done, verified
   ├─ PadForge.Cli/         console harness for testing the core
   └─ PadForge.App/         (planned) WPF GUI
```

## Importing reWASD configs

`.rewasd` files are **plain JSON**, so PadForge can load any config — including
ones other people share — with no conversion:

```powershell
C:\Users\FSOS\.dotnet\dotnet.exe run --project .\src\PadForge.Cli -c Release -- import "C:\path\to\profile.rewasd"
```

It prints the shifts (layers), masks, mappings, and the mouse→stick tuning
(scale factors, smoothing, noise filter, response curve) per layer.


## Build & run

The .NET SDK is installed user-local at `C:\Users\FSOS\.dotnet` (no admin needed).

```powershell
# build everything
C:\Users\FSOS\.dotnet\dotnet.exe build .\PadForge.sln -c Release

# run the output smoke test (creates a virtual pad for ~12 seconds)
C:\Users\FSOS\.dotnet\dotnet.exe run --project .\src\PadForge.Cli -c Release
```

Open **joy.cpl** (Win+R → `joy.cpl`) or any gamepad tester while it runs.

## Roadmap

- [x] **M0** — virtual Xbox 360 pad via ViGEmBus (verified end-to-end)
- [x] **M0b** — `.rewasd` importer: load any reWASD profile, including ones other people share (verified on 4 configs)
- [ ] **M1** — input capture: read keyboard + mouse with Interception (P/Invoke), and hide the real mouse
- [ ] **M2** — mapping engine: devices, masks, activators (tap/hold/toggle/double), shift layers
- [ ] **M3** — run a loaded profile (drive the pad from the imported mappings + mouse-stick model)
- [ ] **M4** — WPF GUI: profile list, mapping editor, live pad tester
- [ ] **M5** — run as a Windows service, hide devices, per-game profile switching

## Ground rules

- We read reWASD's own files, config and install metadata on this machine (our
  machine, our data). We do **not** decompile or copy its binaries.
- Tuning comes from **the reWASD config's declared parameters**, not from
  hand-tuned constants.
