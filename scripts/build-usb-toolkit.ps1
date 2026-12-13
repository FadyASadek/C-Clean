[CmdletBinding()]
param(
    [string]$OutputDir = 'E:\USB-Toolkit',
    [string]$BatteryDoctorDistDir = 'E:\Projects\battery-doctor\dist',
    [string]$Configuration = 'Release',
    [switch]$SkipBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-FileSystemDirectoryPath {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,

        [Parameter(Mandatory = $true)]
        [string]$ParameterName
    )

    if ([string]::IsNullOrWhiteSpace($Path)) {
        throw "$ParameterName must be a non-empty directory path."
    }

    [System.Management.Automation.ProviderInfo]$provider = $null
    [System.Management.Automation.PSDriveInfo]$drive = $null
    $resolvedPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath(
        $Path.Trim(),
        [ref]$provider,
        [ref]$drive
    )

    if ($null -eq $provider -or $provider.Name -ne 'FileSystem') {
        throw "$ParameterName '$Path' must resolve to a FileSystem path."
    }

    $root = [System.IO.Path]::GetPathRoot($resolvedPath)
    $trimmed = $resolvedPath.TrimEnd('\', '/')
    $normalized = if ($trimmed.Length -ge $root.Length) { $trimmed } else { $root }

    if (Test-Path -LiteralPath $normalized -PathType Leaf) {
        throw "$ParameterName '$normalized' points to an existing file; expected a directory path."
    }

    return $normalized
}

function Confirm-PathNotInsideDirectory {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$CandidatePath,

        [Parameter(Mandatory = $true)]
        [string]$ProtectedDirectory
    )

    $candidateWithSep = $CandidatePath.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    $protectedWithSep = $ProtectedDirectory.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar

    if ($candidateWithSep.StartsWith($protectedWithSep, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "OutputDir '$CandidatePath' cannot target or reside inside read-only source directory '$ProtectedDirectory'."
    }
}

function Confirm-FileExists {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$FilePath,

        [Parameter(Mandatory = $true)]
        [string]$Description
    )

    if (-not (Test-Path -LiteralPath $FilePath -PathType Leaf)) {
        throw "Required $Description was not found at '$FilePath'."
    }
}

function Get-BatteryDoctorSourcePaths {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$DistDirectory
    )

    if (-not (Test-Path -LiteralPath $DistDirectory -PathType Container)) {
        throw "BatteryDoctorDistDir '$DistDirectory' does not exist."
    }

    $installerPath = Join-Path -Path $DistDirectory -ChildPath 'Battery-Doctor-Installer\Battery-Doctor-Setup.exe'
    $portableDirectory = Join-Path -Path $DistDirectory -ChildPath 'Battery-Doctor-USB'
    $portableExePath = Join-Path -Path $portableDirectory -ChildPath 'Battery-Doctor-Portable.exe'

    Confirm-FileExists -FilePath $installerPath -Description 'Battery Doctor installer'
    Confirm-FileExists -FilePath $portableExePath -Description 'Battery Doctor portable executable'

    return [pscustomobject]@{
        InstallerExePath  = $installerPath
        PortableDirectory = $portableDirectory
        PortableExePath   = $portableExePath
    }
}

function Get-DotnetPath {
    [CmdletBinding()]
    param()

    $command = Get-Command -Name 'dotnet' -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -eq $command) {
        throw "The 'dotnet' CLI was not found on PATH. Install the .NET SDK and retry."
    }

    return $command.Source
}

function Clear-DirectoryBinaries {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$TargetDirectory
    )

    if (-not (Test-Path -LiteralPath $TargetDirectory -PathType Container)) {
        return
    }

    $binaryExtensions = @('.exe', '.dll', '.pdb')
    $staleFiles = @(
        Get-ChildItem -LiteralPath $TargetDirectory -File |
            Where-Object { $binaryExtensions -contains $_.Extension.ToLowerInvariant() }
    )

    foreach ($file in $staleFiles) {
        Remove-Item -LiteralPath $file.FullName -Force
    }
}

function Invoke-CcleanToolkitBuild {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$RepositoryRoot,

        [Parameter(Mandatory = $true)]
        [string]$BuildConfiguration
    )

    $publishUsbScript = Join-Path -Path $RepositoryRoot -ChildPath 'scripts\publish-usb.ps1'
    $buildInstallerScript = Join-Path -Path $RepositoryRoot -ChildPath 'scripts\build-installer.ps1'
    $suiteProjectPath = Join-Path -Path $RepositoryRoot -ChildPath 'src\Cclean.SuiteInstaller\Cclean.SuiteInstaller.csproj'
    $suiteOutputDirectory = Join-Path -Path $RepositoryRoot -ChildPath 'dist\Laptop-Care-Suite'

    Confirm-FileExists -FilePath $publishUsbScript -Description 'C-Clean USB publish script'
    Confirm-FileExists -FilePath $buildInstallerScript -Description 'C-Clean installer build script'
    Confirm-FileExists -FilePath $suiteProjectPath -Description 'Suite installer project'

    & $publishUsbScript -Configuration $BuildConfiguration | Out-Host
    & $buildInstallerScript -Configuration $BuildConfiguration | Out-Host

    $dotnetPath = Get-DotnetPath
    Clear-DirectoryBinaries -TargetDirectory $suiteOutputDirectory
    [void][System.IO.Directory]::CreateDirectory($suiteOutputDirectory)

    $publishArgs = @(
        'publish',
        $suiteProjectPath,
        '-c', $BuildConfiguration,
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '-o', $suiteOutputDirectory
    )

    & $dotnetPath @publishArgs | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "Publishing Laptop Care Suite Setup failed with exit code $LASTEXITCODE."
    }
}

function Get-CcleanSourcePaths {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$RepositoryRoot
    )

    $suiteSetupPath = Join-Path -Path $RepositoryRoot -ChildPath 'dist\Laptop-Care-Suite\Laptop-Care-Suite-Setup.exe'
    $ccleanInstallerPath = Join-Path -Path $RepositoryRoot -ChildPath 'dist\C-Clean-Installer\C-Clean-Setup.exe'
    $ccleanPortableDirectory = Join-Path -Path $RepositoryRoot -ChildPath 'dist\C-Clean-USB'
    $ccleanPortableExePath = Join-Path -Path $ccleanPortableDirectory -ChildPath 'C-Clean-Portable.exe'
    $ccleanMarkerPath = Join-Path -Path $ccleanPortableDirectory -ChildPath 'portable.marker'

    Confirm-FileExists -FilePath $suiteSetupPath -Description 'Laptop Care Suite installer'
    Confirm-FileExists -FilePath $ccleanInstallerPath -Description 'C-Clean standalone installer'
    Confirm-FileExists -FilePath $ccleanPortableExePath -Description 'C-Clean portable executable'
    Confirm-FileExists -FilePath $ccleanMarkerPath -Description 'C-Clean portable marker'

    return [pscustomobject]@{
        SuiteSetupExePath = $suiteSetupPath
        InstallerExePath  = $ccleanInstallerPath
        PortableDirectory = $ccleanPortableDirectory
        PortableExePath   = $ccleanPortableExePath
    }
}

function Sync-PortableAppFolder {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$SourceDirectory,

        [Parameter(Mandatory = $true)]
        [string]$DestinationDirectory,

        [Parameter(Mandatory = $true)]
        [string]$PreservedDataFolderName,

        [Parameter(Mandatory = $true)]
        [string[]]$RequiredDataSubfolders
    )

    [void][System.IO.Directory]::CreateDirectory($DestinationDirectory)

    $existingEntries = @(Get-ChildItem -LiteralPath $DestinationDirectory -Force)
    foreach ($entry in $existingEntries) {
        if ($entry.PSIsContainer -and $entry.Name.Equals($PreservedDataFolderName, [System.StringComparison]::OrdinalIgnoreCase)) {
            continue
        }

        Remove-Item -LiteralPath $entry.FullName -Recurse -Force
    }

    $sourceEntries = @(Get-ChildItem -LiteralPath $SourceDirectory -Force)
    foreach ($entry in $sourceEntries) {
        if ($entry.PSIsContainer -and $entry.Name.Equals($PreservedDataFolderName, [System.StringComparison]::OrdinalIgnoreCase)) {
            continue
        }

        $targetEntryPath = Join-Path -Path $DestinationDirectory -ChildPath $entry.Name
        if ($entry.PSIsContainer) {
            Copy-Item -LiteralPath $entry.FullName -Destination $targetEntryPath -Recurse -Force
        }
        else {
            Copy-Item -LiteralPath $entry.FullName -Destination $targetEntryPath -Force
        }
    }

    $dataDirectory = Join-Path -Path $DestinationDirectory -ChildPath $PreservedDataFolderName
    [void][System.IO.Directory]::CreateDirectory($dataDirectory)
    foreach ($subfolder in $RequiredDataSubfolders) {
        $subfolderPath = Join-Path -Path $dataDirectory -ChildPath $subfolder
        [void][System.IO.Directory]::CreateDirectory($subfolderPath)
    }
}

function Write-BilingualToolkitReadme {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$ToolkitDirectory
    )

    $readmeLines = @(
        '=================================================================='
        '  Laptop Care Suite - USB Toolkit (C-Clean + Battery Doctor)'
        '  حزمة العناية باللابتوب - فلاشة الصيانة والتثبيت الأوفلاين'
        '=================================================================='
        ''
        '[العربية - دليل الاستخدام السريع]'
        ''
        '1) التثبيت الدائم بضغطة واحدة (موصى به):'
        '   شغّل الملف: Laptop-Care-Suite-Setup.exe'
        '   - يثبّت C-Clean و/أو Battery Doctor لحسابك الحالي أوفلاين بالكامل'
        '     وبدون الحاجة لصلاحيات مسؤول (No Admin).'
        '   - حافظ على وجود مجلد Installers بجانب Laptop-Care-Suite-Setup.exe.'
        ''
        '2) برامج التثبيت المنفصلة (مجلد Installers\):'
        '   - Installers\C-Clean-Setup.exe        : لتثبيت C-Clean فقط.'
        '   - Installers\Battery-Doctor-Setup.exe : لتثبيت Battery Doctor فقط.'
        ''
        '3) الوضع المحمول من الفلاشة بدون تثبيت (مجلد Portable\):'
        '   - Portable\C-Clean-USB\C-Clean-Portable.exe'
        '   - Portable\Battery-Doctor-USB\Battery-Doctor-Portable.exe'
        '   يعمل مباشرة من الفلاشة بدون تثبيت أي شيء على الجهاز وبدون استهلاك مساحة من قرص C:\.'
        ''
        '------------------------------------------------------------------'
        ''
        '[English - Quick Start Guide]'
        ''
        '1) 1-Click Permanent Offline Setup (Recommended):'
        '   Run: Laptop-Care-Suite-Setup.exe'
        '   - Installs C-Clean and/or Battery Doctor for your Windows account'
        '     100% offline with no administrator prompt required.'
        '   - Keep the Installers\ folder beside Laptop-Care-Suite-Setup.exe.'
        ''
        '2) Standalone Offline Installers (Installers\):'
        '   - Installers\C-Clean-Setup.exe        : Install C-Clean only.'
        '   - Installers\Battery-Doctor-Setup.exe : Install Battery Doctor only.'
        ''
        '3) Zero-Footprint Portable Mode from USB (Portable\):'
        '   - Portable\C-Clean-USB\C-Clean-Portable.exe'
        '   - Portable\Battery-Doctor-USB\Battery-Doctor-Portable.exe'
        '   Runs directly from this USB drive without installing anything on the PC.'
        ''
    )

    $readmePath = Join-Path -Path $ToolkitDirectory -ChildPath 'README-AR-EN.txt'
    $utf8WithBom = [System.Text.UTF8Encoding]::new($true)
    [System.IO.File]::WriteAllText($readmePath, ($readmeLines -join "`r`n"), $utf8WithBom)
    return $readmePath
}

function Copy-ToolkitLayout {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$ToolkitDirectory,

        [Parameter(Mandatory = $true)]
        [pscustomobject]$CcleanSources,

        [Parameter(Mandatory = $true)]
        [pscustomobject]$BatteryDoctorSources
    )

    [void][System.IO.Directory]::CreateDirectory($ToolkitDirectory)

    $suiteDestination = Join-Path -Path $ToolkitDirectory -ChildPath 'Laptop-Care-Suite-Setup.exe'
    Copy-Item -LiteralPath $CcleanSources.SuiteSetupExePath -Destination $suiteDestination -Force

    $installersDirectory = Join-Path -Path $ToolkitDirectory -ChildPath 'Installers'
    [void][System.IO.Directory]::CreateDirectory($installersDirectory)
    Clear-DirectoryBinaries -TargetDirectory $installersDirectory

    $ccleanInstallerDestination = Join-Path -Path $installersDirectory -ChildPath 'C-Clean-Setup.exe'
    $batteryDoctorInstallerDestination = Join-Path -Path $installersDirectory -ChildPath 'Battery-Doctor-Setup.exe'
    Copy-Item -LiteralPath $CcleanSources.InstallerExePath -Destination $ccleanInstallerDestination -Force
    Copy-Item -LiteralPath $BatteryDoctorSources.InstallerExePath -Destination $batteryDoctorInstallerDestination -Force

    $portableRoot = Join-Path -Path $ToolkitDirectory -ChildPath 'Portable'
    $ccleanPortableDestination = Join-Path -Path $portableRoot -ChildPath 'C-Clean-USB'
    $batteryDoctorPortableDestination = Join-Path -Path $portableRoot -ChildPath 'Battery-Doctor-USB'

    Sync-PortableAppFolder `
        -SourceDirectory $CcleanSources.PortableDirectory `
        -DestinationDirectory $ccleanPortableDestination `
        -PreservedDataFolderName 'C-Clean-Data' `
        -RequiredDataSubfolders @('logs')

    Sync-PortableAppFolder `
        -SourceDirectory $BatteryDoctorSources.PortableDirectory `
        -DestinationDirectory $batteryDoctorPortableDestination `
        -PreservedDataFolderName 'Battery-Doctor-Data' `
        -RequiredDataSubfolders @('reports', 'tmp')

    $readmePath = Write-BilingualToolkitReadme -ToolkitDirectory $ToolkitDirectory

    return [pscustomobject]@{
        ToolkitDirectory               = $ToolkitDirectory
        SuiteSetupPath                 = $suiteDestination
        CcleanInstallerPath            = $ccleanInstallerDestination
        BatteryDoctorInstallerPath     = $batteryDoctorInstallerDestination
        CcleanPortableDirectory        = $ccleanPortableDestination
        CcleanPortableExePath          = (Join-Path -Path $ccleanPortableDestination -ChildPath 'C-Clean-Portable.exe')
        BatteryDoctorPortableDirectory = $batteryDoctorPortableDestination
        BatteryDoctorPortableExePath   = (Join-Path -Path $batteryDoctorPortableDestination -ChildPath 'Battery-Doctor-Portable.exe')
        ReadmePath                     = $readmePath
    }
}

function Get-DirectorySizeBytes {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$DirectoryPath
    )

    [long]$totalBytes = 0
    $files = @(Get-ChildItem -LiteralPath $DirectoryPath -File -Recurse)
    foreach ($file in $files) {
        $totalBytes += [long]$file.Length
    }

    return $totalBytes
}

function Format-Megabytes {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [long]$Bytes
    )

    $megabytes = [Math]::Round(($Bytes / 1MB), 2)
    return [string]::Format([System.Globalization.CultureInfo]::InvariantCulture, '{0:0.00} MB', $megabytes)
}

function Write-ToolkitSummary {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [pscustomobject]$StagedLayout,

        [Parameter(Mandatory = $true)]
        [string]$BuildConfiguration
    )

    $suiteBytes = [long](Get-Item -LiteralPath $StagedLayout.SuiteSetupPath).Length
    $ccleanSetupBytes = [long](Get-Item -LiteralPath $StagedLayout.CcleanInstallerPath).Length
    $batteryDoctorSetupBytes = [long](Get-Item -LiteralPath $StagedLayout.BatteryDoctorInstallerPath).Length
    $ccleanPortableExeBytes = [long](Get-Item -LiteralPath $StagedLayout.CcleanPortableExePath).Length
    $ccleanPortableFolderBytes = Get-DirectorySizeBytes -DirectoryPath $StagedLayout.CcleanPortableDirectory
    $batteryDoctorPortableExeBytes = [long](Get-Item -LiteralPath $StagedLayout.BatteryDoctorPortableExePath).Length
    $batteryDoctorPortableFolderBytes = Get-DirectorySizeBytes -DirectoryPath $StagedLayout.BatteryDoctorPortableDirectory
    $readmeBytes = [long](Get-Item -LiteralPath $StagedLayout.ReadmePath).Length
    $totalToolkitBytes = Get-DirectorySizeBytes -DirectoryPath $StagedLayout.ToolkitDirectory

    $ccleanNativeDlls = @(
        Get-ChildItem -LiteralPath $StagedLayout.CcleanPortableDirectory -File |
            Where-Object { $_.Extension.ToLowerInvariant() -eq '.dll' }
    )

    $summaryLines = @(
        ''
        '=== Laptop Care Suite USB Toolkit Ready ==='
        ("Output Folder               : {0}" -f $StagedLayout.ToolkitDirectory)
        ("Configuration               : {0}" -f $BuildConfiguration)
        ("Suite Installer             : {0} ({1})" -f $StagedLayout.SuiteSetupPath, (Format-Megabytes -Bytes $suiteBytes))
        ("C-Clean Installer           : {0} ({1})" -f $StagedLayout.CcleanInstallerPath, (Format-Megabytes -Bytes $ccleanSetupBytes))
        ("Battery Doctor Installer    : {0} ({1})" -f $StagedLayout.BatteryDoctorInstallerPath, (Format-Megabytes -Bytes $batteryDoctorSetupBytes))
        ("C-Clean Portable            : {0} ({1} exe / {2} folder, {3} native DLLs)" -f $StagedLayout.CcleanPortableExePath, (Format-Megabytes -Bytes $ccleanPortableExeBytes), (Format-Megabytes -Bytes $ccleanPortableFolderBytes), $ccleanNativeDlls.Count)
        ("Battery Doctor Portable     : {0} ({1} exe / {2} folder)" -f $StagedLayout.BatteryDoctorPortableExePath, (Format-Megabytes -Bytes $batteryDoctorPortableExeBytes), (Format-Megabytes -Bytes $batteryDoctorPortableFolderBytes))
        ("Bilingual README (UTF-8 BOM): {0} ({1})" -f $StagedLayout.ReadmePath, (Format-Megabytes -Bytes $readmeBytes))
        ("Total Toolkit Size          : {0}" -f (Format-Megabytes -Bytes $totalToolkitBytes))
        ''
    )

    Write-Output ($summaryLines -join [Environment]::NewLine)
}

if ([string]::IsNullOrWhiteSpace($Configuration)) {
    throw 'Configuration must be a non-empty build configuration name.'
}

$scriptDirectory = if (-not [string]::IsNullOrWhiteSpace($PSScriptRoot)) {
    $PSScriptRoot
}
else {
    Split-Path -Path $MyInvocation.MyCommand.Path -Parent
}

$repositoryRoot = Split-Path -Path $scriptDirectory -Parent
$resolvedConfiguration = $Configuration.Trim()
$resolvedOutputDir = Resolve-FileSystemDirectoryPath -Path $OutputDir -ParameterName 'OutputDir'
$resolvedBatteryDoctorDistDir = Resolve-FileSystemDirectoryPath -Path $BatteryDoctorDistDir -ParameterName 'BatteryDoctorDistDir'

Confirm-PathNotInsideDirectory -CandidatePath $resolvedOutputDir -ProtectedDirectory $resolvedBatteryDoctorDistDir
if ((Split-Path -Path $resolvedBatteryDoctorDistDir -Leaf) -ieq 'dist') {
    $batteryDoctorRepoRoot = Split-Path -Path $resolvedBatteryDoctorDistDir -Parent
    if (-not [string]::IsNullOrWhiteSpace($batteryDoctorRepoRoot) -and -not [string]::IsNullOrWhiteSpace((Split-Path -Path $batteryDoctorRepoRoot -Parent))) {
        Confirm-PathNotInsideDirectory -CandidatePath $resolvedOutputDir -ProtectedDirectory $batteryDoctorRepoRoot
    }
}

$batteryDoctorSources = Get-BatteryDoctorSourcePaths -DistDirectory $resolvedBatteryDoctorDistDir

if (-not $SkipBuild) {
    Invoke-CcleanToolkitBuild -RepositoryRoot $repositoryRoot -BuildConfiguration $resolvedConfiguration
}

$ccleanSources = Get-CcleanSourcePaths -RepositoryRoot $repositoryRoot
$stagedLayout = Copy-ToolkitLayout `
    -ToolkitDirectory $resolvedOutputDir `
    -CcleanSources $ccleanSources `
    -BatteryDoctorSources $batteryDoctorSources

Write-ToolkitSummary -StagedLayout $stagedLayout -BuildConfiguration $resolvedConfiguration
