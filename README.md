# PadForge

**Use a keyboard and mouse as a virtual gamepad on Windows.**

PadForge is a free, open-source input mapper. It turns keyboard and mouse input
into a virtual Xbox controller, and can load existing reWASD `.rewasd` profiles
as plain text (reWASD itself is not required).

## Download

Get the latest self-contained build from
[Releases](https://github.com/Ahmed-Belgacem/PadForge/releases/latest).
No .NET installation is required.

1. Run `PadForge.exe` (accept the administrator prompt).
2. If PadForge asks for the Interception driver, run `install-interception.exe`
   from [`docs/driver`](docs/driver) as administrator, then reboot.
3. Open a profile and press **Start**.

See [`docs/START-HERE.txt`](docs/START-HERE.txt) for details.

> Windows SmartScreen may warn because the executable is unsigned. Choose
> **More info → Run anyway**.

## Build from source

Requires the .NET 9 SDK:

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1
```

The app is written to
`src/PadForge.App/bin/Release/net9.0-windows/PadForge.exe`.

## License

MIT — see [LICENSE](LICENSE). Third-party components and their licenses are
listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
