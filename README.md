# C-Clean

C-Clean v4.1 (`4.1.1`) is a Windows `.NET 10` disk-hygiene, diagnostics, and cleanup toolkit built on a shared safety and execution engine (`src/Cclean.Core`) across four executables:

- **C-Clean Portable / Desktop App (`C-Clean-Portable.exe` / installed `CClean.exe`):** Native WPF (`net10.0-windows`) dual-mode cleaner that boots directly from USB with zero `%TEMP%\.net` extraction on `C:\` (even with 0 bytes free on `C:\`) or runs installed per-user with zero-RAM `--background-check` disk monitoring (24-hour throttle, `--force` override). Features a simple-first **1-Click Smart Clean** Hero flow, an open-browser retry tip across 7 browsers, zero-regret **Safe Advanced Options**, a read-only **Where Did My Space Go?** view (`RootCauseDoctor` + `SmartSpaceInspector`), an internal-drive **Dev Cache Relocator** with USB bus exclusion, live bilingual `عربي | EN` RTL/LTR switching, and a multi-DPI Windows icon (`src/Cclean.Portable/Assets/cclean.ico`).
- **Standalone Offline Installer (`C-Clean-Setup.exe` / `Uninstall-CClean.exe`):** Zero-UAC per-user WPF setup (`src/Cclean.Installer`) embedding `CClean.exe`, creating native COM `IShellLinkW` shortcuts, registering `HKCU` Apps & Features uninstall metadata, configuring zero-Admin `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` auto health-check tracking (`CClean-AutoHealthCheck`) with optional best-effort `P3D` `<TimeTrigger>` scheduled task refresh, and supporting atomic install rollback and data-preserving uninstall.
- **Laptop Care Suite Installer (`Laptop-Care-Suite-Setup.exe`):** Bilingual (`عربي | EN`) 100% offline, zero-UAC WPF 1-click orchestrator (`src/Cclean.SuiteInstaller`) installing **C-Clean (`v4.1.1`)** and/or **Battery Doctor (`v2.0.1`)** from staged USB payloads.
- **C-Clean CLI (`cclean.exe`):** Scriptable `.NET 10` (`net10.0`) disk-hygiene and drift-detection CLI backed by SQLite (`Microsoft.Data.Sqlite` `10.0.16` in WAL mode) and source-generated `System.Text.Json`.

All cleanup paths enforce the same immutable path denylist (`HardProtectedPaths`), Win32 reparse-point and cloud-placeholder defenses (`PathGuard`, `WindowsFileSystemBoundary`), and pre-delete TOCTOU checks (`PlanExecutor`).

## What's New in v4.1

- **0-Byte-Free `C:\` USB Boot & Release Bundle:** `scripts/publish-usb.ps1` publishes with `IncludeNativeLibrariesForSelfExtract=false` and `IncludeAllContentForSelfExtract=false` (keeping native DLLs co-located beside `C-Clean-Portable.exe` for zero `%TEMP%\.net` extraction on `C:\`), writes `portable.marker`, and generates `dist\C-Clean-Portable-v4.1.1-win-x64.zip` plus a `.sha256` checksum (disable with `-SkipZip`).
- **Dual-Mode Runtime & Zero-RAM `--background-check`:** `PortableStorageManager.CreateAutoDetected` automatically switches between **Portable USB Mode** (`portable.marker` or `C-Clean-Data` beside the executable) and **Installed Desktop Mode** (`%LOCALAPPDATA%\CClean\` storing `cclean.db`, `settings.json`, and `logs\`, displaying the `Installed Mode` / `الوضع المثبت` header badge). Headless `--background-check` (`BackgroundHealthCheckService`) enforces a 24-hour minimum cadence (`DefaultMinimumCheckInterval`, bypassed with `--force` / `RunForcedReadOnlyCheck`), records lightweight read-only SQLite snapshots, and triggers bilingual Win32 tray notifications (`Shell_NotifyIconW` via `WindowsTrayNotificationBoundary`) when `C:\` free space drops below `< 15 GB` or `< 10%`, or when tracked cache/temp folders grow by `>= 5 GB` — deleting zero files and exiting immediately.
- **Field Hardening:**
  - **Single-Instance Guard (`SingleInstanceGuard`):** Named mutex `Local\C-Clean-Portable-SingleInstance-v4` prevents duplicate GUI windows, activates the existing window (`WindowsForegroundWindowActivator`), and waits up to `3500 ms` during elevated relaunch handoff.
  - **Split-Account UAC Profile Preservation (`TargetUserProfileResolver`):** One-click **Restart as Administrator** passes `--target-profile` and `--target-sid`, validated strictly in Admin Mode against non-reparse/non-cloud direct `C:\Users\<name>` directories and local/domain (`S-1-5-21-*`) or Microsoft Entra ID (`S-1-12-1-*`) SIDs so standard-user caches and `$Recycle.Bin\<SID>` remain targeted after elevating with a separate admin account.
  - **Expanded Browser Support & Protection (21 Categories):** Added **Opera Stable** (`browser-opera`), **Opera GX Stable** (`browser-opera-gx`, including `System Cache\Cache_Data`), and **Vivaldi** (`browser-vivaldi`) to the 15 `IsSmartCleanSafe` categories, protected `%APPDATA%\Opera Software` and `Vivaldi\User Data` in `HardProtectedPaths`, excluded both from heuristic discovery, and added `4.1.1` PE metadata across WPF executables.
- **Zero-Admin Offline Per-User Installer & Laptop Care Suite USB Toolkit:** `scripts/build-installer.ps1` builds standalone `C-Clean-Setup.exe` (`%LOCALAPPDATA%\Programs\CClean\`, `Uninstall-CClean.exe`, `HKCU` Uninstall entry with `AutoTrackingMode`, COM `IShellLinkW` shortcuts, primary zero-Admin `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` value `CClean-AutoHealthCheck`, and optional non-fatal `P3D` `<TimeTrigger>`-only scheduled task), and `scripts/build-usb-toolkit.ps1` stages the complete offline USB toolkit (`Laptop-Care-Suite-Setup.exe`, `Installers\`, `Portable\`, and bilingual `README-AR-EN.txt`) to `E:\USB-Toolkit\`.

## Solution Layout

`cclean.sln` organizes the codebase into five source projects and two xUnit (`2.9.3`) test projects (`TreatWarningsAsErrors` and `Nullable` enabled across all projects):

| Path | Target Framework | Output | Role |
|---|---|---|---|
| `src/Cclean.Core/Cclean.Core.csproj` | `net10.0` | `Cclean.Core` | Shared engine: `HardProtectedPaths`, `PathGuard`, `WindowsFileSystemBoundary`, `WindowsRecycleBinBoundary`, `WindowsSystemEnvironmentBoundary`, SQLite `SnapshotStore`, `DriftAnalyzer`, `PlanGenerator`, `PlanExecutor`, `PortableCatalogBuilder` (19 definitions), `PortableCleanupEngine` (+2 dynamic categories = 21), dual-mode `PortableStorageManager` (`PortableRuntimeMode`), `TargetUserProfileResolver`, `BackgroundHealthCheckService`, `LocalizationCatalog`, source-generated `CcleanJsonContext` (reflection serialization disabled, trim analyzer enabled), portable intelligence & safety modules (`HeuristicCacheDiscovery`, `TempClusterLeakDetector`, `RecycleBinAgedService`, `SmartSpaceInspector`, `RootCauseDoctor`, `DevCacheRelocator`), and Win32/system boundaries (`WindowsRestartManagerBoundary`, `WindowsProcessExecutableInspector`, `WindowsStorageDriveInspector`, `WindowsPortableActionRunner`, `WindowsUserEnvironmentBoundary`, `WindowsFileVersionInspector`, `INotificationBoundary`). |
| `src/Cclean.Cli/Cclean.Cli.csproj` | `net10.0` | `cclean.exe` | CLI frontend (`scan`, `drift`, `plan`, `apply`). Copies root `cclean.config.json` with `CopyToOutputDirectory="PreserveNewest"`. |
| `src/Cclean.Portable/Cclean.Portable.csproj` | `net10.0-windows` (`UseWPF=true`) | `C-Clean-Portable.exe` | Native WPF portable/desktop cleaner (`App.xaml.cs` with `PortableStartupOptions`, `SingleInstanceGuard`, `WindowsTrayNotificationBoundary`, `MainWindow.xaml`, `Themes/DarkTheme.xaml` with `BrandLogoDrawingImage`, `MainViewModel`, `CategoryCardViewModel`, `DiscoveredSubItemViewModel`, `SpaceInsightViewModel`, `HealthDiagnosticViewModel`, `WpfUserConfirmationPrompt`, `LocalizationService`), embedding `Assets\cclean.ico` and `4.1.1` PE metadata. Reflection JSON serialization disabled; zero WebView2/Edge dependency. |
| `src/Cclean.Installer/Cclean.Installer.csproj` | `net10.0-windows` (`UseWPF=true`) | `C-Clean-Setup.exe` | Offline per-user WPF installer and uninstaller (`InstallerEngine`, `InstallerBoundaries`, `AutoTrackingModes`, `InstallerPaths`, `InstallerCliOptions`, `SetupWindow`, `NativeShortcutCreator`, `WindowsUninstallRegistryBoundary`, `WindowsUserRunRegistryBoundary`, `WindowsScheduledTaskBoundary`, `EmbeddedPayloadProvider`). Embeds `CClean.exe` (`Cclean.Installer.Payload.CClean.exe`) when built via `scripts/build-installer.ps1` and copies itself to `Uninstall-CClean.exe` on install. |
| `src/Cclean.SuiteInstaller/Cclean.SuiteInstaller.csproj` | `net10.0-windows` (`UseWPF=true`) | `Laptop-Care-Suite-Setup.exe` | Offline bilingual (`عربي \| EN`) WPF 1-click suite installer for C-Clean (`v4.1.1`) and Battery Doctor (`v2.0.1`) (`SuiteInstallerEngine`, `WindowsSuiteProcessRunner`, `SuiteCliOptions`, `SuiteViewModel`, `SuiteLocalizationCatalog`, `SuiteLocalizationService`, `SuiteWindow`). |
| `tests/Cclean.Tests/Cclean.Tests.csproj` | `net10.0` | Test assembly | Core and CLI xUnit suites covering junction escapes, TOCTOU swaps, cloud placeholders, locked files, Chromium/Firefox/Opera/Opera GX/Vivaldi browser safety, split-account `TargetUserProfileResolver` & elevated profile overrides (`BrowserAndProfileV41Tests`), dual-mode storage & read-only `BackgroundHealthCheckService` alerts (`DualModeAndBackgroundCheckTests`), consumer safety, `C:\`-scoped and `$I`/`$R` aged Recycle Bin cleanup, High-Confidence heuristic discovery and temp-cluster leaks, Space Insights and Root-Cause Doctor, Dev Cache Relocator USB exclusion, multi-machine config, drift/WSL, and portable storage/localization. |
| `tests/Cclean.Portable.Tests/Cclean.Portable.Tests.csproj` | `net10.0-windows` (`UseWPF=true`) | Test assembly | WPF xUnit suites (`BrandingIconTests`, `PortableUiLocalizationAndViewModelTests`, `PortableV3UiTests`, `PortableV4UiTests`, `FieldHardeningAndInstallerTests`, `SuiteInstallerTests`) covering multi-DPI `.ico` and embedded pack-URI branding integrity, 1-Click Smart Clean, browser retry banner, aged vs. full Recycle Bin preview, reversible hibernation toggle, live elapsed timer, `FlowDirection` RTL/LTR switching, single-instance guard & `PortableStartupOptions`, per-user `Cclean.Installer` lifecycle/rollback, and bilingual `Cclean.SuiteInstaller` orchestration. |

Repository root utilities and configuration:

- `scripts/generate-icon.py`: Reproducibly generates the 7-frame multi-DPI `src/Cclean.Portable/Assets/cclean.ico` asset.
- `scripts/publish-usb.ps1`: Publishes the zero-extraction Portable USB bundle (`C-Clean-Portable.exe`, co-located native DLLs, `portable.marker`, `C-Clean-Data\logs\`) and optional release `.zip` + `.sha256` checksum.
- `scripts/build-installer.ps1`: Stages self-contained `CClean.exe` and builds standalone offline `C-Clean-Setup.exe`.
- `scripts/build-usb-toolkit.ps1`: Builds and stages the unified offline Laptop Care Suite USB toolkit (`Laptop-Care-Suite-Setup.exe`, `Installers\`, `Portable\`, and bilingual `README-AR-EN.txt`).
- `cclean.config.json`: Default multi-machine configuration file bundled with `Cclean.Cli`.

## Prerequisites

- **Runtime OS:** Windows. Native safety, lock-inspection, Recycle Bin SID, drive-bus, single-instance, tray-notification, shortcut, and system boundaries invoke Win32/COM APIs directly:
  - `kernel32.dll`: `GetFileAttributesW`, `GetFileAttributesExW`, `CreateFileW`, `GetFinalPathNameByHandleW`, `GetLongPathNameW` (`NativePathMethods` / `WindowsFileSystemBoundary`; `CreateFileW` also used by `WindowsStorageDriveInspector`); `GetCurrentProcess`, `CloseHandle` (`WindowsSystemEnvironmentBoundary`, `WindowsProcessExecutableInspector`, `RecycleBinAgedService`); `LocalFree` (`RecycleBinAgedService`); `OpenProcess` (`PROCESS_QUERY_LIMITED_INFORMATION` `0x1000`) and `QueryFullProcessImageNameW` (`WindowsProcessExecutableInspector`); `DeviceIoControl` with `IOCTL_STORAGE_QUERY_PROPERTY` (`0x002D1400`, `StorageDeviceProperty`) (`WindowsStorageDriveInspector`).
  - `advapi32.dll`: `OpenProcessToken`, `GetTokenInformation` (elevation check in `WindowsSystemEnvironmentBoundary` and `TokenUser` SID lookup in `RecycleBinAgedService`), `ConvertSidToStringSidW` (`RecycleBinAgedService`), `OpenSCManagerW`, `OpenServiceW`, `QueryServiceStatus`, `CloseServiceHandle` (read-only `wuauserv` check in `WindowsSystemEnvironmentBoundary`).
  - `user32.dll`: `FindWindowW`, `IsIconic`, `ShowWindow`, `SetForegroundWindow` (`WindowsForegroundWindowActivator` in `SingleInstanceGuard`); `CreateWindowExW`, `DestroyWindow`, `LoadIconW`, `DestroyIcon` (`WindowsTrayNotificationBoundary`).
  - `shell32.dll`: `SHQueryRecycleBinW`, `SHEmptyRecycleBinW` (strictly scoped to `C:\`) (`WindowsRecycleBinBoundary`); `ExtractIconExW`, `Shell_NotifyIconW` (`WindowsTrayNotificationBoundary`).
  - `rstrtmgr.dll`: `RmStartSession`, `RmRegisterResources`, `RmGetList`, `RmEndSession` (`WindowsRestartManagerBoundary`, fail-closed `4000 ms` timeout).
  - **Windows Shell COM, User Run Registry & Optional Task Scheduler (`Cclean.Installer`):** `IShellLinkW` + `IPersistFile` (`NativeShortcutCreator`, zero PowerShell/`WScript.Shell` dependency), `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (`WindowsUserRunRegistryBoundary`), and optional best-effort `schtasks.exe` (`WindowsScheduledTaskBoundary`).
- **Target PCs (published binaries):** No `.NET` runtime installation and no WebView2/Edge runtime required when published self-contained for `win-x64`.
- **Build from source:** .NET 10 SDK (`net10.0` and `net10.0-windows` WPF targeting).
- **Regenerating the icon (optional):** Python 3 with Pillow (`PIL`).

## Portable & Desktop App (`C-Clean-Portable.exe` / `CClean.exe`)

`src/Cclean.Portable` compiles to a native WPF executable (`AssemblyName`: `C-Clean-Portable`, version `4.1.1`) that runs in either **Portable USB Mode** directly from a flash drive or **Installed Desktop Mode** when deployed as `%LOCALAPPDATA%\Programs\CClean\CClean.exe` by `C-Clean-Setup.exe`.

### Official Branded Icon, Vector Logo & PE Metadata

- **Multi-DPI `.ico` Asset (`src/Cclean.Portable/Assets/cclean.ico`):** Contains 7 32-bit RGBA PNG frames (`16, 24, 32, 48, 64, 128, 256` px) rendered at `4x` supersampling with transparent rounded corners.
- **Build, Window & PE Integration (`src/Cclean.Portable/Cclean.Portable.csproj`, `MainWindow.xaml`):**
  - `<ApplicationIcon>Assets\cclean.ico</ApplicationIcon>` embeds the executable icon for Windows Explorer, taskbar, and Alt+Tab.
  - `<Resource Include="Assets\cclean.ico" />` embeds the WPF pack resource (`pack://application:,,,/C-Clean-Portable;component/Assets/cclean.ico`) bound to `MainWindow.Icon`.
  - Embeds standard PE version metadata (`Version`/`InformationalVersion`: `4.1.1`, `AssemblyVersion`/`FileVersion`: `4.1.1.0`, `Product`: `C-Clean Portable`, `Company`: `Fady Ashraf`, `Description`: `Portable Zero-Footprint Windows Disk Cleaner and Space Inspector`).
- **In-App Vector Logo (`src/Cclean.Portable/Themes/DarkTheme.xaml`):** `BrandLogoDrawingImage` reproduces the dark-navy squircle, emerald-to-cyan shield, checkmark, and 4-point clean-spark star in pure XAML for the header bar and Hero screen (pinned to `FlowDirection="LeftToRight"`).
- **Reproducible Regeneration (`scripts/generate-icon.py`):**

```powershell
# Regenerate the default asset at src\Cclean.Portable\Assets\cclean.ico (requires Python 3 + Pillow)
python scripts/generate-icon.py

# Or write to a custom output path
python scripts/generate-icon.py --out .\tmp\cclean.ico
```

### Packaging for USB (`scripts/publish-usb.ps1`)

Run from the repository root in PowerShell:

```powershell
# Default output: .\dist\C-Clean-USB plus .\dist\C-Clean-Portable-v4.1.1-win-x64.zip (+ .sha256)
.\scripts\publish-usb.ps1

# Package directly to a mounted USB drive without creating a ZIP archive
.\scripts\publish-usb.ps1 -OutputDir E:\C-Clean-USB -SkipZip

# Build Debug or preserve existing top-level .exe/.pdb/.dll files in OutputDir
.\scripts\publish-usb.ps1 -OutputDir .\dist\C-Clean-USB -Configuration Debug -SkipClean
```

Script parameters:

| Flag | Default | Description |
|---|---|---|
| `-OutputDir <path>` | `<repo-root>\dist\C-Clean-USB` | Target directory for the USB package. Rejects empty/whitespace values, paths pointing to an existing file, or a drive root unless `-SkipZip` is set. |
| `-Configuration <name>` | `Release` | MSBuild configuration passed to `dotnet publish -c`. |
| `-SkipClean` | Off (`$false`) | Skips removing existing top-level `.exe`, `.pdb`, and `.dll` files in `-OutputDir` before publishing. When omitted, only those top-level binary extensions are cleared; an existing `C-Clean-Data\` directory is preserved. |
| `-SkipZip` | Off (`$false`) | Skips generating the sibling release archive (`C-Clean-Portable-v<Version>-win-x64.zip`) and `.sha256` checksum file in the parent directory of `-OutputDir`. |

Under the hood, `scripts/publish-usb.ps1` runs:

```powershell
dotnet publish src\Cclean.Portable\Cclean.Portable.csproj `
  -c <Configuration> -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=false `
  -p:IncludeAllContentForSelfExtract=false `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none `
  -p:DebugSymbols=false `
  -o <OutputDir>
```

Keeping `IncludeNativeLibrariesForSelfExtract=false` and `IncludeAllContentForSelfExtract=false` leaves the `.NET`/WPF native DLLs co-located inside `<OutputDir>` instead of extracting them into `%TEMP%\.net` on `C:\`, allowing `C-Clean-Portable.exe` to boot even when `C:\` has `0` bytes free. The script also writes a 0-byte `portable.marker` file beside `C-Clean-Portable.exe`, creates `C-Clean-Data\logs\`, and (unless `-SkipZip`) creates `C-Clean-Portable-v4.1.1-win-x64.zip` + `C-Clean-Portable-v4.1.1-win-x64.zip.sha256` (reading `<Version>` from `Cclean.Portable.csproj`).

Resulting USB folder layout:

```text
<OutputDir>\
├── C-Clean-Portable.exe
├── *.dll                                  # Co-located native DLLs (zero C:\ %TEMP% extraction)
├── portable.marker                        # Forces Portable USB Mode
└── C-Clean-Data\
    ├── settings.json                      # Created when toggling language (schemaVersion: 1)
    └── logs\
        └── audit-<yyyyMMdd-HHmmss>.json   # Created after each cleanup run (schemaVersion: 1)
```

Copy the entire `<OutputDir>` folder (including the co-located `.dll` files and `portable.marker`) to a USB drive and double-click `C-Clean-Portable.exe` on any guest Windows machine.

### Dual-Mode Runtime, Startup CLI Flags & Single-Instance Guard

#### Dual-Mode Storage Auto-Detection (`PortableStorageManager` / `PortableRuntimeMode`)

`PortableStorageManager.CreateAutoDetected` resolves the runtime mode from the directory containing the running executable (`Environment.ProcessPath`, falling back to `AppContext.BaseDirectory`):

| Mode (`PortableRuntimeMode`) | Activation Condition | Data Directory & Files | Header Badge |
|---|---|---|---|
| `PortableUsb` | `portable.marker` exists OR `C-Clean-Data` exists beside the executable (and `--data-dir` is not set). | `<exe-dir>\C-Clean-Data\` (`settings.json`, `logs\audit-<yyyyMMdd-HHmmss>.json`, optional `cclean.db`). Falls back to in-memory storage on write-protected media (`IsReadOnlyFallback = true`) with zero guest-PC writes. | `USB Portable Mode` / `وضع الفلاشة المحمول` (or `Read-Only USB (Zero Host Writes)` / `فلاشة للقراءة فقط (دون كتابة على الجهاز)` when read-only) |
| `InstalledDesktop` | Neither `portable.marker` nor `C-Clean-Data` exists beside the executable, OR `--data-dir <path>` is passed explicitly. | `%LOCALAPPDATA%\CClean\` (or `<explicit-data-dir>`) storing `cclean.db`, `settings.json` (`schemaVersion: 1`, `languageCode: "en" \| "ar"`), and `logs\audit-<yyyyMMdd-HHmmss>.json`. | `Installed Mode` / `الوضع المثبت` |

- **Controlled External Command Boundary (`IPortableActionRunner` vs `NoOpToolCommandRunner`):** `PlanExecutor` inside `PortableCleanupEngine` and `DevCacheRelocator` wires `NoOpToolCommandRunner`, so file-rule cleanup plans never run arbitrary CLI tool commands. Explicit opt-in actions, diagnostics, and Explorer inspection invoke bounded, cancelable commands via `IPortableActionRunner` (`WindowsPortableActionRunner`, wired by `PortableEngineV3Boundaries.CreateWindowsDefaults` in `App.xaml.cs`):
  - **Cancelable elevated Windows maintenance tools:** `reg.exe` (`add` + guaranteed `finally` `delete` of `StateFlags0099`, 15s timeout) and `cleanmgr.exe /sagerun:99` (15m timeout) for `windows-old`; `dism.exe /Online /Cleanup-Image /StartComponentCleanup` (15m timeout) for `dism-winsxs`; confirmation-gated `powercfg.exe -h off` and reversible `powercfg.exe -h on` (30s timeout). On cancellation or timeout, `WindowsPortableActionRunner` terminates the spawned child process tree (`Process.Kill(entireProcessTree: true)`).
  - **Optional read-only Docker diagnostic:** `docker ps -a` / `docker inspect` (2s timeout) in `RootCauseDoctor`; silently skipped when Docker is absent or stopped.
  - **Opt-in Dev Cache Relocator:** persists 4 User-scope environment variables (`WindowsUserEnvironmentBoundary`) and attempts a non-fatal `npm config set cache "<path>"` (10s timeout).
  - **Safe Explorer inspection:** user-triggered `explorer.exe` via `TryOpenFolder` (rejecting UNC paths, relative `.`/`..` segments, quotes, and control characters) and `TryOpenRecycleBin` (`explorer.exe shell:RecycleBinFolder`).

#### Startup CLI Flags (`PortableStartupOptions`)

`C-Clean-Portable.exe` / `CClean.exe` parses startup options case-insensitively (value flags accept `--flag <value>` or `--flag=<value>`):

| Flag | Mode | Behavior & Exit Code |
|---|---|---|
| `--smoke-test` | Headless | Verifies `PortableStorageManager.CreateAutoDetected`, English/Arabic `LocalizationCatalog` parity, and system drive resolution without opening a window or acquiring the single-instance mutex. Exits `0` if healthy, `1` otherwise. |
| `--background-check` | Headless | Runs a strictly read-only `BackgroundHealthCheckService.RunReadOnlyCheck` (zero deletions, zero window, no GUI mutex), skipping immediately (`SkippedBecauseRecent = true`, zero directory scan, zero DB write, zero notification) if a check already ran within the last 24 hours (`DefaultMinimumCheckInterval`); otherwise persists a snapshot to `cclean.db`, shows a bilingual Win32 notification only on threshold breach, and exits immediately (`0` on success or non-fatal I/O/permission/Win32 errors, `1` on unexpected failures). |
| `--force` | Headless (`--background-check`) | Pairs with `--background-check` (`ForceBackgroundCheck = true`) to invoke `BackgroundHealthCheckService.RunForcedReadOnlyCheck`, bypassing the 24-hour throttle and running the full bounded read-only check immediately. |
| `--data-dir <path>` | GUI / Headless | Overrides the data directory (forcing `InstalledDesktop` mode storing `cclean.db`, `settings.json`, and `logs\` inside `<path>`). |
| `--target-profile <path>` | GUI (Admin only) | Preserves the original standard user's `USERPROFILE`, `LOCALAPPDATA`, `APPDATA`, and `TEMP`/`TMP` after split-account UAC elevation. Validated by `TargetUserProfileResolver`; silently ignored when unelevated. |
| `--target-sid <sid>` | GUI (Admin only) | Pairs with `--target-profile` to target `C:\$Recycle.Bin\<sid>` in `RecycleBinAgedService.CreateForTargetUserSid`. Accepts local/domain (`S-1-5-21-*`) and Microsoft Entra ID (`S-1-12-1-*`) SIDs with at least 4 trailing sub-authorities. |

#### Zero-RAM Headless `--background-check` (`BackgroundHealthCheckService`)

- **24-hour cadence throttle & `--force` override:** Before scanning any tracked directory, `RunReadOnlyCheck` inspects `cclean.db` (if present) for the latest `"background-check"` or `"background-check-partial"` snapshot matching `(MachineName, RootPath)`. If elapsed UTC time satisfies `0 <= elapsed < DefaultMinimumCheckInterval` (`24 hours`), it exits immediately with `SkippedBecauseRecent = true`, `SnapshotId = 0`, `PreviousSnapshotId = recentCheck.Id`, zero directory traversal, zero SQLite writes, and zero duplicate notifications (preventing rapid reboot spam under `HKCU\...\Run`). Clock rollbacks (`elapsed < 0`) do not throttle, unreadable/blocked storage degrades gracefully to a normal check, and passing `--force` (`RunForcedReadOnlyCheck`) bypasses the throttle for on-demand runs.
- **Strictly read-only & time-bounded (zero file deletions):** Queries system drive free space and measures tracked folders within a hard **`5 s`** wall-clock budget (`DefaultScanTimeBudget`, with fair per-root time slicing), up to **`10,000`** entries per root (`DefaultMaxVisitedEntriesPerRoot`) and **`25,000`** entries total (`DefaultMaxTotalVisitedEntries`), skipping reparse points and cloud placeholders across `%TEMP%`, `%WINDIR%\Temp`, `%APPDATA%\Opera Software`, and 15 `%LOCALAPPDATA%` cache/temp paths (`Temp`, `CrashDumps`, `Microsoft\Windows\WER`, `Google\Chrome\User Data`, `Microsoft\Edge\User Data`, `BraveSoftware\Brave-Browser\User Data`, `Opera Software`, `Vivaldi\User Data`, `Mozilla\Firefox\Profiles`, `NVIDIA`, `AMD`, `D3DSCache`, `NuGet\v3-cache`, `npm-cache`, `pip\cache`).
- **Lightweight SQLite drift tracking:** Persists a `source = "background-check"` (`MaxDepth = 1`) snapshot into `cclean.db` via `SnapshotStore` and compares against the latest prior complete snapshot for `(MachineName, RootPath)`. When a scan reaches its time or entry budget (`ScanTruncated = true`), it persists `source = "background-check-partial"` and suppresses drift-delta alerts to prevent cold-cache false positives while still evaluating exact O(1) low-free-space alerts. If storage is read-only or inaccessible, it degrades gracefully to drive-space evaluation.
- **Alert thresholds & native tray balloons:** Triggers a bilingual notification via `WindowsTrayNotificationBoundary` (`Shell_NotifyIconW` on a temporary hidden `HWND_MESSAGE` window, tearing down after a `250 ms` shell registration delay so zero tray daemon stays resident in RAM) when either:
  - Free space on `C:\` is **`< 15 GB`** (`DefaultLowFreeSpaceBytes`) **or** **`< 10%`** (`DefaultLowFreeSpacePercent`), or
  - Tracked temp/cache total grew by **`>= 5 GB`** (`DefaultDriftGrowthAlertBytes`) since the previous snapshot.

#### Single-Instance Guard & Elevation Handoff (`SingleInstanceGuard`)

- Interactive GUI launches acquire named kernel mutex `Local\C-Clean-Portable-SingleInstance-v4`.
- If a primary instance already owns the mutex (including an elevated primary instance restricting ACLs with `UnauthorizedAccessException`), the duplicate launch finds `"C-Clean Portable"` (`FindWindowW`), restores it if minimized (`IsIconic` -> `ShowWindow`), brings it to the foreground (`SetForegroundWindow`), and exits `0`.
- During one-click **Restart as Administrator**, the elevated relaunch receives `--target-profile` and waits up to **`3500 ms`** (`ElevationHandoffMutexTimeout`) while the unelevated instance releases its mutex on `RequestShutdown`.

### Guest Machine Auto-Detection, Optional Elevation & Split-Account UAC

- **Automatic Environment Resolution:** `WindowsSystemEnvironmentBoundary` resolves the guest system drive from `Environment.SystemDirectory` (falling back to `C:\`), reads live capacity via `DriveInfo`, and builds rules and insights dynamically from active environment variables (`USERPROFILE`, `LOCALAPPDATA`, `APPDATA`, `TEMP`/`TMP`, `WINDIR`/`SystemRoot`, `ProgramData`/`ALLUSERSPROFILE`, plus `ProgramFiles`/`ProgramFiles(x86)` for Space Insights and Doctor checks) with zero machine-specific config.
- **Standard Mode by Default:** Launches without requiring a UAC prompt, cleaning user-scoped temporary files, temp cluster leaks, crash reports, browser/app/GPU/creator/high-confidence discovered caches, and optional aged/full `C:\` Recycle Bin, developer caches, or confirmed empty root orphan folders.
- **Optional One-Click Elevation & Split-Account UAC Preservation:** When unelevated, the header shows **Restart as Administrator** (`ElevateCommand` -> `WindowsElevationLauncher.TryRestartElevated`), relaunching `Environment.ProcessPath` with `UseShellExecute = true`, `Verb = "runas"`, and `--target-profile "<USERPROFILE>"` + `--target-sid "<SID>"`. Running elevated unlocks `%WINDIR%\Temp`, `%ProgramData%\Microsoft\Windows\WER`, **Windows Update Download Cache** (`windows-update-cache`), and opt-in elevated actions: **Previous Windows Installation** (`windows-old`), **DISM WinSxS Safe Trim** (`dism-winsxs`), and the reversible **Windows Hibernation** toggle (`powercfg.exe -h off` / `-h on`).
  - On split-account PCs (where a standard user authenticates UAC with a separate administrator account), `TargetUserProfileResolver.TryValidate` verifies the passed profile path is a direct, existing, non-reparse, non-cloud child of `<SystemDrive>\Users` (excluding `Default`, `Default User`, `Public`, `All Users`, `DefaultAppPool`, `WDAGUtilityAccount`) whose `GetFinalPathNameByHandleW` canonical path matches, and validates optional `--target-sid` (`S-1-5-21-*` local/domain or `S-1-12-1-*` Entra ID). When valid and elevated, `WindowsSystemEnvironmentBoundary` and `RecycleBinAgedService.CreateForTargetUserSid` continue targeting the original standard user's caches and `C:\$Recycle.Bin\<SID>` instead of the admin account's profile.
  - If the UAC prompt is cancelled (Win32 error `1223`), the window stays open in Standard Mode with an inline status notice.

### Simple-First 1-Click UX, Safe Advanced Options & Bilingual `عربي | EN` Switcher

- **Hero Screen (`ReadyToScan`) & 1-Click Smart Clean:**
  - Displays the live `C:\` drive usage gauge, safety guarantee strip, pure-XAML vector logo (`BrandLogoDrawingImage`), and one prominent emerald **1-Click Smart Clean / تنظيف ذكي بضغطة واحدة** CTA (`SmartCleanCommand`).
  - Clicking **1-Click Smart Clean** runs Scan -> Safe Clean in one flow with a live `mm:ss` elapsed timer (`ElapsedTimeText`) and responsive **Cancel** (`CancelCommand`), selecting only `IsSmartCleanSafe` categories (disposable temp files, temp cluster leaks, crash reports, closed browser caches, common/GPU/creator caches, High-Confidence discovered app caches, and elevated Windows Update cache when idle). It never touches the Recycle Bin, developer caches, `Windows.old`, `DISM`, empty root folders, or hibernation.
  - Secondary links below the CTA open **Safe Advanced Options** (displaying a `+{size} extra available` badge once optional/advanced space is discovered) or jump directly to **Where Did My Space Go?**.
- **Before/After Summary Card & Open-Browser Friendly Retry Tip (`Summary`):**
  - Displays total space freed (or an already-clean status), a highlighted Before/After free-space banner (`Free space on C:\ increased from {0} to {1}`), deleted and in-use skipped counts, and the saved audit log path (or read-only USB notice).
  - If any supported browser (`chrome`, `msedge`, `brave`, `vivaldi`, `opera` for Opera/Opera GX, `firefox`) was running during cleanup, it is safely skipped without interrupting the run, and an amber tip banner lists the running browser names and estimated reclaimable bytes alongside a **Clean Browser Cache Now / تنظيف كاش المتصفح الآن** button (`RetryBlockedBrowsersCommand`). Closing the browser and clicking retry cleans the newly unblocked browser caches and merges the freed totals into the summary; if the browser is still open, an inline warning notice prompts the user to close it first.
- **Safe Advanced Options & Review Tabs (`Review` / `PortableReviewTab`):**
  - **`Safe Cleanup` Tab:** Displays the category checklist (strictly zero Medium-Confidence items, with expandable per-app High-Confidence checkboxes under `smart-discovered-app-caches` and the `Windows.old` amber rollback warning), followed by two dedicated zero-regret manual cards:
    - **Full `C:\` Recycle Bin Empty (Manual Review):** No selection checkbox. Displays total item count, total size, up to 5 most recently deleted original filenames, an **Open Recycle Bin** button (`explorer.exe shell:RecycleBinFolder`), and a confirmation-gated **Empty Recycle Bin Completely** button (default `No`) repeating the item count, size, and up to 5 recent filenames before calling `EmptyRecycleBinFullAsync`.
    - **Windows Hibernation (Reversible):** Admin-gated card explaining that disabling or re-enabling hibernation affects zero personal files, toggling between **Disable Hibernation (`powercfg -h off`)** (confirmation-gated, default `No`) and **Re-enable Hibernation (`powercfg -h on`)**.
  - **`Space Insights` Tab ("Where Did My Space Go?" — Read-Only):** Renders `RootCauseDoctor` diagnostic banners at the top and `SmartSpaceInspector` large-consumer cards (`>= 1 GB`) below with zero delete checkboxes, **Open Folder** actions, and confirmation-gated Admin **Disable Hibernation** on `hiberfil.sys`.
  - **`Dev Cache Relocator` Tab (Auto-Shown):** Appears automatically only when `DevRelocationOpportunity.IsAvailable` is true (`>= 500 MB` of dev caches detected on `C:\` AND at least one verified secondary internal fixed drive with `>= 20 GB` free).
- **Live Bilingual Switcher & Dynamic RTL/LTR Layout:** Initial language is resolved by `PortableLanguageParser.Resolve` in order: saved `settings.json` (in `C-Clean-Data\` for Portable USB Mode or `%LOCALAPPDATA%\CClean\` for Installed Desktop Mode) -> `CultureInfo.CurrentUICulture.TwoLetterISOLanguageName` -> English (`"en"`). Clicking **`عربي`** or **`EN`** updates `LocalizationService` immediately and persists to `settings.json` when writable. `MainWindow` binds `FlowDirection` to `LocalizationService.RootFlowDirection` (`RightToLeft` / `LeftToRight`), while the brand logo, app title, language toggle, drive root (`C:\`), paths, filenames, elapsed timer, drive selector, percentages, and byte badges stay pinned to `FlowDirection="LeftToRight"`, with Unicode LTR isolate marks (`\u2066...\u2069`) wrapping embedded Latin/numeric tokens in Arabic strings.

### Cleanup Catalog (All 21 `PortableCategoryIds`)

`PortableCatalogBuilder` (19 catalog definitions) and `PortableCleanupEngine` (adding 2 dynamic discovery categories when findings exist) expose 21 categories (`PortableCategoryIds`): 15 `IsSmartCleanSafe` categories and 6 opt-in/manual-review categories. Every file-rule and heuristic-cache category executes through `PlanGenerator` (`PlanTier.Safe`) and `PlanExecutor`, inheriting full `HardProtectedPaths` and TOCTOU verification.

#### Included in 1-Click Smart Clean & Checked by Default (15 Categories)

| Category ID | Targets & Rules | Elevation / Visibility / Live Guards |
|---|---|---|
| `temp-files` | `%TEMP%` (or `%TMP%`) and `%LOCALAPPDATA%\Temp`: unlocked files and empty directories (`minAgeHours: 24`), plus Visual Studio installer temp folders matching `^[a-z0-9]{8}\.[a-z0-9]{3}$` containing `vs_installer.exe` (`minAgeHours: 6`). When elevated, also includes `%WINDIR%\Temp` (files and empty directories, `minAgeHours: 24`). | Standard Mode (`IsSmartCleanSafe = true`); `%WINDIR%\Temp` added when elevated. |
| `temp-cluster-leaks` | Transient unpacked installer folders (`>= 2h`), repeated sibling prefix clusters (`>= 5`), and confirmed-empty orphan floods (`>= 10` dirs aged `>= 2h`, deduplicated against `temp-files`) under `%TEMP%` / `%LOCALAPPDATA%\Temp` discovered by `TempClusterLeakDetector`. | Shown only when cluster items are found (`IsSmartCleanSafe = true`). Active-installer guard (running executable + `4000 ms` Restart Manager check) runs on scan and re-checks live before clean. |
| `crash-reports` | `%LOCALAPPDATA%\CrashDumps` (`*.dmp`, `*.hdmp`, `*.mdmp`, `minAgeHours: 24`) and `%LOCALAPPDATA%\Microsoft\Windows\WER\{ReportArchive, ReportQueue}`. When elevated, also includes `%ProgramData%\Microsoft\Windows\WER\{ReportArchive, ReportQueue}`. | Standard Mode (`IsSmartCleanSafe = true`); `%ProgramData%\...\WER` added when elevated. |
| `browser-chrome` | `%LOCALAPPDATA%\Google\Chrome\User Data\<Default\|Profile *>` — strictly the 7 disposable cache leaves: `Cache\Cache_Data`, `Code Cache`, `GPUCache`, `Service Worker\CacheStorage`, `DawnCache`, `DawnGraphiteCache`, `DawnWebGPUCache`. | Hidden when absent (`HideWhenAbsent`). Skipped and marked `BrowserRunning` (triggering the Summary retry tip) if `chrome` is running. |
| `browser-edge` | `%LOCALAPPDATA%\Microsoft\Edge\User Data\<Default\|Profile *>` — same 7 disposable cache leaves only. | Hidden when absent. Skipped and marked `BrowserRunning` if `msedge` is running. |
| `browser-brave` | `%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data\<Default\|Profile *>` — same 7 disposable cache leaves only. | Hidden when absent. Skipped and marked `BrowserRunning` if `brave` is running. |
| `browser-vivaldi` | `%LOCALAPPDATA%\Vivaldi\User Data\<Default\|Profile *>` — same 7 disposable cache leaves only. | Hidden when absent. Skipped and marked `BrowserRunning` if `vivaldi` is running. |
| `browser-opera` | `%LOCALAPPDATA%\Opera Software\Opera Stable` and `%APPDATA%\Opera Software\Opera Stable` (edition root and any `<Default\|Profile *>` child) — strictly the 8 disposable Opera cache leaves: the 7 Chromium cache leaves plus `System Cache\Cache_Data`. | Hidden when absent. Skipped and marked `BrowserRunning` if `opera` is running. |
| `browser-opera-gx` | `%LOCALAPPDATA%\Opera Software\Opera GX Stable` and `%APPDATA%\Opera Software\Opera GX Stable` (edition root and any `<Default\|Profile *>` child) — same 8 disposable Opera cache leaves (including `System Cache\Cache_Data`). | Hidden when absent. Skipped and marked `BrowserRunning` if `opera` is running. |
| `browser-firefox` | `%LOCALAPPDATA%\Mozilla\Firefox\Profiles\<profile>\cache2` only. | Hidden when absent. Skipped and marked `BrowserRunning` if `firefox` is running. |
| `app-caches` | Per-app groups:<br>• `discord`: `%APPDATA%\discord\{Cache\Cache_Data, Code Cache, GPUCache, DawnCache}` (`settings.json` hard-protected)<br>• `spotify`: `%LOCALAPPDATA%\Spotify\Data`<br>• `teams`: Classic `%APPDATA%\Microsoft\Teams\{Cache, Code Cache, GPUCache}` and MSIX `%LOCALAPPDATA%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default\{Cache\Cache_Data, Code Cache, GPUCache}`<br>• `adobe`: `%APPDATA%\Adobe\Common\{Media Cache Files, Media Cache, Peak Files}`<br>• `explorer-thumbnails`: `%LOCALAPPDATA%\Microsoft\Windows\Explorer` (`thumbcache_*.db`, `iconcache_*.db`; unlocked files only) | Per-group process guards skip running apps during scan and re-check before clean (`Discord`/`DiscordCanary`/`DiscordPTB`, `Spotify`, `Teams`/`ms-teams`, `AfterFX`/`Adobe Premiere Pro`/`Adobe Media Encoder`/`Photoshop`). |
| `gpu-driver-caches` | Per-vendor groups:<br>• `gpu-nvidia-installers`: `C:\NVIDIA`, `%ProgramData%\NVIDIA Corporation\Downloader`<br>• `gpu-amd-installers`: `C:\AMD`<br>• `gpu-nvidia-shaders`: `%LOCALAPPDATA%\NVIDIA\{DXCache, GLCache}`, `%USERPROFILE%\AppData\LocalLow\NVIDIA\{PerDriverVersion\DXCache, DXCache, GLCache}`, `%ProgramData%\NVIDIA Corporation\NV_Cache`<br>• `gpu-amd-shaders`: `%LOCALAPPDATA%\AMD\{DxCache, GLCache, VkCache}`<br>• `gpu-intel-shaders`: `%USERPROFILE%\AppData\LocalLow\Intel\ShaderCache`<br>• `gpu-directx-shaders`: `%LOCALAPPDATA%\D3DSCache` | Hidden when absent (`HideWhenAbsent`). Installer groups guarded by `setup`/`NVIDIA_Installer` and `Setup`/`RadeonSoftwareInstaller`. |
| `creator-work-caches` | Per-app groups:<br>• `creator-capcut`: `%LOCALAPPDATA%\CapCut\User Data\Cache` (`CapCut\...\Projects` & `com.lveditor.draft` hard-protected)<br>• `creator-canva`: `%APPDATA%\Canva\{Cache\Cache_Data, Code Cache, GPUCache, DawnCache}`<br>• `creator-zoom`: `%APPDATA%\Zoom\{logs, Cache}`, `%LOCALAPPDATA%\Zoom\Cache`<br>• `creator-webex`: `%LOCALAPPDATA%\WebEx\wbxcache`, `%LOCALAPPDATA%\CiscoSpark\{Cache, Code Cache, GPUCache}`<br>• `creator-vscode`: `%APPDATA%\Code\{CachedExtensionVSIXs, Cache\Cache_Data, CachedData, Code Cache, GPUCache, Crashpad\reports, logs}`<br>• `creator-postman`: `%APPDATA%\Postman\{Cache\Cache_Data, Code Cache, GPUCache, logs}`<br>• `creator-apple-ipsw`: `*.ipsw` files only in `%APPDATA%\Apple Computer\iTunes\{iPhone, iPad, iPod} Software Updates` and `%LOCALAPPDATA%\Apple Computer\iTunes\{iPhone, iPad} Software Updates` (`MobileSync\Backup` hard-protected)<br>• `creator-jetbrains`: `%LOCALAPPDATA%\JetBrains\<IDE>\{caches, log, tmp}` | Hidden when absent (`HideWhenAbsent`). Per-group process guards: `CapCut`, `Canva`, `Zoom`, `CiscoCollabHost`/`WebexHost`/`ptoneclk`, `Code`, `Postman`, `iTunes`/`AppleDevices`, and JetBrains IDEs (`rider64`, `idea64`, `pycharm64`, `webstorm64`, `clion64`, `goland64`, `datagrip64`, `phpstorm64`). |
| `smart-discovered-app-caches` | Dynamically discovered **High-Confidence-only** disposable app cache leaves (`>= 20 MB`, up to depth `7`) across `%LOCALAPPDATA%`, `AppData\LocalLow`, `%APPDATA%`, and `%ProgramData%` via `HeuristicCacheDiscovery`, rendered as individually checkable per-app sub-items. | Shown only when High-Confidence sub-items are found (`IsSmartCleanSafe = true`). Medium-confidence items are banned in both discovery and cleanup. 3-signal active-app guard (`4000 ms` Restart Manager timeout) runs on scan and re-checks live before clean. |
| `windows-update-cache` | `%WINDIR%\SoftwareDistribution\Download`, `%WINDIR%\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache`, and `%ProgramData%\Microsoft\Windows\DeliveryOptimization\Cache`. | Requires Admin Mode (`RequiresElevation`; checked by default and eligible for Smart Clean only when elevated). Read-only check (`IsWindowsUpdateActive`) skips if `wuauserv` is running/starting (`SERVICE_QUERY_STATUS`) or if `TiWorker`, `TrustedInstaller`, `MoUsoCoreWorker`, `wuauclt`, or `UsoClient` is active; never stops Windows Update. |

#### Opt-In & Manual Review Only — Excluded from 1-Click Smart Clean (6 Categories)

All 6 categories below have `IsSmartCleanSafe = false` and are never executed by 1-Click Smart Clean:

| Category ID | Targets & Rules | Elevation / Safety / Visibility Behavior |
|---|---|---|
| `recycle-bin-aged` | Cleans **only items deleted more than 30 days ago** inside **`C:\` Recycle Bin** (`C:\$Recycle.Bin\<SID>`) via `RecycleBinAgedService` (`$I` v1/v2 binary metadata parser + `$R` payload cleanup). | Standard Mode, unchecked by default. Strictly scoped to `C:\` via `WindowsRecycleBinBoundary.ValidateSystemDriveRoot`. Re-verifies `$I` age, canonical SID-folder containment, and non-reparse/non-cloud attributes before bottom-up deletion of `$R` payload and `$I` metadata. |
| `recycle-bin` | Empties **`C:\` Recycle Bin completely** via `ScopedRecycleBinCleaner` and `WindowsRecycleBinBoundary` (`SHQueryRecycleBinW` / `SHEmptyRecycleBinW` with silent flags `SHERB_NOCONFIRMATION \| SHERB_NOPROGRESSUI \| SHERB_NOSOUND`). | Standard Mode. Hidden from the category checklist (`IsVisible = false`) and surfaced exclusively on the dedicated **Full `C:\` Recycle Bin Empty (Manual Review)** card with **Open Recycle Bin** and a confirmation preview (item count, total size, up to 5 most recently deleted filenames). Rejects `null`, empty strings, and any non-`C:\` drive with `ArgumentException`. |
| `dev-caches` | Detected package download caches:<br>• `nuget-http-cache`: `%LOCALAPPDATA%\NuGet\v3-cache` (blocked by `dotnet`, `devenv`, `rider64`)<br>• `npm-cache`: `%LOCALAPPDATA%\npm-cache` and `%APPDATA%\npm-cache` (blocked by `node`, `Code`)<br>• `pip-cache`: `%LOCALAPPDATA%\pip\cache` (blocked by `python`, `pythonw`, `pip`) | Standard Mode, unchecked by default. Hidden on non-developer PCs (`HideWhenAbsent = true`) unless at least one cache directory exists on the target drive. |
| `windows-old` | Measures `<SystemVolumeRoot>\Windows.old` read-only (capped at 500,000 entries, skipping reparse points/cloud placeholders) and cleans via native Windows Disk Cleanup: `reg.exe add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\Previous Installations" /v StateFlags0099 /t REG_DWORD /d 2 /f` (15s timeout) followed by cancelable `cleanmgr.exe /sagerun:99` (15m timeout), then unconditionally removes `StateFlags0099` (`reg.exe delete ... /v StateFlags0099 /f`) in a `finally` block with `CancellationToken.None`. | Requires Admin Mode (`RequiresElevation`), unchecked by default, hidden when `Windows.old` is absent (`HideWhenAbsent = true`). Shows an explicit amber rollback warning (`CatWindowsOldWarning`) and verifies live direct-child canonical path before execution. |
| `dism-winsxs` | Runs native cancelable `dism.exe /Online /Cleanup-Image /StartComponentCleanup` (15m timeout) to reclaim superseded Windows component store updates without directly deleting files inside `\Windows\WinSxS`. | Requires Admin Mode (`RequiresElevation`), unchecked by default, and `RequiresWindowsUpdateIdle` (skipped if `IsWindowsUpdateActive` is true on scan or clean). Hidden when `%WINDIR%\WinSxS` is absent (`HideWhenAbsent = true`). |
| `empty-root-orphans` | Removes strictly 100%-empty (`0` files, `0` subfolders) non-system top-level directories directly under the system volume root (`C:\`). | Standard Mode, unchecked by default, hidden when none exist (`HideWhenAbsent = true`). Excludes `FileAttributes.System`, reparse points, cloud placeholders, all `HardProtectedPaths.StandardWindowsRootDirectoryNames`, plus `Windows.old`, `NVIDIA`, `AMD`, `$WINDOWS.~BT`, `$WINDOWS.~WS`, `$WinREAgent`, `MSOCache`, `Intel`, and `inetpub`. Pre-delete TOCTOU re-checks direct-child canonical path and 0 entries immediately before non-recursive `Directory.Delete(..., recursive: false)`. |

### Heuristic App-Cache, Temp-Cluster Leak & Aged Recycle Bin Engines

- **High-Confidence-Only Heuristic App-Cache Discovery (`HeuristicCacheDiscovery`):**
  - Walks `%LOCALAPPDATA%`, `%USERPROFILE%\AppData\LocalLow`, `%APPDATA%`, and `%ProgramData%` up to **`MaxWalkDepth = 7`**, skipping all built-in catalog roots, covered vendor paths (`BuiltInCoveredTopLevelSegments`, including `Opera Software` and `Vivaldi`, plus `BuiltInCoveredRelativePaths`), `ForbiddenDirectorySegments`, and `HardProtectedPaths`.
  - Reports only cache leaves with size **`>= 20 MB`** (`DefaultMinCacheBytes = 20 * 1024 * 1024`).
  - **Strict High-Confidence allowlist (Medium-Confidence completely banned):**
    - Single-segment leaves: `Code Cache`, `GPUCache`, `DawnCache`, `DawnGraphiteCache`, `DawnWebGPUCache`, `GrShaderCache`, `ShaderCache`, `DXCache`, `GLCache`.
    - Two-segment leaves: `Cache\Cache_Data` (or `Caches\Cache_Data`), `Service Worker\CacheStorage`, `Crashpad\reports`, and `*-updater\pending`.
    - Generic/ambiguous standalone `Cache` or `Caches` directories are never matched; the walker only descends inside them (up to depth `7`) to find explicit High-Confidence leaves.
    - Defense in depth: `PortableCleanupEngine`, `MainViewModel`, and `CategoryCardViewModel` filter strictly to `HeuristicConfidence.High`, and `CleanSingleHeuristicSubItem` guardrail-rejects any non-High entry.
  - **Contamination denylist (`AuditLeafSubtree`):** Rejects the entire leaf if any nested entry is a reparse point, cloud placeholder, hard-protected path, forbidden directory (`Local Storage`, `Session Storage`, `IndexedDB`, `MobileSync`, `Backup`, `Projects`, `Extensions`, `Databases`, `Profiles`, `tdata`, `config`, `settings`, `keychain`, `Credentials`), forbidden filename (`Cookies`, `Login Data`, `Web Data`, `History`, `Bookmarks`, `Preferences`, `settings.json`, `logins.json`, `key4.db`, `cert9.db`), forbidden extension (`.sqlite`, `.sqlite3`, `.kdbx`, `.wallet`, `.pfx`, `.p12`), any `.db` file outside `thumbcache_*.db`/`iconcache_*.db`, or any `.ldb` file under `Local Storage`/`IndexedDB`.
  - **3-signal active-app guard (evaluated at scan time and re-checked live before clean):**
    1. Normalized alphanumeric process-name match (`IProcessInspector`, minimum 3 characters).
    2. Running executable path residing inside the app root directory (scan) or leaf path (live clean) via `WindowsProcessExecutableInspector` (`OpenProcess` + `QueryFullProcessImageNameW`).
    3. Open file locks on up to 32 sampled files via `WindowsRestartManagerBoundary` (`rstrtmgr.dll`, **`4000 ms`** fail-closed timeout).
- **Temp-Cluster Leak Detector (`TempClusterLeakDetector`):**
  - Scans direct child subdirectories of `%TEMP%` (or `%TMP%`) and `%LOCALAPPDATA%\Temp` whose directory write time and `MaxDescendantWriteTimeUtc` are both `>= 2 hours` old (`DefaultClusterMinAgeHours = 2.0`), verifying the subtree with `PathGuard.InspectDirectoryTree`.
  - Matches three leak classes:
    1. **Known transient unpacker patterns (`temp-cluster-known-pattern`):** 8.3 names (`^[a-z0-9]{8}\.[a-z0-9]{3}$`, excluding `vs_installer.exe` folders `>= 6h` already handled by `temp-files`), 8-char alphanumeric (`^[a-z0-9]{8}$`), NSIS (`^ns[a-z][0-9a-f]{4}\.tmp$`), Chromium scoped dirs (`^scoped_dir\d+_\d+$`), hex temp dirs (`^tmp[0-9a-f]{4,}\.tmp$`), and braced GUIDs.
    2. **Repeated sibling prefix clusters (`temp-cluster-sibling-group`):** `>= 5` (`MinRepeatedSiblingClusterCount`) non-empty sibling directories sharing a normalized prefix (`>= 3` characters) followed by numeric, hex, or 3-character extension suffixes.
    3. **Confirmed-empty orphan floods (`temp-cluster-empty-flood`):** `>= 10` (`MinEmptyOrphanFloodCount`) confirmed-empty (`0` files, `0` subdirectories) temp directories aged **`>= 2 hours`** with **no `< 24h` upper cap**; `PortableCleanupEngine` deduplicates paths already planned by `temp-files` so aged empty directories are never double-counted.
  - **Active installer protection (scan + live pre-clean re-check):** skips any folder containing a running executable (`WindowsProcessExecutableInspector`) or any locked file in up to 32 sampled files prioritizing `.exe`, `.dll`, `.msi`, `.cab`, and `.log` (`WindowsRestartManagerBoundary`, **`4000 ms`** fail-closed timeout).
- **Aged `C:\` Recycle Bin Service (`RecycleBinAgedService`):**
  - Resolves the target user's `C:\$Recycle.Bin\<SID>` folder via `OpenProcessToken`, `GetTokenInformation(TokenUser)`, and `ConvertSidToStringSidW` (or via `CreateForTargetUserSid` when a validated `--target-sid` is supplied in split-account Admin Mode).
  - Parses `$I` binary metadata files (`TryParseRecycleBinMetadataFile`) in both Windows v1 (path at offset 24) and v2 (UTF-16 `charCount` at offset 24, path at offset 28, bounded to `<= 65,536` bytes per `$I` file and `500,000` measured entries per `$R` folder), surfacing up to **5 most recently deleted original filenames** for the manual-review full-empty confirmation dialog.
  - Deletes only `$I`/`$R` pairs strictly older than `30 days`, re-verifying age and canonical SID-folder containment immediately prior to bottom-up deletion.

### Smart Space Inspector & Root-Cause Health Doctor ("Where Did My Space Go?")

Both modules are **strictly report-only** with zero delete checkboxes and are displayed together inside the **Space Insights** ("Where Did My Space Go?") tab.

#### `SmartSpaceInspector` (`Space Insights`)

Surfaces non-junk space consumers `>= 1 GB` (`DefaultMinInsightBytes = 1024 * 1024 * 1024`, traversal capped at `500,000` entries per root, skipping reparse points and cloud placeholders):

- **Messaging media:** `Telegram Desktop` (`%APPDATA%\Telegram Desktop`, `%USERPROFILE%\Downloads\Telegram Desktop`) and `WhatsApp` (`%APPDATA%\WhatsApp`, `%LOCALAPPDATA%\WhatsApp`, and `%LOCALAPPDATA%\Packages\5319275A.WhatsAppDesktop_*`).
- **Personal folders with top-3 files:** `%USERPROFILE%\Downloads` and `%USERPROFILE%\Desktop`, each listing up to 3 largest files (`>= 256 MB` at the default 1 GB threshold; `min(minInsightBytes / 4, 512 MB)`).
- **Apple backups:** `%APPDATA%\Apple Computer\MobileSync\Backup` and `%USERPROFILE%\Apple\MobileSync\Backup`.
- **Hibernation file (`hiberfil.sys`):** `<SystemVolumeRoot>\hiberfil.sys`. Hides `Open Folder` and, when running in Admin Mode, offers an opt-in confirmation-gated **Disable Hibernation** button (`WpfUserConfirmationPrompt`, default `No`) before running `powercfg.exe -h off` (30s timeout). Re-enabling hibernation (`powercfg.exe -h on`) is available anytime in the `Safe Cleanup` tab's reversible Hibernation card.
- **Docker / WSL `.vhdx` virtual disks:** `%LOCALAPPDATA%\Docker\wsl\disk\docker_data.vhdx`, `%LOCALAPPDATA%\Docker\wsl\data\ext4.vhdx`, `%LOCALAPPDATA%\Docker\wsl\main\ext4.vhdx`, and `%LOCALAPPDATA%\Packages\*\LocalState\ext4.vhdx` — skips any path with a reparse-point/junction or cloud-placeholder ancestor so relocated VHDX junctions are not misattributed to `C:\`.
- **AI workspace local state:** `%LOCALAPPDATA%\Claude-Data` and `%USERPROFILE%\.gemini`.
- **Additional large folders:** Top 10 largest remaining direct subdirectories (`>= 1 GB`) across `%LOCALAPPDATA%`, `%APPDATA%`, `%ProgramFiles%`, and `%ProgramFiles(x86)%`, excluding already-reported subtrees.
- **Safe inspection action:** All folder insight cards provide **Open Folder** (`explorer.exe` via `WindowsPortableActionRunner.TryOpenFolder`).

#### `RootCauseDoctor`

Runs deterministic, read-only diagnostics during each portable scan and renders actionable banners at the top of the **Space Insights** ("Where Did My Space Go?") tab (`DiagnosticSeverity.Critical` sorted before `Warning`), with an **Open Folder** action when `AffectedPath` is present:

| Diagnostic ID | Trigger Condition | Severity |
|---|---|---|
| `vs-installer-leak` | Inspects direct child folders containing `vs_installer.exe` under `%TEMP%` / `%LOCALAPPDATA%\Temp` (when `>= 1` exists). Triggers if **`>= 3` folders** are present OR if the installed `%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\setup.exe` file version is strictly lower than the maximum unpacked `vs_installer.exe` version (`WindowsFileVersionInspector`). | `Warning` |
| `repeated-app-crash-loop-<process>` | Groups crash dumps across `%LOCALAPPDATA%\CrashDumps` (`*.dmp`, `*.hdmp`, `*.mdmp`) and `%TEMP%` / `%LOCALAPPDATA%\Temp` + their `wsl-crashes` subdirectories (`wsl-crash-*.dmp`) by process name (`wsl` for `wsl-crash-*`, else `<name>.exe` or stem). Triggers at **`>= 3` dumps** (`Warning`) and escalates at **`>= 10` dumps** (`Critical`). | `Warning` (`3–9`) / `Critical` (`>= 10`) |
| `docker-restart-loop-<container>` | Queries `docker ps -a --format "{{.ID}}"` (2s timeout, up to 50 containers with validated safe ID tokens) and `docker inspect --format "{{.Name}}\|{{.RestartCount}}"` (2s timeout) via `IPortableActionRunner`. Triggers when any container has **`RestartCount >= 25`**. Silently skipped if `docker` is unavailable or times out. | `Critical` |

### Internal-Drive Dev Cache Relocator & USB Exclusion Guard

`DevCacheRelocator` detects and executes permanent relocation of developer package caches off `C:\` onto a verified secondary internal fixed drive:

- **Auto-detection triggers (`DevRelocationOpportunity.IsAvailable`):** The `Dev Cache Relocator` tab is shown only when both conditions hold:
  1. Total size across existing `C:\` dev cache roots (`%USERPROFILE%\.nuget\packages`, `%LOCALAPPDATA%\NuGet\v3-cache`, `%LOCALAPPDATA%\npm-cache`, `%APPDATA%\npm-cache`, `%LOCALAPPDATA%\pip\cache`) is **`>= 500 MB`** (`DefaultMinCacheBytes = 500 * 1024 * 1024`).
  2. At least one eligible secondary internal fixed drive has **`>= 20 GB` free** (`DefaultMinTargetDriveFreeBytes = 20 * 1024 * 1024 * 1024`).
- **Strict USB Exclusion Guard (`IsEligibleInternalFixedDrive` + `WindowsStorageDriveInspector`):**
  - Queries each drive's storage bus via `CreateFileW` on `\\.\<Letter>:` and `DeviceIoControl` with `IOCTL_STORAGE_QUERY_PROPERTY` (`0x002D1400`, reading `STORAGE_DEVICE_DESCRIPTOR.BusType` at byte offset 28).
  - Requires `IsReady == true`, `DriveType == DriveType.Fixed`, `FreeBytes >= 20 GB`, and a `StorageBusKind` strictly in the internal-bus allowlist: `Nvme`, `Sata`, `Ata`, `Atapi`, `Sas`, `Scsi`, `Raid`, `Spaces`, `Scm`.
  - Unconditionally rejects `Usb` (Win32 `BusTypeUsb`), `Sd`, `Mmc`, `Unknown`, `Virtual`, `FileBackedVirtual`, `Ieee1394`, `Ssa`, `Fibre`, `IScsi`, `Ufs`, non-`Fixed` drives (e.g., `DriveType.Removable`), the system target drive (`C:\`), and the drive root hosting `C-Clean-Portable.exe` (`PortableStorageManager.PortableRootDirectory`).
- **Active dev process refusal list (checked at scan and re-checked immediately before relocation):** Refuses relocation if any of `devenv`, `Code`, `rider64`, `dotnet`, `node`, `python`, `pythonw`, `pip`, or `npm` is running.
- **Relocation execution & read-back verification:**
  1. Verifies `<Drive>:\DevCache` and its four subdirectories (`nuget-packages`, `nuget-http-cache`, `npm-cache`, `pip-cache`) are not reparse points or cloud placeholders, then creates them.
  2. Clears the existing `C:\` dev cache roots through `PlanGenerator` (`PlanTier.Safe`) + `PlanExecutor` (with `NoOpToolCommandRunner`), preserving full `PathGuard` and TOCTOU safety.
  3. Persists 4 User-scope environment variables via `WindowsUserEnvironmentBoundary` (`EnvironmentVariableTarget.User`):
     - `NUGET_PACKAGES` = `<Drive>:\DevCache\nuget-packages`
     - `NUGET_HTTP_CACHE_PATH` = `<Drive>:\DevCache\nuget-http-cache`
     - `npm_config_cache` = `<Drive>:\DevCache\npm-cache`
     - `PIP_CACHE_DIR` = `<Drive>:\DevCache\pip-cache`
  4. Runs a best-effort, non-fatal `npm config set cache "<Drive>:\DevCache\npm-cache"` (10s timeout via `IPortableActionRunner`; if `npm` is absent or exits non-zero, relocation still succeeds because `npm_config_cache` is set).
  5. Verifies all four destination directories on disk and reads back all four User environment variables before reporting success.

## Standalone Offline Installer (`C-Clean-Setup.exe` & `Uninstall-CClean.exe`)

`src/Cclean.Installer` builds a self-contained, zero-UAC per-user Windows installer (`C-Clean-Setup.exe`, `v4.1.1`) with a bilingual (`عربي | EN`, dynamic RTL/LTR) WPF wizard (`SetupWindow`) and full silent CLI support.

### Building the Installer (`scripts/build-installer.ps1`)

Run from the repository root:

```powershell
# Default output: .\dist\C-Clean-Installer\C-Clean-Setup.exe (Release, embeds CClean.exe)
.\scripts\build-installer.ps1

# Custom output directory or Debug configuration
.\scripts\build-installer.ps1 -OutputDir .\dist\custom-setup -Configuration Debug
```

Script parameters:

| Flag | Default | Description |
|---|---|---|
| `-OutputDir <path>` | `<repo-root>\dist\C-Clean-Installer` | Output directory for `C-Clean-Setup.exe`. Rejects empty values or existing file paths. |
| `-Configuration <name>` | `Release` | MSBuild configuration passed to `dotnet publish -c`. |
| `-SkipClean` | Off (`$false`) | Skips clearing existing top-level `.exe`, `.pdb`, and `.dll` files in `-OutputDir`. |

`scripts/build-installer.ps1` ensures `src\Cclean.Portable\Assets\cclean.ico` exists (invoking `scripts\generate-icon.py` if absent), publishes self-contained `C-Clean-Portable.exe` to temporary `obj\installer-stage\CClean.exe`, embeds it as `Cclean.Installer.Payload.CClean.exe` inside `C-Clean-Setup.exe`, removes `obj\installer-stage\` in a `finally` block, and prints the output size and SHA-256 hash.

### Per-User Installation, Zero-Admin Auto-Tracking & Atomic Rollback (`InstallerEngine`)

- **Zero-UAC install & data layout:**
  - Application binaries: `%LOCALAPPDATA%\Programs\CClean\CClean.exe` (extracted atomically via `.part` staging + `File.Move`, deleting any stray `portable.marker` so `CClean.exe` runs in `InstalledDesktop` mode) and `%LOCALAPPDATA%\Programs\CClean\Uninstall-CClean.exe` (self-copy of `C-Clean-Setup.exe`).
  - User data directory: `%LOCALAPPDATA%\CClean\` (`cclean.db`, `settings.json`, `logs\`).
- **Native COM shortcuts (`NativeShortcutCreator`):** Creates Start Menu (`%APPDATA%\Microsoft\Windows\Start Menu\Programs\C-Clean.lnk`) and optional Desktop (`%USERPROFILE%\Desktop\C-Clean.lnk`) shortcuts directly via COM `IShellLinkW` and `IPersistFile`.
- **Zero-Admin Auto-Tracking (`WindowsUserRunRegistryBoundary` + optional `WindowsScheduledTaskBoundary`):**
  - **Primary logon trigger (zero Admin required):** Registers `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` value `CClean-AutoHealthCheck` (`AutoStartRunValueName`) set to `"<installDir>\CClean.exe" --background-check` (`BuildAutoStartRunCommand`). `BackgroundHealthCheckService`'s 24-hour throttle ensures quick reboots exit immediately without redundant scans or notifications.
  - **Optional periodic refresh (best-effort, non-fatal):** Attempts to register a `<TimeTrigger>`-only (`Interval = P3D`, `StopAtDurationEnd = false`, `StartBoundary = 2026-01-01T00:00:00`, zero `<LogonTrigger>`) scheduled task (`CClean-AutoHealthCheck`) via `schtasks.exe` (`InteractiveToken`, `LeastPrivilege`, `Hidden = true`, `DisallowStartIfOnBatteries = false`, `ExecutionTimeLimit = PT3M`, `MultipleInstancesPolicy = IgnoreNew`). If unelevated `schtasks.exe` returns `Access is denied` or fails (`InvalidOperationException`, `UnauthorizedAccessException`, `Win32Exception`, `IOException`), the installer logs a trace warning and succeeds without rolling back.
  - **Recorded mode (`AutoTrackingModes`):** Reports `AutoStartRunRegistered`, `ScheduledTaskRegistered`, and `AutoTrackingMode` (`"HkcuRun+ScheduledTask"`, `"HkcuRun"`, or `"None"`) on `InstallOperationResult` and persists `AutoTrackingMode` to the `HKCU` Uninstall key.
- **Apps & Features registration (`WindowsUninstallRegistryBoundary`):** Registers `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\CClean` with `DisplayName` (`C-Clean`), `DisplayVersion` (`4.1.1`), `Publisher` (`Fady Ashraf`), `InstallLocation`, `DisplayIcon`, `UninstallString` (`"<installDir>\Uninstall-CClean.exe" --uninstall`), `QuietUninstallString` (`"<installDir>\Uninstall-CClean.exe" --uninstall --silent`), `EstimatedSize`, `NoModify = 1`, `NoRepair = 1`, and `AutoTrackingMode`.
- **Atomic rollback & data-preserving uninstall:** Any fatal failure or cancellation during install rolls back in reverse order: `HKCU` uninstall key -> optional scheduled task -> `HKCU\...\Run` entry -> shortcuts -> copied executables -> newly created empty folders. Uninstalling removes both `HKCU\...\Run` and the optional scheduled task (best-effort, never failing uninstall if `schtasks.exe` denies access), plus shortcuts, uninstall registry key, and binaries, while **preserving `%LOCALAPPDATA%\CClean\` by default** unless `--purge-data` (or the UI checkbox) is explicitly selected; `ValidatePurgeTarget` refuses drive roots, `%TEMP%`, `Users`, and protected system/profile folders.

### Installer CLI Flags (`InstallerCliOptions`)

Value options accept `--flag <path>` or `--flag=<path>`. In `--silent` mode, the installer exits `0` on success and `1` on failure or invalid arguments:

| Flag | Description |
|---|---|
| `--silent` | Runs install or uninstall headlessly without showing `SetupWindow`. |
| `--uninstall` | Runs uninstall mode (also inferred automatically when launched as `Uninstall-CClean.exe` or any executable name containing `Uninstall`). |
| `--purge-data` | Permanently deletes the data directory (`%LOCALAPPDATA%\CClean\` or `--data-dir`) during uninstall. |
| `--install-dir <path>` | Overrides the install directory (default `%LOCALAPPDATA%\Programs\CClean`). |
| `--data-dir <path>` | Overrides the user data directory (default `%LOCALAPPDATA%\CClean`). |
| `--desktop-shortcut` / `--no-desktop-shortcut` | Enables (default) or disables Desktop shortcut creation. |
| `--skip-shortcuts` | Skips both Start Menu and Desktop shortcut creation/removal. |
| `--skip-task` | Skips auto-tracking registration/removal (`HKCU\...\Run` entry and optional `CClean-AutoHealthCheck` scheduled task). |
| `--skip-registry` | Skips `HKCU\...\Uninstall\CClean` registration/removal. |

```powershell
# Silent per-user install without Desktop shortcut
.\dist\C-Clean-Installer\C-Clean-Setup.exe --silent --no-desktop-shortcut

# Silent uninstall preserving user data (cclean.db, settings.json, logs)
& "$env:LOCALAPPDATA\Programs\CClean\Uninstall-CClean.exe" --uninstall --silent
```

## Laptop Care Suite Installer & USB Toolkit (`Laptop-Care-Suite-Setup.exe`)

`src/Cclean.SuiteInstaller` provides a bilingual (`عربي | EN`, dynamic RTL/LTR `FlowDirection`) 100% offline, zero-UAC WPF setup orchestrator (`Laptop-Care-Suite-Setup.exe`, `v4.1.1`) for installing **C-Clean (`v4.1.1`)** and/or **Battery Doctor (`v2.0.1`)** in one click.

### Offline Payload Lookup & Execution (`SuiteInstallerEngine`)

- **Payload resolution order** for `C-Clean-Setup.exe` and `Battery-Doctor-Setup.exe`:
  1. Explicit CLI override (`--cclean-setup` / `--battery-doctor-setup`).
  2. `<SuiteBaseDirectory>\Installers\<SetupExe>`.
  3. `<SuiteBaseDirectory>\<SetupExe>` beside `Laptop-Care-Suite-Setup.exe`.
  4. Optional embedded manifest resources (`Cclean.SuiteInstaller.Payloads.C-Clean-Setup.exe` / `Cclean.SuiteInstaller.Payloads.Battery-Doctor-Setup.exe`) when compiled with `-p:EmbedSuitePayloads=true` and payload path MSBuild properties (extracted to a temporary file and deleted in a `finally` block).
- **Bounded silent execution (`WindowsSuiteProcessRunner`):** Runs each selected child installer with `--silent`, forwards shortcut/directory/skip options, enforces a 5-minute timeout per installer (killing the child process tree on timeout or cancellation), locks window close while installing, and offers **Launch C-Clean** / **Launch Battery Doctor** buttons on completion.

### Suite Installer CLI Flags (`SuiteCliOptions`)

Value flags accept `--flag <value>` or `--flag=<value>`. In `--silent` mode, exits `0` only if every selected app succeeds and `1` otherwise:

| Flag | Description |
|---|---|
| `--silent` | Runs selected child installers headlessly without showing `SuiteWindow`. |
| `--apps <list>` | Comma-separated subset of `cclean` (`c-clean`) and/or `battery-doctor` (`batterydoctor`). Defaults to both. |
| `--cclean-setup <path>` / `--battery-doctor-setup <path>` | Explicit child installer `.exe` paths. |
| `--cclean-install-dir <path>` / `--cclean-data-dir <path>` | Forwarded to `C-Clean-Setup.exe` as `--install-dir` / `--data-dir`. |
| `--battery-doctor-install-dir <path>` / `--battery-doctor-data-dir <path>` | Forwarded to `Battery-Doctor-Setup.exe` as `--install-dir` / `--data-dir`. |
| `--desktop-shortcut` / `--no-desktop-shortcut` | Enables (default) or disables Desktop shortcuts for selected apps. |
| `--skip-shortcuts`, `--skip-task`, `--skip-registry` | Forwarded directly to each selected child installer. |

```powershell
# Silent 1-click install of C-Clean only using staged Installers\ payload
.\Laptop-Care-Suite-Setup.exe --silent --apps cclean --no-desktop-shortcut
```

### Building & Staging the Unified USB Toolkit (`scripts/build-usb-toolkit.ps1`)

`scripts/build-usb-toolkit.ps1` runs `scripts/publish-usb.ps1`, `scripts/build-installer.ps1`, and publishes `src/Cclean.SuiteInstaller`, then stages C-Clean and Battery Doctor artifacts into a single ready-to-copy USB folder (preserving existing `C-Clean-Data\` and `Battery-Doctor-Data\` folders on re-sync):

```powershell
# Default paths: -OutputDir E:\USB-Toolkit, -BatteryDoctorDistDir E:\Projects\battery-doctor\dist
.\scripts\build-usb-toolkit.ps1

# Override paths for another workstation or USB drive (or reuse existing dist\ builds with -SkipBuild)
.\scripts\build-usb-toolkit.ps1 -OutputDir D:\USB-Toolkit -BatteryDoctorDistDir D:\Projects\battery-doctor\dist -SkipBuild
```

Script parameters:

| Flag | Default | Description |
|---|---|---|
| `-OutputDir <path>` | `E:\USB-Toolkit` | Destination folder for the unified USB toolkit. Refuses targeting or residing inside `-BatteryDoctorDistDir` (or its parent repo root). |
| `-BatteryDoctorDistDir <path>` | `E:\Projects\battery-doctor\dist` | Read-only source directory containing `Battery-Doctor-Installer\Battery-Doctor-Setup.exe` and `Battery-Doctor-USB\Battery-Doctor-Portable.exe`. |
| `-Configuration <name>` | `Release` | MSBuild configuration used when building C-Clean projects. |
| `-SkipBuild` | Off (`$false`) | Skips rebuilding C-Clean artifacts and stages from existing `dist\` outputs. |

Staged USB toolkit layout:

```text
E:\USB-Toolkit\
├── Laptop-Care-Suite-Setup.exe
├── README-AR-EN.txt                        # UTF-8 (with BOM) Arabic/English quick-start guide
├── Installers\
│   ├── C-Clean-Setup.exe
│   └── Battery-Doctor-Setup.exe
└── Portable\
    ├── C-Clean-USB\
    │   ├── C-Clean-Portable.exe
    │   ├── *.dll                           # Co-located native DLLs (0 MB free on C:\ boot)
    │   ├── portable.marker                 # Forces Portable USB Mode
    │   └── C-Clean-Data\
    │       └── logs\
    └── Battery-Doctor-USB\
        ├── Battery-Doctor-Portable.exe
        └── Battery-Doctor-Data\
            ├── reports\
            └── tmp\
```

## Safety and TOCTOU Architecture

Every deletion candidate (in both CLI and Portable modes) and every CLI tool command passes through layered defenses in `PathGuard`, `HardProtectedPaths`, `FileAttributeFlags`, `WindowsFileSystemBoundary`, and `PlanExecutor`:

- **Strict path syntax and root containment:** `PathGuard.ValidatePath` rejects empty or null-containing paths, leading/trailing whitespace, UNC/device prefixes (`\\`, `//`), paths without an explicit local drive root, NTFS alternate data streams (`:` after index 1), empty segments, `.` / `..` segments, and segments ending with `.` or space. Targets must reside on `targetDrive` and be strict descendants of an allowlisted delete root (`SafetyPolicy.IsStrictlyInsideAllowedRoot`).
- **Reparse-point ancestor walks and `GetFinalPathNameByHandleW` canonical check:** Raw Win32 attributes (`GetFileAttributesW`) are inspected on the target and every ancestor directory below the drive root for `0x00000400` (`FILE_ATTRIBUTE_REPARSE_POINT`). `WindowsFileSystemBoundary.TryResolveFinalPath` then opens a zero-access metadata handle (`CreateFileW` with `dwDesiredAccess: 0`, `FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_NO_RECALL`, intentionally omitting `FILE_FLAG_OPEN_REPARSE_POINT`) and calls `GetFinalPathNameByHandleW` (`VOLUME_NAME_DOS`). If the resolved canonical path diverges from the normalized long path (`GetLongPathNameW`) or fails static policy checks, it is hard-rejected (`RejectedReparsePoint` / `RejectedProtectedPath`).
- **OneDrive / cloud placeholder recall prevention:** Before opening any handle, querying file metadata, reading version info, registering files with Restart Manager, or reading file contents, raw attributes are checked against `OfflineMask` (`0x00001000`) | `RecallOnOpenMask` (`0x00040000`) | `RecallOnDataAccessMask` (`0x00400000`). Matching entries are skipped during scanning and rejected (`RejectedCloudPlaceholder`) during planning and execution so the Cloud Files filter driver (`cldflt`) cannot trigger silent network hydration.
- **Immutable Hard-Protected Red Lines (`HardProtectedPaths`):** Evaluated case-insensitively after stripping Win32 trailing dots and spaces (`NormalizeWin32Segment`), unconditionally blocking deletion of:
  - Drive roots (`C:\`, etc.) and any depth-1 directory on `targetDrive` outside an allowlisted root.
  - `\Program Files` and `\Program Files (x86)`.
  - `\Windows\WinSxS`, `\Windows\Installer`, `\Windows\System32`, `\Windows\SysWOW64`, `\Windows\Boot`, and `\Windows\servicing`.
  - Personal user profile subtrees matching `\Users\<user>\<folder>` for: `Downloads`, `Desktop`, `Documents`, `Pictures`, `Videos`, `Music`, `Saved Games`, `Favorites`, `Contacts`, and any `OneDrive*` directory.
  - Protected application paths anywhere in a path: `Claude-Data`, `Telegram Desktop`, `WhatsApp`, any segment starting with `5319275A.WhatsAppDesktop` (WhatsApp Desktop MSIX package), consecutive segments `.gemini\antigravity-cli`, consecutive segments `MobileSync\Backup` (Apple iPhone/iPad backups), any `com.lveditor.draft` segment, and any `Projects` segment beneath `CapCut` (`CapCut\...\Projects`).
  - **33 browser credential, cookie, session, history, bookmark, preference, and extension segments (`ProtectedBrowserDataSegments`):**
    `Cookies`, `Cookies-journal`, `Login Data`, `Login Data For Account`, `Login Data-journal`, `Web Data`, `Web Data-journal`, `History`, `History-journal`, `Bookmarks`, `Bookmarks.bak`, `Favicons`, `Favicons-journal`, `Local Storage`, `Session Storage`, `IndexedDB`, `Preferences`, `Secure Preferences`, `Extensions`, `Extension State`, `Local Extension Settings`, `Sync Extension Settings`, `Sessions`, `key4.db`, `logins.json`, `cookies.sqlite`, `cookies.sqlite-wal`, `cookies.sqlite-shm`, `places.sqlite`, `places.sqlite-wal`, `places.sqlite-shm`, `formhistory.sqlite`, `cert9.db`.
  - **Chromium profile structural allowlist:** Any path containing `Chrome\User Data`, `Edge\User Data`, `Brave-Browser\User Data`, or `Vivaldi\User Data` is hard-protected unless it is a strict descendant of one of the disposable cache subdirectories (`Cache\Cache_Data`, `System Cache\Cache_Data`, `Service Worker\CacheStorage`, `Code Cache`, `GPUCache`, `DawnCache`, `DawnGraphiteCache`, `DawnWebGPUCache`, `GrShaderCache`, `ShaderCache`).
  - **Opera profile structural allowlist:** Any path containing `Opera Software` (covering both `%APPDATA%\Opera Software` and `%LOCALAPPDATA%\Opera Software`) is hard-protected unless it is a strict descendant of the same disposable cache subdirectories (including `System Cache\Cache_Data`).
  - **Firefox profile structural allowlist:** Any path containing `Mozilla\Firefox\Profiles` is hard-protected unless it is a strict descendant of `cache2`.
  - **Discord settings protection:** Any path containing `discord` followed by `settings.json` (`discord\...\settings.json`).
  - **Non-standard `C:\` root directories:** Any subtree under a `C:\` top-level directory outside `$Recycle.Bin`, `Config.Msi`, `Documents and Settings`, `OneDriveTemp`, `PerfLogs`, `Program Files`, `Program Files (x86)`, `ProgramData`, `Recovery`, `System Volume Information`, `Users`, and `Windows` (`StandardWindowsRootDirectoryNames`), unless strictly inside an allowlisted delete root.
- **Pre-delete snapshot verification and bottom-up directory removal:**
  - Files must match planned entry kind, byte size, and `LastWriteTimeUtc` (within 1 ms tolerance); changed files are skipped (`SkippedModified`). Full `PathGuard.ValidatePath` re-runs immediately before `File.Delete`. Locked files are recorded as `SkippedLocked`.
  - Directories undergo full tree inspection (`InspectDirectoryTree`) rejecting nested hard-protected paths, reparse points, cloud placeholders, or inaccessible subdirectories, and verifying total bytes, file count, directory write time, and `MaxDescendantWriteTimeUtc` against the plan. Deletion proceeds bottom-up using single-file deletes and non-recursive `Directory.Delete(..., recursive: false)`, re-running `PathGuard.ValidatePath` before each removal.
- **Trusted-config-only policy in CLI `apply`:** `plan.json` is treated as untrusted input. `PlanExecutor` builds `SafetyPolicy` exclusively from the local configuration file (`SafetyPolicy.FromConfig(trustedConfig)`). Tool commands must match a trusted `toolCommandRules` entry by `ruleId` (case-insensitive) and exact ordinal equality on both `executable` and `arguments`; mismatches are hard-rejected (`RejectedTamperedCommand`, exit code `3`). Live `blockedByProcesses` are re-checked immediately before launching any command (5-minute execution timeout, `UseShellExecute = false`).
- **Manual-gated `wsl` tier:** `cclean plan --tier wsl` inspects `%USERPROFILE%\.wslconfig`, checks active WSL/Docker processes (`wsl`, `wslhost`, `wslservice`, `vmmem`, `vmmemWSL`, `Docker Desktop`, `com.docker.backend`, `com.docker.build`), and measures known Docker/WSL `.vhdx` files under `%LOCALAPPDATA%`. When `networkingMode=mirrored` is detected in `.wslconfig`, it emits an explicit warning that `wsl --shutdown` resets mirrored host-loopback bindings, VPN routes, and active containers until WSL and Docker Desktop are restarted cleanly (and also warns on `dnsTunneling=true` or active WSL/Docker processes).

## CLI Usage (`cclean.exe`)

The CLI (`src/Cclean.Cli`) separates disk analysis from cleanup execution across four stages:

1. **`scan`** captures folder-size snapshots into SQLite (native filesystem traversal or WizTree CSV import).
2. **`drift`** diffs snapshots to highlight uncovered growth in bytes and file/directory counts, while suppressing pass-through parent noise.
3. **`plan`** evaluates configured rules against live filesystem attributes and running processes to produce a reviewable JSON cleanup plan.
4. **`apply`** executes a plan against trusted local configuration with pre-delete TOCTOU checks and writes a JSON audit report.

### Commands and Flags

```text
cclean scan  [--wiztree-csv <path>] [--root <path>] [--depth <n>] [--db <path>] [--config <path>] [--machine <name>]
cclean drift [--since <days|snapshot-id>] [--out <drift.md>] [--db <path>] [--config <path>] [--machine <name>]
cclean plan  --tier safe|dev|wsl [--out <plan.json>] [--config <path>] [--machine <name>]
cclean apply <plan.json> [--audit-out <path>] [--config <path>] [--machine <name>]
cclean --help
```

Running `cclean` with no arguments, `cclean help`, or passing `--help` / `-h` prints usage and exits with code `0`.

#### Common Options

| Flag | Commands | Description |
|---|---|---|
| `--config <path>` | `scan`, `drift`, `plan`, `apply` | Path to configuration JSON. Defaults to `<AppContext.BaseDirectory>\cclean.config.json` (never auto-loaded from CWD). |
| `--machine <name>` | `scan`, `drift`, `plan`, `apply` | Overrides `Environment.MachineName` when selecting a profile from `machines` (case-insensitive). |
| `--db <path>` | `scan`, `drift` | Explicit SQLite snapshot database path. Overrides the default off-`C:\` path. |

#### `scan`

Captures a folder-usage snapshot into SQLite (`snapshots` and `folder_entries` tables).

| Flag | Description |
|---|---|
| `--wiztree-csv <path>` | Import a WizTree UTF-8 CSV export (`source = "wiztree-csv"`, requiring `File Name` and `Size` columns) instead of traversing the filesystem (`source = "filesystem"`). |
| `--root <path>` | Override the scan root directory (defaults to config `targetDrive`). |
| `--depth <n>` | Positive integer (`>= 1`) maximum folder depth to store (defaults to config `scanDepth`). Paths in `knownScanRoots` and their ancestors are always recorded regardless of depth. |

Native traversal skips reparse points, cloud placeholders, and inaccessible directories without aborting the scan.

#### `drift`

Compares the latest snapshot against a baseline snapshot and writes a Markdown report to stdout.

| Flag | Description |
|---|---|
| `--since <selector>` | Baseline selector. Omitted: immediately preceding snapshot (or single-snapshot summary when only 1 snapshot exists). Accepts `<days>d`, `id:<n>`, `#<n>`, or a positive integer (matched as snapshot ID first, then day lookback). |
| `--out <drift.md>` | Optional path to write the Markdown report (UTF-8 without BOM). |

Drift reports suppress pass-through parent folders when a single descendant accounts for at least 90% of that parent's growth, and classify folders against configured `ageDeleteRules`, `toolCommandRules` (`coveredPaths`), and `reportOnlyRules`.

#### `plan`

Generates a `CleanupPlan` (`schemaVersion: 1`) without deleting files or running commands.

| Flag | Description |
|---|---|
| `--tier safe\|dev\|wsl` | **Required.** Selects the planning tier (case-insensitive). |
| `--out <plan.json>` | Optional path to write the JSON plan (UTF-8 without BOM) for later execution by `apply`. |

Tier behavior:

- **`safe`**: Evaluates `ageDeleteRules` with `tier: "safe"` and collects `reportOnlyRules` plus any non-standard top-level directories on `targetDrive` (`ruleId: "unknown-root-dir"`). No tool commands or WSL steps.
- **`dev`**: Evaluates both `safe` and `dev` `ageDeleteRules`, collects `reportOnlyItems`, and evaluates `toolCommandRules` against live running processes (marking each command `Ready` or `Blocked`).
- **`wsl`**: Advisory-only. Emits empty `ageDeleteItems`, `toolCommandItems`, and `reportOnlyItems`, and populates `wslManualSteps` with `mode: "ManualGated"` steps (`wsl-preflight-review`, `docker-manual-audit`, `vhdx-manual-compaction`). Never schedules automated deletions or `wsl --shutdown`.

#### `apply`

Executes a saved plan file and writes an `ApplyAuditReport` (`schemaVersion: 1`).

| Argument / Flag | Description |
|---|---|
| `<plan.json>` | **Required** positional path to the plan JSON generated by `cclean plan`. |
| `--audit-out <path>` | Optional audit JSON output path. Defaults to `<stateDirectory>\audit-<yyyyMMdd-HHmmss>.json`, where `<stateDirectory>` is the parent directory of the resolved default database path (or `<AppContext.BaseDirectory>\.cclean-state`). |

`reportOnlyItems` and `wslManualSteps` are never executed or modified during `apply`; their counts are recorded as `reportOnlySkippedCount` and `wslManualStepsSkippedCount`.

#### Typical CLI Workflow

```powershell
# 1. Capture baseline and subsequent snapshots
cclean scan
cclean scan --wiztree-csv .\exports\c-drive.csv

# 2. Inspect growth since 7 days ago or a specific snapshot ID
cclean drift --since 7d --out .\drift.md
cclean drift --since id:1

# 3. Generate and inspect a plan, then apply it
cclean plan --tier safe --out .\safe-plan.json
cclean apply .\safe-plan.json --audit-out .\safe-audit.json
```

### Exit Codes

| Code | Constant | Meaning |
|---|---|---|
| `0` | `ExitSuccess` | Command succeeded, including non-fatal skips (`SkippedNotFound`, `SkippedLocked`, `SkippedModified`, `SkippedBlockedInPlan`, `SkippedBlockedByProcess`), non-zero tool command exits (recorded as `CommandFailed` in `toolCommandOutcomes` / `commandsFailedCount`), and help output. |
| `1` | `ExitRuntimeError` | Runtime storage or I/O failure (`SqliteException`, `IOException`, `UnauthorizedAccessException`, `Win32Exception`). |
| `2` | `ExitUsageError` | Invalid CLI usage, configuration, input schema, or missing required input/snapshot (`ArgumentException`, `InvalidDataException`, `JsonException`, `FileNotFoundException`, `DirectoryNotFoundException`, `InvalidOperationException`). |
| `3` | `ExitGuardrailRejection` | One or more planned items were hard-rejected during `apply` (`hasHardRejections: true` — `RejectedByGuardrail` or `RejectedTamperedCommand`). |

### Multi-Machine Configuration

Configuration is loaded from `--config <path>` or `<AppContext.BaseDirectory>\cclean.config.json` (CWD is intentionally ignored so untrusted directories cannot hijack `SafetyPolicy`). All keys use camelCase JSON matching `RawCcleanConfig`.

#### Top-Level Schema

| Key | Type | Description |
|---|---|---|
| `schemaVersion` | `int` | Must be `1`. |
| `targetDrive` | `string` | Local drive root to scan and constrain deletions to (e.g. `"C:\\"`). |
| `scanDepth` | `int` | Default maximum snapshot folder depth (`>= 1`). |
| `machines` | `object` | Map of machine name (matched case-insensitively against `Environment.MachineName` or `--machine`) to `{ "profileName": string, "devCacheRoot": string }`. |
| `defaultMachine` | `object` | Fallback `{ "profileName": string, "devCacheRoot": string }` used when the current machine is not listed in `machines`. |
| `knownScanRoots` | `string[]` | Directories always recorded in snapshots regardless of `scanDepth`. |
| `activeDevProcesses` | `string[]` | Deduplicated list of dev process names (without `.exe`) loaded into configuration. Per-command blocking is controlled by each rule's `blockedByProcesses`. |
| `ageDeleteRules` | `object[]` | File/directory age-based cleanup rules (`id`, `tier`: `"safe"`\|`"dev"`, `root`, `targetKind`: `"File"`\|`"Directory"`, optional `nameRegex`, `requiredChildFile`, `emptyOnly`, `globPattern`, `globPatterns`, `minAgeHours`). |
| `toolCommandRules` | `object[]` | Allowlisted CLI maintenance commands (`id`, `tier`: `"safe"`\|`"dev"`, `executable`, `arguments`, `blockedByProcesses`, `coveredPaths`). Evaluated in `dev` tier plans and executed during `apply` when `Ready` and unblocked. |
| `reportOnlyRules` | `object[]` | Advisory-only paths (`id`, `path`, `reason`) reported in `drift` and `plan`, never deleted by `apply`. |

#### Environment Variable Tokens

`ConfigLoader` expands the following case-insensitive tokens in configured paths so rules require zero hardcoded usernames:

- `%USERPROFILE%`
- `%LOCALAPPDATA%`
- `%APPDATA%`
- `%TEMP%`
- `%WINDIR%`
- `%DEVCACHE%` (expanded from the resolved machine profile's `devCacheRoot`)

#### Default State Database Off `C:\`

When the matched machine profile's `devCacheRoot` starts with an existing non-`C:\` drive root (for example `D:\DevCache` or `E:\DevCache`), `cclean` stores its default SQLite database at `<devCacheRoot>\cclean\cclean.db` and default apply audit logs in `<devCacheRoot>\cclean\audit-<yyyyMMdd-HHmmss>.json`, keeping state off `C:\`. If `devCacheRoot` is on `C:\` or the drive does not exist, state falls back to `<AppContext.BaseDirectory>\.cclean-state\cclean.db`.

#### Example `cclean.config.json`

```json
{
  "schemaVersion": 1,
  "targetDrive": "C:\\",
  "scanDepth": 4,
  "machines": {
    "WORKSTATION": {
      "profileName": "Workstation",
      "devCacheRoot": "E:\\DevCache"
    },
    "LAPTOP": {
      "profileName": "Laptop",
      "devCacheRoot": "D:\\DevCache"
    }
  },
  "defaultMachine": {
    "profileName": "Default",
    "devCacheRoot": "D:\\DevCache"
  },
  "knownScanRoots": [
    "%LOCALAPPDATA%\\Temp",
    "%LOCALAPPDATA%\\CrashDumps",
    "%LOCALAPPDATA%\\Docker",
    "%LOCALAPPDATA%\\npm-cache",
    "%USERPROFILE%\\.nuget"
  ],
  "activeDevProcesses": [
    "devenv",
    "Code",
    "rider64",
    "dotnet",
    "node"
  ],
  "ageDeleteRules": [
    {
      "id": "stale-temp-files",
      "tier": "safe",
      "root": "%LOCALAPPDATA%\\Temp",
      "targetKind": "File",
      "globPatterns": ["*.tmp", "*.dmp", "*.log"],
      "minAgeHours": 48
    }
  ],
  "toolCommandRules": [
    {
      "id": "nuget-http-cache",
      "tier": "dev",
      "executable": "dotnet",
      "arguments": "nuget locals http-cache --clear",
      "blockedByProcesses": ["devenv", "rider64", "dotnet"],
      "coveredPaths": ["%LOCALAPPDATA%\\NuGet\\v3-cache", "%USERPROFILE%\\.nuget"]
    }
  ],
  "reportOnlyRules": [
    {
      "id": "windows-winsxs",
      "path": "%WINDIR%\\WinSxS",
      "reason": "Windows component store; managed exclusively by Windows servicing."
    }
  ]
}
```

### Guardrail Rejection Example (Exit Code 3)

If a `plan.json` contains a protected path, a reparse-point escape, a cloud placeholder, or a tool command whose executable/arguments do not exactly match trusted local configuration, `cclean apply` refuses the offending entries, writes the audit report, and exits with code `3`.

```powershell
cclean apply D:\DevCache\cclean\dev-plan.json --audit-out D:\DevCache\cclean\audit-20260115-103000.json
echo $LASTEXITCODE
```

Console output:

```text
cclean apply complete (dev) — Machine: WORKSTATION
  Deleted: 0 (0 B) | Locked: 0 | Skipped: 0 | Rejected: 2
  Commands: 0 executed, 0 failed | Report-only untouched: 4 | WSL manual untouched: 0
  Audit written: D:\DevCache\cclean\audit-20260115-103000.json
3
```

Audit JSON (`D:\DevCache\cclean\audit-20260115-103000.json`):

```json
{
  "schemaVersion": 1,
  "appliedAtUtc": "2026-01-15T10:30:00Z",
  "planPath": "D:\\DevCache\\cclean\\dev-plan.json",
  "machineName": "WORKSTATION",
  "tier": "Dev",
  "hasHardRejections": true,
  "deletedCount": 0,
  "bytesFreed": 0,
  "lockedEntriesCount": 0,
  "skippedCount": 0,
  "rejectedCount": 2,
  "commandsExecutedCount": 0,
  "commandsFailedCount": 0,
  "reportOnlySkippedCount": 4,
  "wslManualStepsSkippedCount": 0,
  "ageDeleteOutcomes": [
    {
      "ruleId": "stale-temp-files",
      "path": "C:\\Windows\\WinSxS\\example.tmp",
      "entryKind": "File",
      "status": "RejectedByGuardrail",
      "bytesFreed": 0,
      "lockedEntriesCount": 0,
      "details": "[RejectedProtectedPath] Path is protected by immutable denylist: C:\\Windows\\WinSxS\\example.tmp"
    }
  ],
  "toolCommandOutcomes": [
    {
      "ruleId": "nuget-http-cache",
      "executable": "dotnet",
      "arguments": "nuget locals all --clear",
      "status": "RejectedTamperedCommand",
      "exitCode": null,
      "details": "Tool command does not exactly match trusted configuration allowlist."
    }
  ]
}
```

When exit code `3` occurs, inspect `ageDeleteOutcomes` and `toolCommandOutcomes` in the audit JSON for the rejection reason, verify the integrity of the plan and target paths, and regenerate a fresh plan with `cclean plan` before re-running `apply`.

## Build, Test, and Publish

Run from the repository root:

```powershell
# Build all 7 projects in cclean.sln (TreatWarningsAsErrors enabled)
dotnet build

# Run Core/CLI (tests\Cclean.Tests) and WPF UI (tests\Cclean.Portable.Tests) xUnit suites
dotnet test

# Regenerate the multi-DPI icon asset if needed (optional, requires Python 3 + Pillow)
python scripts/generate-icon.py

# Package zero-extraction win-x64 Portable USB bundle (dist\C-Clean-USB + release .zip & .sha256)
.\scripts\publish-usb.ps1

# Build standalone offline per-user installer (dist\C-Clean-Installer\C-Clean-Setup.exe)
.\scripts\build-installer.ps1

# Build and stage unified Laptop Care Suite USB toolkit (default: E:\USB-Toolkit\)
.\scripts\build-usb-toolkit.ps1

# Publish self-contained win-x64 single-file CLI executable
dotnet publish src\Cclean.Cli\Cclean.Cli.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

CLI publishing outputs `cclean.exe` alongside `cclean.config.json` (`CopyToOutputDirectory="PreserveNewest"`) under `src\Cclean.Cli\bin\Release\net10.0\win-x64\publish\`.
