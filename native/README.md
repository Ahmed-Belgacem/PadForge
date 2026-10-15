# Vendored native dependencies

## `x64/interception.dll`

The Interception keyboard/mouse filter driver client library —
<https://github.com/oblitum/Interception> — built for 64-bit Windows.

PadForge is 64-bit everywhere (see the repo-root `Directory.Build.props`), so it
must load the **x86-64** build of this DLL. Loading the 32-bit one fails the
first P/Invoke with `0x8007000B` ("an attempt was made to load a program with an
incorrect format").

Provenance: copied from the upstream Interception package's
`library/x64/interception.dll`.

```
md5  fe8b2a022297aa36a3546391221f635a
size 11264 bytes
```

This file is vendored so that a build never depends on a path on one particular
machine. It used to be resolved from a hard-coded
`C:\Users\FSOS\Pictures\AHK-ViGEm-Bus\Lib\interception.dll`, which meant a fresh
checkout could not build a self-contained app.

The runtime loader (`PadForge.Core/Input/InterceptionApi.cs`) still prefers a DLL
sitting next to the executable, then `PADFORGE_INTERCEPTION_DLL`, then this
vendored copy (found by walking up from the output folder to the repo root).

Note: the DLL is only the *client*. The kernel driver itself is installed
separately (`install-interception.exe`) and is a separate, per-machine step.
