# Nepionic_Magician

A Visual Studio VSIX extension that runs inside TwinCAT XAE and exposes a loopback-only REST API (`/api/v1/*`) over the TwinCAT Automation Interface (TCAI) + ADS, so TwinCAT projects can be driven programmatically (e.g. from Claude Code) alongside normal interactive use.

For the full REST route reference and TCAI-specific gotchas, see the companion skill file: `.claude/skills/nepionic-magician/SKILL.md`.

## Get the code

```powershell
git clone git@github.com:nepionic/magician.git
cd magician
```

Every command in this README is written to be run from there — copy-paste them as-is.

## Using the Claude Code skill

This repo ships a [Claude Code Skill](https://docs.claude.com/en/docs/claude-code/skills) at `.claude/skills/nepionic-magician/SKILL.md`. Inside a Claude Code session in this repo, type `/nepionic-magician` to load it — it gives Claude the full REST route reference, a working end-to-end lifecycle example (create solution → PLC project → POU/GVL → build → runtime → login → run → read/write over ADS), a library-project example, and 18 critical gotchas learned the hard way (declaration-vs-`vInfo` handling, dead-code elimination for unlinked POUs, disk-save timing, license bootstrapping, etc.) — that's the reference to hand Claude when you want it to drive TwinCAT programmatically instead of doing it by hand.

The skill's own **Setup** section only documents the Exp-hive workflow (Part A below) — for TcXaeShell (Part B), use this README instead.

## Prerequisites

- Visual Studio 2022 (17.x, any SKU) **or** Beckhoff TwinCAT XAE Shell (TcXaeShell) installed.
- .NET Framework 4.8.1 SDK and targeting pack (installed with the "individual components" of the same names in the VS Installer, if not already present).
- TwinCAT XAE installed on the build machine — building requires `TCatSysManagerLib`'s COM interop to resolve, which comes from a real TwinCAT XAE installation, not just the NuGet packages.
- MSBuild from a VS2022 installation (used directly below, not through `devenv`).

## Restore NuGet packages

Do this once (and again any time the package references change) before building either part below:

```powershell
dotnet restore ".\Nepionic_Magician\Nepionic_Magician.csproj"
```

## Part A — Build and run in the Visual Studio Experimental (Exp) hive

This is the fast inner loop for development: a Debug build auto-deploys into VS's isolated "Exp" hive as part of the standard VSSDK `Deploy` target, so there's no separate install step.

**1. Build (Debug):**

```powershell
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" `
  ".\Nepionic_Magician\Nepionic_Magician.csproj" `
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
  ".\Nepionic_Magician\Nepionic_Magician.csproj" `
  /p:Configuration=Release /t:Rebuild /nologo /v:minimal
```

Produces `Nepionic_Magician\bin\Release\Nepionic_Magician.vsix` (confirmed output path/filename).

**2. Install (manual side-load — the working method on this machine):**

TcXaeShell's bundled `VSIXInstaller.exe` and `VsRegEdit.exe` are both broken on this machine (see the Known issue callout below), so use manual extraction instead — the same technique documented by other TcXaeShell extensions (e.g. [TcBlack](https://github.com/Roald87/TcBlack/blob/master/docs/vsix_installation.md)).

**Easiest path — use the deploy script** (`scripts/Deploy-TcXaeShell.ps1`), which does the build, side-load, launch, and REST-API verification below in one step. Only the `Program Files` write/remove runs elevated (a UAC prompt for just that step); the build and `-Launch` itself run as your normal user, so TcXaeShell comes up unprivileged, not as admin.

```powershell
.\scripts\Deploy-TcXaeShell.ps1                     # build + deploy only, does NOT launch TcXaeShell
.\scripts\Deploy-TcXaeShell.ps1 -Launch             # build + deploy + launch + verify
.\scripts\Deploy-TcXaeShell.ps1 -SkipBuild -Launch  # redeploy an already-built vsix
.\scripts\Deploy-TcXaeShell.ps1 -Uninstall          # remove it and clear the cache
```

Or do it by hand:

```powershell
# 1. Close TcXaeShell first.
# 2. Extract the .vsix (it's a zip) into ONE new folder directly under TcXaeShell's Extensions dir —
#    no version subfolder, no nesting. This exact depth matters (see callout below).
Expand-Archive ".\Nepionic_Magician\bin\Release\Nepionic_Magician.vsix" `
  -DestinationPath "C:\Program Files\Beckhoff\TcXaeShell\Common7\IDE\Extensions\Nepionic_Magician" -Force
# (this path is under Program Files, so the shell you run this from needs to be elevated)

# 3. Clear the MEF cache so TcXaeShell rescans the Extensions folder on next launch.
Remove-Item "$env:LOCALAPPDATA\Beckhoff\TcXaeShell\17.0_IsoShell\ComponentModelCache" -Recurse -Force -ErrorAction SilentlyContinue
```

Then launch TcXaeShell normally — no elevation needed for the launch itself, only for the copy step above (since `Program Files` requires admin to write to). On this machine it loaded correctly: the status bar showed `Nepionic_Magician: REST API listening on http://127.0.0.1:19229/` and the REST API responded.

> **The cache rebuild after clearing `ComponentModelCache` can take a while — budget 1–2 minutes, not seconds.** The first launch after a cache clear makes TcXaeShell rescan and recompose every extension from scratch, and the window will often show **"(Not Responding)"** in its title bar for a good chunk of that time — this is normal and not itself a failure sign; don't force-kill it prematurely. It has, at least once, gone on to genuinely hang past that point (title bar stuck on "Not Responding" for several minutes with no sign of recovering) — if it's still unresponsive well past ~2–3 minutes, that instance is probably actually stuck (this happened once after a lot of rapid start/stop cycling during testing, not on a normal cold start) and the fix is just: force-kill it (`Stop-Process -Name TcXaeShell -Force`) and launch it again — the second launch reuses the now-rebuilt cache and comes up quickly. The deploy script's `-Launch` REST-API poll loop waits up to 2 minutes for this before giving up, which normally covers it.

**The exact folder depth matters.** `Extensions\Nepionic_Magician\` (flat, manifest directly inside) works; `Extensions\Nepionic_Magician\1.0.1\` (nested by version, mimicking what `VSIXInstaller.exe` itself would produce) does **not** — TcXaeShell's extension scanner silently skips it, with zero trace in the MEF logs, no error of any kind. That one folder-depth difference was the entire blocker through a long, otherwise-inconclusive troubleshooting session — don't assume a failed nested-folder attempt means side-loading doesn't work at all.

> **Known issue on this machine — `VSIXInstaller.exe` is broken, use manual side-load above instead**: TcXaeShell's bundled `VSIXInstaller.exe` (v17.10.2191.22200) crashes reliably with `The type initializer for 'PerTypeValues\`1' threw an exception`, reproduced even on `VSIXInstaller.exe /?` with no `.vsix` argument — **conclusively unrelated to this package**. Confirmed via Windows Event Log as a genuine unhandled CLR exception (`0xe0434352`, faulting in `KERNELBASE.dll`). Also confirmed **not** a privilege issue: crashes identically running elevated (UAC-approved by hand — automation can't click through the secure desktop, by OS design). Disabling WPF hardware acceleration (`HKCU\Software\Microsoft\Avalon.Graphics\DisableHWAcceleration=1`, a known fix for this exception class elsewhere) has no effect either. `VsRegEdit.exe` (the lower-level pkgdef-merge tool) fails identically with `Unable to start detouring. Is the installation path correct?` on every call. As a control, full Visual Studio 2022 Community's own `VsRegEdit.exe` on this same machine gets *past* that step cleanly — so it's specifically TcXaeShell's bundled copy that's broken (it reports `17.0.35707.122 built by: d17.10`, vs full VS's `17.0.36414.6 built by: d17.14`), not a machine-wide policy issue. If a future TcXaeShell/TwinCAT XAE release ships an updated bundled toolset, the normal `VSIXInstaller.exe` command (`& "...\TcXaeShell\Common7\IDE\VSIXInstaller.exe" "<vsix path>"`) is worth retrying — no manifest changes would be needed either way, since `source.extension.vsixmanifest` already declares `InstallationTarget Id="Microsoft.VisualStudio.Community" Version="[17.0,18.0)"`, matching what Beckhoff's own `TcXaeShell.Init` extension declares for itself.
>
> Separately, note that TcXaeShell has its **own hive**, `%LOCALAPPDATA%\Beckhoff\TcXaeShell\17.0_IsoShell` (plus a matching `%APPDATA%` folder) — it does *not* share a hive with a full Visual Studio 2022 Community install on the same machine, even though both register under the same `Microsoft.VisualStudio.Community` product id for VSIX-compatibility purposes. (Confirmed by launching TcXaeShell and watching `17.0_IsoShell\sdk.txt` get touched at that exact moment — the sibling `%LOCALAPPDATA%\Beckhoff\TcXaeShell\17.0` folder, no suffix, is essentially empty and unused; don't be misled by the missing suffix looking more "canonical.")

**3. Launch:**

```powershell
& "C:\Program Files\Beckhoff\TcXaeShell\Common7\IDE\TcXaeShell.exe"
```

No `/rootsuffix` needed for a normal install — this runs against TcXaeShell's regular (non-experimental) hive.

**4. Verify it's running:** same as Part A — poll `http://127.0.0.1:19229/api/v1/solution` and/or check the Output window's "Nepionic_Magician" pane.

**5. Uninstall:** `.\scripts\Deploy-TcXaeShell.ps1 -Uninstall`, or by hand — since this was side-loaded rather than installed through `VSIXInstaller.exe`, there's no installer-tracked state to reverse, just delete the folder (with TcXaeShell closed) and clear the cache so the next launch forgets it:

```powershell
Remove-Item "C:\Program Files\Beckhoff\TcXaeShell\Common7\IDE\Extensions\Nepionic_Magician" -Recurse -Force
Remove-Item "$env:LOCALAPPDATA\Beckhoff\TcXaeShell\17.0_IsoShell\ComponentModelCache" -Recurse -Force -ErrorAction SilentlyContinue
```

## Troubleshooting

- **A "SetSite failed for package [NepionicMagicianPackage]" entry appears in the VS log on every TwinCAT XAE launch.** This is a harmless, routine double package-load that's a known TwinCAT-XAE-specific VS quirk (mitigated internally by a process-wide singleton guard). It doesn't indicate anything is actually broken — check that the REST server responds instead.
- **`FileNotFoundException` for `Nepionic_Magician` at load, even though the DLL is clearly present.** This is actually a *missing dependency*, not the extension assembly itself — the default VSSDK `GetVsixSourceItems` pipeline silently drops runtime dependencies (`System.Text.Json.dll` and its net462 polyfill closure) from the VSIX payload even though they're copied to the build output. The `.csproj` has a custom `IncludeAllOutputDllsInVsix` MSBuild target that forces every DLL in the output directory into the VSIX to fix this — don't remove it.
