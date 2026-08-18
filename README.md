# Nepionic_Magician

A Visual Studio VSIX extension that runs inside TwinCAT XAE and exposes a loopback-only REST API (`/api/v1/*`) over the TwinCAT Automation Interface (TCAI) + ADS, so TwinCAT projects can be driven programmatically (e.g. from Claude Code) alongside normal interactive use.

For the full REST route reference and TCAI-specific gotchas, see the companion skill file: `.claude/skills/nepionic-magician/SKILL.md`.

## Prerequisites

- Visual Studio 2022 (17.x, any SKU) **or** Beckhoff TwinCAT XAE Shell (TcXaeShell) installed.
- .NET Framework 4.8.1 targeting pack (installed with the "individual component" of the same name in the VS Installer, if not already present).
- TwinCAT XAE installed on the build machine — building requires `TCatSysManagerLib`'s COM interop to resolve, which comes from a real TwinCAT XAE installation, not just the NuGet packages.
- MSBuild from a VS2022 installation (used directly below, not through `devenv`).

## Part A — Build and run in the Visual Studio Experimental (Exp) hive

This is the fast inner loop for development: a Debug build auto-deploys into VS's isolated "Exp" hive as part of the standard VSSDK `Deploy` target, so there's no separate install step.

**1. Build (Debug):**

```powershell
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" `
  "<repo>\Nepionic_Magician\Nepionic_Magician.csproj" `
  /p:Configuration=Debug /t:Rebuild /nologo /v:minimal
```

This both builds `bin\Debug\Nepionic_Magician.dll` and deploys the package into the Exp hive (registers the `.pkgdef`, copies the assembly and its dependencies into `%LOCALAPPDATA%\Microsoft\VisualStudio\<version>_<instance>Exp\Extensions\...`).

**2. Launch:**

```powershell
& "C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\IDE\devenv.exe" /rootsuffix Exp [<path-to-.sln>]
```

The `.sln` argument is optional — the package auto-loads with or without a solution open (`[ProvideAutoLoad(NoSolution)]` and `[ProvideAutoLoad(SolutionExists)]` are both registered). Omit it to test project/solution creation from scratch via the REST API.

Equivalently, press **F5** from the `Nepionic_Magician` project in a normal (non-Exp) VS instance — the `.csproj`'s debug launch profile already runs the exact command above.

**3. Verify it's running:**

```powershell
Invoke-RestMethod http://127.0.0.1:19229/api/v1/solution -TimeoutSec 2
```

The port preference is `0x4B1D` (19229), auto-incrementing up to 20 times if that port is taken (e.g. by another Exp instance already running) — check the next few ports if this one doesn't respond. You can also check VS's **Output window → "Nepionic_Magician" pane** (or the ActivityLog), where the package logs `Nepionic_Magician: REST API listening on http://127.0.0.1:{port}/` on load.

## Part B — Build and install into TcXaeShell

This installs the extension into Beckhoff's standalone TwinCAT XAE Shell (`TcXaeShell.exe`), rather than debugging inside full Visual Studio.

**1. Build (Release):**

```powershell
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" `
  "<repo>\Nepionic_Magician\Nepionic_Magician.csproj" `
  /p:Configuration=Release /t:Rebuild /nologo /v:minimal
```

Produces `Nepionic_Magician\bin\Release\Nepionic_Magician.vsix` (confirmed output path/filename).

**2. Install:**

```powershell
& "C:\Program Files\Beckhoff\TcXaeShell\Common7\IDE\VSIXInstaller.exe" "<repo>\Nepionic_Magician\bin\Release\Nepionic_Magician.vsix"
```

This is the officially correct command — the extension's `source.extension.vsixmanifest` already declares `InstallationTarget Id="Microsoft.VisualStudio.Community" Version="[17.0,18.0)"`, which matches what Beckhoff's own `TcXaeShell.Init` extension declares for itself, so **no manifest changes are needed** for TcXaeShell compatibility.

> **Known issue observed on this machine**: TcXaeShell's bundled `VSIXInstaller.exe` (v17.10.2191.22200) crashed reliably with `The type initializer for 'PerTypeValues\`1' threw an exception`, both with `/quiet` and interactively — confirmed via Windows Event Log as a genuine unhandled CLR exception (`0xe0434352`) inside that specific binary, not something caused by this package. `VsRegEdit.exe` (the lower-level tool VS itself uses to merge a `.pkgdef` into a hive) also failed to start ("Unable to start detouring") against this same TcXaeShell install. Both point to a problem with this particular TcXaeShell installation rather than anything in this repo. If you hit the same crash: try repairing/reinstalling the TwinCAT XAE Shell component via the TwinCAT setup, or install on a machine/instance where `VSIXInstaller.exe` isn't broken. Note that TcXaeShell has its **own separate hive** (`%LOCALAPPDATA%\Beckhoff\TcXaeShell\17.0_IsoShell` and the matching `%APPDATA%` folder) — it does *not* share a hive with a full Visual Studio 2022 Community install on the same machine, even though both register under the same `Microsoft.VisualStudio.Community` product id for VSIX-compatibility purposes. Manually copying the extracted `.vsix` contents into that `Extensions` folder is not sufficient on its own — TcXaeShell tracks installed extensions in its own extension-manager state, which only `VSIXInstaller.exe` (or a real pkgdef merge) can update; deleting `ComponentModelCache` to force a rescan does not pick it up.

**3. Launch:**

```powershell
& "C:\Program Files\Beckhoff\TcXaeShell\Common7\IDE\TcXaeShell.exe"
```

No `/rootsuffix` needed for a normal install — this runs against TcXaeShell's regular (non-experimental) hive.

**4. Verify it's running:** same as Part A — poll `http://127.0.0.1:19229/api/v1/solution` and/or check the Output window's "Nepionic_Magician" pane.

**5. Uninstall** (identity from the manifest):

```powershell
& "C:\Program Files\Beckhoff\TcXaeShell\Common7\IDE\VSIXInstaller.exe" /uninstall:Nepionic_Magician.44b4e01e-1ff4-4a84-8434-fa8a656ef62a
```

## Troubleshooting

- **A "SetSite failed for package [NepionicMagicianPackage]" entry appears in the VS log on every TwinCAT XAE launch.** This is a harmless, routine double package-load that's a known TwinCAT-XAE-specific VS quirk (mitigated internally by a process-wide singleton guard). It doesn't indicate anything is actually broken — check that the REST server responds instead.
- **`FileNotFoundException` for `Nepionic_Magician` at load, even though the DLL is clearly present.** This is actually a *missing dependency*, not the extension assembly itself — the default VSSDK `GetVsixSourceItems` pipeline silently drops runtime dependencies (`System.Text.Json.dll` and its net462 polyfill closure) from the VSIX payload even though they're copied to the build output. The `.csproj` has a custom `IncludeAllOutputDllsInVsix` MSBuild target that forces every DLL in the output directory into the VSIX to fix this — don't remove it.
