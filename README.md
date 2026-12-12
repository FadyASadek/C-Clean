# C-Clean

C-Clean v2 is a Windows `.NET 10` disk-hygiene toolkit built on a shared safety and cleanup engine (`src/Cclean.Core`) with two frontends:

- **C-Clean Portable (`C-Clean-Portable.exe`):** Pure native WPF (`net10.0-windows`) USB flash-drive Windows cleaner with zero host writes, automatic guest-machine detection, optional one-click Administrator elevation, and a live bilingual `عربي | EN` RTL/LTR interface.
- **C-Clean CLI (`cclean.exe`):** Scriptable `.NET 10` (`net10.0`) disk-hygiene and drift-detection CLI backed by SQLite (`Microsoft.Data.Sqlite` `10.0.16` in WAL mode) and source-generated `System.Text.Json`.

Both frontends enforce the same immutable path denylist (`HardProtectedPaths`), Win32 reparse-point and cloud-placeholder defenses (`PathGuard`, `WindowsFileSystemBoundary`), and pre-delete TOCTOU checks (`PlanExecutor`).

## Solution Layout

`cclean.sln` organizes the codebase into three source projects and two xUnit (`2.9.3`) test projects (`TreatWarningsAsErrors` and `Nullable` enabled across all projects):

| Path | Target Framework | Output | Role |
|---|---|---|---|
| `src/Cclean.Core/Cclean.Core.csproj` | `net10.0` | `Cclean.Core` | Shared engine: `HardProtectedPaths`, `PathGuard`, `WindowsFileSystemBoundary`, `WindowsRecycleBinBoundary`, `WindowsSystemEnvironmentBoundary`, SQLite `SnapshotStore`, `DriftAnalyzer`, `PlanGenerator`, `PlanExecutor`, `PortableCatalogBuilder`, `PortableCleanupEngine`, `PortableStorageManager`, `LocalizationCatalog`, and source-generated `CcleanJsonContext` (reflection serialization disabled, trim analyzer enabled). |
| `src/Cclean.Cli/Cclean.Cli.csproj` | `net10.0` | `cclean.exe` | CLI frontend (`scan`, `drift`, `plan`, `apply`). Copies root `cclean.config.json` with `CopyToOutputDirectory="PreserveNewest"`. |
| `src/Cclean.Portable/Cclean.Portable.csproj` | `net10.0-windows` (`UseWPF=true`) | `C-Clean-Portable.exe` | Native WPF portable USB cleaner UI (`MainWindow.xaml`, `MainViewModel`, `LocalizationService`). Reflection JSON serialization disabled; zero WebView2/Edge dependency. |
| `tests/Cclean.Tests/Cclean.Tests.csproj` | `net10.0` | Test assembly | Core and CLI tests covering junction escapes, TOCTOU swaps, cloud placeholders, locked files, browser/consumer safety, `C:\`-scoped Recycle Bin, multi-machine config, drift/WSL, and portable storage/localization. |
| `tests/Cclean.Portable.Tests/Cclean.Portable.Tests.csproj` | `net10.0-windows` (`UseWPF=true`) | Test assembly | WPF ViewModel, `FlowDirection` RTL/LTR switching, and portable UI workflow tests. |

Repository root utilities:

- `scripts/publish-usb.ps1`: Builds and packages `C-Clean-Portable.exe` and its `C-Clean-Data\logs\` folder for USB deployment.
- `cclean.config.json`: Default multi-machine configuration file bundled with `Cclean.Cli`.

## Prerequisites

- **Runtime OS:** Windows. Native safety and system boundaries invoke Win32 APIs directly:
  - `kernel32.dll`: `GetFileAttributesW`, `GetFileAttributesExW`, `CreateFileW`, `GetFinalPathNameByHandleW`, `GetLongPathNameW`.
  - `advapi32.dll`: `OpenProcessToken`, `GetTokenInformation` (elevation check), `OpenSCManagerW`, `OpenServiceW`, `QueryServiceStatus` (read-only `wuauserv` check).
  - `shell32.dll`: `SHQueryRecycleBinW`, `SHEmptyRecycleBinW` (strictly scoped to `C:\`).
- **Target PCs (published binaries):** No `.NET` runtime installation and no WebView2/Edge runtime required when published self-contained for `win-x64`.
- **Build from source:** .NET 10 SDK (`net10.0` and `net10.0-windows` WPF targeting).

## Portable USB Cleaner (`C-Clean-Portable.exe`)

`src/Cclean.Portable` compiles to a native WPF single-file executable (`AssemblyName`: `C-Clean-Portable`) designed to run directly off a USB flash drive on any Windows PC without installation or configuration files.

### Packaging for USB (`scripts/publish-usb.ps1`)

Run from the repository root in PowerShell:

```powershell
# Default output: .\dist\C-Clean-USB (Release, self-contained win-x64 single-file)
.\scripts\publish-usb.ps1

# Package directly to a mounted USB drive
.\scripts\publish-usb.ps1 -OutputDir E:\C-Clean-USB

# Build Debug or preserve existing top-level .exe/.pdb/.dll files in OutputDir
.\scripts\publish-usb.ps1 -OutputDir .\dist\C-Clean-USB -Configuration Debug -SkipClean
```

Script parameters:

| Flag | Default | Description |
|---|---|---|
| `-OutputDir <path>` | `<repo-root>\dist\C-Clean-USB` | Target directory for the USB package. Rejects empty/whitespace values or paths pointing to an existing file. |
| `-Configuration <name>` | `Release` | MSBuild configuration passed to `dotnet publish -c`. |
| `-SkipClean` | Off (`$false`) | Skips removing existing top-level `.exe`, `.pdb`, and `.dll` files in `-OutputDir` before publishing. When omitted, only those top-level binary extensions are cleared; an existing `C-Clean-Data\` directory is preserved. |

Under the hood, `scripts/publish-usb.ps1` runs:

```powershell
dotnet publish src\Cclean.Portable\Cclean.Portable.csproj `
  -c <Configuration> -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none `
  -p:DebugSymbols=false `
  -o <OutputDir>
```

Resulting USB folder layout:

```text
<OutputDir>\
├── C-Clean-Portable.exe
└── C-Clean-Data\
    ├── settings.json                      # Created when toggling language (schemaVersion: 1)
    └── logs\
        └── audit-<yyyyMMdd-HHmmss>.json   # Created after each cleanup run (schemaVersion: 1)
```

Copy the entire `<OutputDir>` folder to a USB drive and double-click `C-Clean-Portable.exe` on any guest Windows machine.

### Zero Host Footprint & Read-Only USB Fallback

`PortableStorageManager` anchors all portable state to the directory containing the running executable (`Environment.ProcessPath`, falling back to `AppContext.BaseDirectory`):

- **Preferences:** `./C-Clean-Data/settings.json` (`PortableSettings` JSON: `schemaVersion: 1`, `languageCode: "en" | "ar"`).
- **Cleanup Audit Logs:** `./C-Clean-Data/logs/audit-<yyyyMMdd-HHmmss>.json` (`PortableCleanAuditReport` JSON, UTF-8 without BOM; appends `-1`, `-2`, ... if a timestamped file already exists).
- **Read-Only USB Fallback:** If the USB drive is write-protected or denies writes (`UnauthorizedAccessException` or `IOException`), `TrySaveSettings` and `TrySaveAuditReport` fall back to in-memory storage (`IsReadOnlyFallback = true`), switch the header badge to `Read-Only USB (Zero Host Writes)` / `فلاشة للقراءة فقط (دون كتابة على الجهاز)`, and write nothing to `C:\` or the guest PC.
- **No External Tool Execution:** `PortableCleanupEngine` wires `NoOpToolCommandRunner`, so portable mode never spawns external package-manager CLIs.

### Guest Machine Auto-Detection & Optional Elevation

- **Automatic Environment Resolution:** `WindowsSystemEnvironmentBoundary` resolves the guest system drive from `Environment.SystemDirectory` (falling back to `C:\`), reads live capacity via `DriveInfo`, and builds cleanup rules dynamically from the active user's environment variables (`USERPROFILE`, `LOCALAPPDATA`, `APPDATA`, `TEMP`/`TMP`, `WINDIR`/`SystemRoot`, `ProgramData`/`ALLUSERSPROFILE`) with zero machine-specific config.
- **Standard Mode by Default:** Launches without requiring a UAC prompt, cleaning user-scoped temporary files, crash reports, browser caches, app/thumbnail caches, and optional `C:\` Recycle Bin or detected developer caches.
- **Optional One-Click Elevation:** When unelevated, the header shows **Restart as Administrator** (`ElevateCommand` -> `WindowsElevationLauncher.TryRestartElevated`, relaunching `Environment.ProcessPath` with `UseShellExecute = true` and `Verb = "runas"`). Running elevated unlocks `%WINDIR%\Temp`, `%ProgramData%\Microsoft\Windows\WER`, and **Windows Update Download Cache** (`windows-update-cache`). If the UAC prompt is cancelled (Win32 error `1223`), the window stays open in Standard Mode with an inline status notice.

### Guided Workflow & Bilingual `عربي | EN` Switcher

- **3-Step UI Workflow (`MainWindow.xaml` / `MainViewModel`):** `1. Safe Scan` -> `2. Review` (live reclaimable totals, per-category status badges, and checkboxes) -> `3. Clean` -> summary card displaying space freed, updated `C:\` free space, deleted/locked-skipped counts, and the USB audit log path. Active scans and cleanups support cancellation (`CancelCommand`).
- **Live Bilingual Switcher:** Initial language is resolved by `PortableLanguageParser.Resolve` in order: saved `C-Clean-Data/settings.json` -> `CultureInfo.CurrentUICulture.TwoLetterISOLanguageName` -> English (`"en"`). Clicking **`عربي`** or **`EN`** in the header updates `LocalizationService` immediately and persists the choice to `settings.json` when writable.
- **Dynamic RTL/LTR Layout:** `MainWindow` binds `FlowDirection` to `LocalizationService.RootFlowDirection` (`RightToLeft` for Arabic, `LeftToRight` for English). Drive roots (`C:\`), the application title, the language toggle, audit file paths, percentages, and numeric size badges remain pinned to `FlowDirection="LeftToRight"`, and embedded Latin/numeric tokens in Arabic formatted strings are wrapped with Unicode LTR isolate marks (`\u2066...\u2069`).

### Consumer & Optional Developer Cleanup Catalog

`PortableCatalogBuilder` builds 10 categories (`PortableCategoryIds`). Every file-rule category executes through `PlanGenerator` (`PlanTier.Safe`) and `PlanExecutor`, inheriting full `HardProtectedPaths` and TOCTOU verification.

#### Checked by Default

| Category ID | Targets & Rules | Elevation / Live Guards |
|---|---|---|
| `temp-files` | `%TEMP%` (or `%TMP%`) and `%LOCALAPPDATA%\Temp`: unlocked files and empty directories (`minAgeHours: 24`), plus Visual Studio installer temp folders matching `^[a-z0-9]{8}\.[a-z0-9]{3}$` containing `vs_installer.exe` (`minAgeHours: 6`). When elevated, also includes `%WINDIR%\Temp` (files and empty directories, `minAgeHours: 24`). | Runs in Standard Mode; `%WINDIR%\Temp` added when elevated. |
| `crash-reports` | `%LOCALAPPDATA%\CrashDumps` (`*.dmp`, `*.hdmp`, `*.mdmp`, `minAgeHours: 24`) and `%LOCALAPPDATA%\Microsoft\Windows\WER\{ReportArchive, ReportQueue}`. When elevated, also includes `%ProgramData%\Microsoft\Windows\WER\{ReportArchive, ReportQueue}`. | Runs in Standard Mode; `%ProgramData%\...\WER` added when elevated. |
| `browser-chrome` | `%LOCALAPPDATA%\Google\Chrome\User Data\<Default\|Profile *>` — strictly the 7 disposable cache leaves: `Cache\Cache_Data`, `Code Cache`, `GPUCache`, `Service Worker\CacheStorage`, `DawnCache`, `DawnGraphiteCache`, `DawnWebGPUCache`. | Hidden when Chrome is absent (`HideWhenAbsent`). Skipped and marked `BrowserRunning` if `chrome` is running. |
| `browser-edge` | `%LOCALAPPDATA%\Microsoft\Edge\User Data\<Default\|Profile *>` — same 7 disposable cache leaves only. | Hidden when Edge is absent. Skipped and marked `BrowserRunning` if `msedge` is running. |
| `browser-brave` | `%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data\<Default\|Profile *>` — same 7 disposable cache leaves only. | Hidden when Brave is absent. Skipped and marked `BrowserRunning` if `brave` is running. |
| `browser-firefox` | `%LOCALAPPDATA%\Mozilla\Firefox\Profiles\<profile>\cache2` only. | Hidden when Firefox is absent. Skipped and marked `BrowserRunning` if `firefox` is running. |
| `app-caches` | Per-app groups:<br>• `discord`: `%APPDATA%\discord\{Cache\Cache_Data, Code Cache, GPUCache, DawnCache}` (`settings.json` hard-protected)<br>• `spotify`: `%LOCALAPPDATA%\Spotify\Data`<br>• `teams`: Classic `%APPDATA%\Microsoft\Teams\{Cache, Code Cache, GPUCache}` and MSIX `%LOCALAPPDATA%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default\{Cache\Cache_Data, Code Cache, GPUCache}`<br>• `adobe`: `%APPDATA%\Adobe\Common\{Media Cache Files, Media Cache, Peak Files}`<br>• `explorer-thumbnails`: `%LOCALAPPDATA%\Microsoft\Windows\Explorer` (`thumbcache_*.db`, `iconcache_*.db`; unlocked files only) | Per-group process guards skip running apps during scan and re-check before clean (`Discord`/`DiscordCanary`/`DiscordPTB`, `Spotify`, `Teams`/`ms-teams`, `AfterFX`/`Adobe Premiere Pro`/`Adobe Media Encoder`/`Photoshop`). |
| `windows-update-cache` | `%WINDIR%\SoftwareDistribution\Download`, `%WINDIR%\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache`, and `%ProgramData%\Microsoft\Windows\DeliveryOptimization\Cache`. | Requires Admin Mode (`RequiresElevation`; checked by default only when elevated). Read-only check (`IsWindowsUpdateActive`) skips if `wuauserv` is running/starting (`SERVICE_QUERY_STATUS`) or if `TiWorker`, `TrustedInstaller`, `MoUsoCoreWorker`, `wuauclt`, or `UsoClient` is active; never stops Windows Update. |

#### Unchecked by Default (Opt-In)

| Category ID | Targets & Rules | Safety / Visibility Behavior |
|---|---|---|
| `recycle-bin` | Empties **`C:\` Recycle Bin only** via `ScopedRecycleBinCleaner` and `WindowsRecycleBinBoundary` (`SHQueryRecycleBinW` / `SHEmptyRecycleBinW` with silent flags `SHERB_NOCONFIRMATION \| SHERB_NOPROGRESSUI \| SHERB_NOSOUND`). | `ValidateSystemDriveRoot` rejects `null`, empty strings, and any drive other than `"C:\"` with `ArgumentException` — never passes `null` to `shell32.dll` and never empties `D:\`, `E:\`, or USB drives. |
| `dev-caches` | Detected package download caches:<br>• `nuget-http-cache`: `%LOCALAPPDATA%\NuGet\v3-cache` (blocked by `dotnet`, `devenv`, `rider64`)<br>• `npm-cache`: `%LOCALAPPDATA%\npm-cache` and `%APPDATA%\npm-cache` (blocked by `node`, `Code`)<br>• `pip-cache`: `%LOCALAPPDATA%\pip\cache` (blocked by `python`, `pythonw`, `pip`) | Auto-hidden on non-developer PCs (`HideWhenAbsent = true`) unless at least one cache directory exists on the target drive. |

## Safety and TOCTOU Architecture

Every deletion candidate (in both CLI and Portable modes) and every CLI tool command passes through layered defenses in `PathGuard`, `HardProtectedPaths`, `FileAttributeFlags`, `WindowsFileSystemBoundary`, and `PlanExecutor`:

- **Strict path syntax and root containment:** `PathGuard.ValidatePath` rejects empty or null-containing paths, leading/trailing whitespace, UNC/device prefixes (`\\`, `//`), paths without an explicit local drive root, NTFS alternate data streams (`:` after index 1), empty segments, `.` / `..` segments, and segments ending with `.` or space. Targets must reside on `targetDrive` and be strict descendants of an allowlisted delete root (`SafetyPolicy.IsStrictlyInsideAllowedRoot`).
- **Reparse-point ancestor walks and `GetFinalPathNameByHandleW` canonical check:** Raw Win32 attributes (`GetFileAttributesW`) are inspected on the target and every ancestor directory below the drive root for `0x00000400` (`FILE_ATTRIBUTE_REPARSE_POINT`). `WindowsFileSystemBoundary.TryResolveFinalPath` then opens a zero-access metadata handle (`CreateFileW` with `dwDesiredAccess: 0`, `FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_NO_RECALL`, intentionally omitting `FILE_FLAG_OPEN_REPARSE_POINT`) and calls `GetFinalPathNameByHandleW` (`VOLUME_NAME_DOS`). If the resolved canonical path diverges from the normalized long path (`GetLongPathNameW`) or fails static policy checks, it is hard-rejected (`RejectedReparsePoint` / `RejectedProtectedPath`).
- **OneDrive / cloud placeholder recall prevention:** Before opening any handle, querying file metadata, or reading file contents, raw attributes are checked against `OfflineMask` (`0x00001000`) | `RecallOnOpenMask` (`0x00040000`) | `RecallOnDataAccessMask` (`0x00400000`). Matching entries are skipped during scanning and rejected (`RejectedCloudPlaceholder`) during planning and execution so the Cloud Files filter driver (`cldflt`) cannot trigger silent network hydration.
- **Immutable Hard-Protected Red Lines (`HardProtectedPaths`):** Evaluated case-insensitively after stripping Win32 trailing dots and spaces (`NormalizeWin32Segment`), unconditionally blocking deletion of:
  - Drive roots (`C:\`, etc.) and any depth-1 directory on `targetDrive` outside an allowlisted root.
  - `\Program Files` and `\Program Files (x86)`.
  - `\Windows\WinSxS`, `\Windows\Installer`, `\Windows\System32`, `\Windows\SysWOW64`, `\Windows\Boot`, and `\Windows\servicing`.
  - Personal user profile subtrees matching `\Users\<user>\<folder>` for: `Downloads`, `Desktop`, `Documents`, `Pictures`, `Videos`, `Music`, `Saved Games`, `Favorites`, `Contacts`, and any `OneDrive*` directory.
  - Protected application paths anywhere in a path: `Claude-Data`, `Telegram Desktop`, `WhatsApp`, any segment starting with `5319275A.WhatsAppDesktop` (WhatsApp Desktop MSIX package), and consecutive segments `.gemini\antigravity-cli`.
  - **33 browser credential, cookie, session, history, bookmark, preference, and extension segments (`ProtectedBrowserDataSegments`):**
    `Cookies`, `Cookies-journal`, `Login Data`, `Login Data For Account`, `Login Data-journal`, `Web Data`, `Web Data-journal`, `History`, `History-journal`, `Bookmarks`, `Bookmarks.bak`, `Favicons`, `Favicons-journal`, `Local Storage`, `Session Storage`, `IndexedDB`, `Preferences`, `Secure Preferences`, `Extensions`, `Extension State`, `Local Extension Settings`, `Sync Extension Settings`, `Sessions`, `key4.db`, `logins.json`, `cookies.sqlite`, `cookies.sqlite-wal`, `cookies.sqlite-shm`, `places.sqlite`, `places.sqlite-wal`, `places.sqlite-shm`, `formhistory.sqlite`, `cert9.db`.
  - **Chromium profile structural allowlist:** Any path containing `Chrome\User Data`, `Edge\User Data`, or `Brave-Browser\User Data` is hard-protected unless it is a strict descendant of one of the disposable cache subdirectories (`Cache\Cache_Data`, `Service Worker\CacheStorage`, `Code Cache`, `GPUCache`, `DawnCache`, `DawnGraphiteCache`, `DawnWebGPUCache`, `GrShaderCache`, `ShaderCache`).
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
# Build all projects in cclean.sln (TreatWarningsAsErrors enabled)
dotnet build

# Run both xUnit test suites (tests\Cclean.Tests and tests\Cclean.Portable.Tests)
dotnet test

# Package self-contained win-x64 Portable USB bundle (C-Clean-Portable.exe + C-Clean-Data\logs\)
.\scripts\publish-usb.ps1

# Publish self-contained win-x64 single-file CLI executable
dotnet publish src\Cclean.Cli\Cclean.Cli.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

CLI publishing outputs `cclean.exe` alongside `cclean.config.json` (`CopyToOutputDirectory="PreserveNewest"`) under `src\Cclean.Cli\bin\Release\net10.0\win-x64\publish\`.
