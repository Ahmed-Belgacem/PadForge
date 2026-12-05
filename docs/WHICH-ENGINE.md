# Which PadForge engine should I use?

**Short answer: `PadForge-reWASD`.** It works as-is, with Secure Boot on.

## The constraint

This machine has **Secure Boot ON**, and it must stay on — most modern games and
their anti-cheat (Vanguard, Faceit, EA, etc.) require it. Secure Boot cannot be
turned off.

## The consequence

There are two ways to present a controller, and only one of them works here:

| | `PadForge-reWASD` (HIDMaestro) | `PadForge-Bus` (kernel driver) |
|---|---|---|
| Where it runs | user mode (UMDF2) | kernel mode (KMDF + VHF) |
| Works with Secure Boot on | **yes** | **no** |
| Needs test-signing | no | yes — and Secure Boot locks it |
| Needs an EV cert + Microsoft attestation | no | **yes** (~$250–500/yr + identity validation) |
| Status | installed and running | builds clean, cannot load |

A kernel driver is only loadable when its signature chains to Microsoft. There is
**no free way** to get that: attestation signing requires an EV certificate, and
Azure Trusted Signing explicitly cannot be used for driver attestation. The only
other route — loading unsigned kernel code via a vulnerable signed driver — is
what anti-cheat detects and bans.

So the kernel track is dormant. Details: `PadForge-Bus/README.md`.

## "But reWASD works with Secure Boot on — why can't we?"

Because reWASD buys the one thing we cannot get for free: a **Microsoft
signature**.

reWASD is the *same technology* we built. Its kernel driver (`r1710map.sys`,
from Disc Soft) creates a virtual controller and hides the physical one — exactly
what `PadForge-Bus` does. What it also has is a driver binary **countersigned by
Microsoft** under the Windows Hardware Compatibility Program. You can see what
that looks like on this very machine — `ViGEmBus.sys`:

```
Status : Valid
Signer : CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation
Issuer : CN=Microsoft Windows Third Party Component CA 2014, O=Microsoft Corporation
```

**That Microsoft countersignature — and only that — is what lets a kernel driver
load while Secure Boot is on.** It is not a technical trick. It is an
identity-verified, paid stamp that only Microsoft issues.

Every free route is closed:

| Route | Why it fails here |
|---|---|
| Self-signed cert + **test-signing** | Secure Boot **locks** the `testsigning` setting; it cannot be turned on. |
| **Cross-signed** CA cert (the old hobbyist loophole) | Microsoft closed it: *"Starting in April 2026, the Windows Driver Policy no longer trusts cross-signed certificate authorities (CAs) by default for kernel mode driver signing."* |
| **Custom kernel signers** (trust your own driver without Microsoft) | Not available on **Windows Home** — Microsoft's doc says "all editions of Windows except Home", and this PC is Home. It also needs a **clean install** and requires you to own the Secure Boot **Platform Key**, which itself means disabling Secure Boot. Out on three counts. |
| **EV cert + Hardware Dev Center attestation** | Works — this is the only legitimate route. Costs ~$250–500/yr plus identity/business validation, and requires enrolling in the Windows Hardware Developer Program. |
| Load unsigned code through a vulnerable signed driver ("BYOVD") | This is precisely what anti-cheat that demands Secure Boot is built to detect. Ban risk. No. |

So **the code is finished, the stamp is not.** We built the reWASD-equivalent
driver; it compiles clean and passes Inf2Cat signability. The missing piece is
money and an identity check, not engineering. If you ever buy an EV code-signing
certificate and enroll in the Windows Hardware Developer Program, `PadForge-Bus`
can be submitted for **attestation signing** (no HLK testing needed) and will
then load with Secure Boot on — exactly like reWASD.

Worth knowing: **reWASD is itself backing away from its kernel driver.** Because
of this same crackdown, reWASD 9.2 reworked "Compatibility Mode" and their own
forum now tells users they can "just switch the driver off" when a game refuses
to launch. The kernel driver is becoming optional even for them.

## What is already on this machine

* **HIDMaestro** (`hidmaestro.inf` + `hidmaestro_xusb.inf`), signed by
  `HIDMaestroTestCert` v1.12, installed in the DriverStore.
  * `HIDMaestro.dll` — UMDF2 minidriver under `mshidumdf.sys` (HID path).
  * `HMXInput.dll` — UMDF2 function driver providing the **XUSB** interface, so
    `xinput1_4.dll` sees it as a genuine XInput controller.
  * Devices are created at runtime through the **Software Device API**
    (`SwDeviceCreate`), with real hardware IDs such as
    `root\VID_045E&PID_028E&XI_00` — that is the "genuine identity".
  * 340 device profiles (Sony, Microsoft, Nintendo, Valve, ...): byte-exact
    VID/PID, product strings, report descriptor and reported bus type.
  * No kernel driver, no EV certificate, no test-signing, no reboot.
* **ViGEmBus** — `C:\WINDOWS\system32\drivers\ViGEmBus.sys`, service **Running**,
  Microsoft-signed. PadForge keeps it only as an Xbox 360 fallback. It presents a
  *generic* virtual identity (not a real controller) and is retired (EOL 2023).

## Running it

```powershell
cd PadForge-reWASD
powershell -ExecutionPolicy Bypass -File tools\run-padforge.ps1 -Build   # GUI
powershell -ExecutionPolicy Bypass -File tools\test-output.ps1 -Pad dualsense   # CLI smoke test
```

Both re-launch themselves elevated (HIDMaestro installs its driver on first run,
and PadForge's manifest is `requireAdministrator`).

Pick the device in the app's controller picker, or `--pad <type>` on the CLI:
`xbox360`, `xboxone`, `xboxseries`, `dualshock4`, `dualsense`, `switchpro`, …

Tick **"Hide a real controller"** (or `--hide-pad` / `PadForge.Cli grabpad`) to
hold the physical pad's HID collection so games see only PadForge's.

## Caveats (unchanged, and deliberate)

* This is **not an anti-cheat bypass.** It gives games a genuine controller
  *identity*. Kernel-level anti-cheat can still detect a virtual device, and
  should not be fought.
* An Xbox pad driven through **XInput** is not hidden by holding its HID handle;
  HID-native pads (DualSense, DualShock, Switch Pro) are.
