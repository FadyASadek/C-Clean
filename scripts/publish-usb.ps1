[CmdletBinding()]
param(
    [string]$OutputDir = (Join-Path (Split-Path $PSScriptRoot -Parent) 'dist\C-Clean-USB'),
    [string]$Configuration = 'Release',
    [switch]$SkipClean,
    [switch]$SkipZip
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-FullDirectoryPath {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    $resolved = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    $root = [System.IO.Path]::GetPathRoot($resolved)
    if ($resolved.Length -gt $root.Length) {
        return $resolved.TrimEnd('\', '/')
    }

    return $resolved
}

function Test-IsDriveRootPath {
    param(
        [Parameter(Mandatory = $true)]
        [string]$DirectoryPath
    )

    $parentPath = Split-Path -Path $DirectoryPath -Parent
    return [string]::IsNullOrWhiteSpace($parentPath)
}

function Get-PortableProjectPath {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ScriptRoot
    )

    $repoRoot = Split-Path -Path $ScriptRoot -Parent
    $projectPath = Join-Path -Path $repoRoot -ChildPath 'src\Cclean.Portable\Cclean.Portable.csproj'

    if (-not (Test-Path -LiteralPath $projectPath -PathType Leaf)) {
        throw "Portable project file was not found at '$projectPath'."
    }

    return $projectPath
}

function Get-PortableVersion {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ProjectPath
    )

    $projectXml = New-Object -TypeName System.Xml.XmlDocument
    $projectXml.Load($ProjectPath)

    $versionNodes = $projectXml.SelectNodes('/*[local-name()="Project"]/*[local-name()="PropertyGroup"]/*[local-name()="Version"]')
    if ($null -ne $versionNodes) {
        foreach ($node in $versionNodes) {
            if ($null -ne $node -and -not [string]::IsNullOrWhiteSpace($node.InnerText)) {
                $version = $node.InnerText.Trim()
                if ($version.IndexOfAny([System.IO.Path]::GetInvalidFileNameChars()) -ge 0) {
                    throw "The <Version> value '$version' in '$ProjectPath' contains invalid filename characters."
                }

                return $version
            }
        }
    }

    throw "A non-empty <Version> element was not found in '$ProjectPath'."
}

function Clear-BuildArtifacts {
    param(
        [Parameter(Mandatory = $true)]
        [string]$TargetDirectory
    )

    if (-not (Test-Path -LiteralPath $TargetDirectory -PathType Container)) {
        return
    }

    $artifactExtensions = @('.exe', '.pdb', '.dll')
    $artifacts = @(
        Get-ChildItem -LiteralPath $TargetDirectory -File |
            Where-Object { $artifactExtensions -contains $_.Extension.ToLowerInvariant() }
    )

    foreach ($artifact in $artifacts) {
        Remove-Item -LiteralPath $artifact.FullName -Force
    }
}

function Invoke-PortablePublish {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ProjectPath,

        [Parameter(Mandatory = $true)]
        [string]$BuildConfiguration,

        [Parameter(Mandatory = $true)]
        [string]$TargetDirectory
    )

    $dotnetCommand = Get-Command -Name 'dotnet' -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1

    if ($null -eq $dotnetCommand) {
        throw "The 'dotnet' CLI was not found on PATH. Install the .NET SDK to publish C-Clean Portable."
    }

    $publishArgs = @(
        'publish',
        $ProjectPath,
        '-c', $BuildConfiguration,
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=false',
        '-p:IncludeAllContentForSelfExtract=false',
        '-p:EnableCompressionInSingleFile=true',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '-o', $TargetDirectory
    )

    & $dotnetCommand.Source @publishArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }
}

function Initialize-PortableDataLayout {
    param(
        [Parameter(Mandatory = $true)]
        [string]$TargetDirectory
    )

    $dataDir = Join-Path -Path $TargetDirectory -ChildPath 'C-Clean-Data'
    $logsDir = Join-Path -Path $dataDir -ChildPath 'logs'
    [System.IO.Directory]::CreateDirectory($logsDir) | Out-Null

    $markerPath = Join-Path -Path $TargetDirectory -ChildPath 'portable.marker'
    [System.IO.File]::WriteAllBytes($markerPath, [byte[]]@())

    return $logsDir
}

function Format-Megabytes {
    param(
        [Parameter(Mandatory = $true)]
        [long]$Bytes
    )

    $sizeMb = [Math]::Round(($Bytes / 1MB), 2)
    return [string]::Format(
        [System.Globalization.CultureInfo]::InvariantCulture,
        '{0:0.00} MB',
        $sizeMb
    )
}

function Get-PublishedPackageInfo {
    param(
        [Parameter(Mandatory = $true)]
        [string]$TargetDirectory,

        [Parameter(Mandatory = $true)]
        [string]$ProjectPath
    )

    $executablePath = Join-Path -Path $TargetDirectory -ChildPath 'C-Clean-Portable.exe'
    if (-not (Test-Path -LiteralPath $executablePath -PathType Leaf)) {
        throw "Expected executable '$executablePath' was not produced by publishing '$ProjectPath'. Ensure the project's AssemblyName is 'C-Clean-Portable'."
    }

    $executableFile = Get-Item -LiteralPath $executablePath
    $allFiles = @(Get-ChildItem -LiteralPath $TargetDirectory -File -Recurse)
    [long]$totalFolderSizeBytes = 0
    foreach ($file in $allFiles) {
        $totalFolderSizeBytes += $file.Length
    }

    $nativeDllFiles = @(
        Get-ChildItem -LiteralPath $TargetDirectory -File |
            Where-Object { $_.Extension.ToLowerInvariant() -eq '.dll' }
    )

    return [pscustomobject]@{
        ExecutablePath       = $executableFile.FullName
        ExecutableSizeBytes  = [long]$executableFile.Length
        TotalFolderSizeBytes = $totalFolderSizeBytes
        NativeDllCount       = $nativeDllFiles.Count
    }
}

function New-PortableReleaseArchive {
    param(
        [Parameter(Mandatory = $true)]
        [string]$TargetDirectory,

        [Parameter(Mandatory = $true)]
        [string]$Version
    )

    $archiveDirectory = Split-Path -Path $TargetDirectory -Parent
    if ([string]::IsNullOrWhiteSpace($archiveDirectory)) {
        throw "Cannot create a release ZIP when OutputDir '$TargetDirectory' is a drive root. Specify a subdirectory or pass -SkipZip."
    }

    $normalizedTarget = $TargetDirectory.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    $normalizedArchiveDir = $archiveDirectory.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    if ($normalizedArchiveDir.StartsWith($normalizedTarget, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Release archive directory '$archiveDirectory' cannot reside inside OutputDir '$TargetDirectory'."
    }

    $zipFileName = "C-Clean-Portable-v$Version-win-x64.zip"
    $zipPath = Join-Path -Path $archiveDirectory -ChildPath $zipFileName
    $checksumPath = "$zipPath.sha256"

    if (Test-Path -LiteralPath $zipPath -PathType Container) {
        throw "Cannot create release archive at '$zipPath' because a directory already exists at that path."
    }

    if (Test-Path -LiteralPath $checksumPath -PathType Container) {
        throw "Cannot write checksum file at '$checksumPath' because a directory already exists at that path."
    }

    if (Test-Path -LiteralPath $zipPath -PathType Leaf) {
        Remove-Item -LiteralPath $zipPath -Force
    }

    if (Test-Path -LiteralPath $checksumPath -PathType Leaf) {
        Remove-Item -LiteralPath $checksumPath -Force
    }

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $TargetDirectory,
        $zipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $true
    )

    $zipFile = Get-Item -LiteralPath $zipPath
    $sha256Provider = [System.Security.Cryptography.SHA256]::Create()
    try {
        $zipStream = [System.IO.File]::OpenRead($zipPath)
        try {
            $hashBytes = $sha256Provider.ComputeHash($zipStream)
        }
        finally {
            $zipStream.Dispose()
        }
    }
    finally {
        $sha256Provider.Dispose()
    }
    $sha256Hash = [System.BitConverter]::ToString($hashBytes).Replace('-', '').ToLowerInvariant()
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText($checksumPath, "$sha256Hash  $zipFileName`n", $utf8NoBom)

    return [pscustomobject]@{
        ArchivePath      = $zipFile.FullName
        ArchiveSizeBytes = [long]$zipFile.Length
        ChecksumPath     = $checksumPath
        Sha256Hash       = $sha256Hash
    }
}

function Write-PublishSummary {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Version,

        [Parameter(Mandatory = $true)]
        [string]$TargetDirectory,

        [Parameter(Mandatory = $true)]
        [string]$LogsDirectory,

        [Parameter(Mandatory = $true)]
        [pscustomobject]$PackageInfo,

        [Parameter(Mandatory = $true)]
        [string]$BuildConfiguration,

        [pscustomobject]$ReleaseArchiveInfo = $null
    )

    $formattedExecutableSize = Format-Megabytes -Bytes $PackageInfo.ExecutableSizeBytes
    $formattedFolderSize = Format-Megabytes -Bytes $PackageInfo.TotalFolderSizeBytes

    Write-Output ''
    Write-Output 'C-Clean Portable USB package ready.'
    Write-Output "  Version         : $Version"
    Write-Output "  Output Folder   : $TargetDirectory"
    Write-Output "  Executable      : $($PackageInfo.ExecutablePath)"
    Write-Output "  Executable Size : $formattedExecutableSize"
    Write-Output "  Folder Size     : $formattedFolderSize"
    Write-Output "  Native DLLs     : $($PackageInfo.NativeDllCount)"
    Write-Output "  Data Folder     : $LogsDirectory"
    Write-Output "  Configuration   : $BuildConfiguration"
    Write-Output '  Deployment      : Self-contained win-x64 single-file managed exe + co-located native DLLs (zero C:\ %TEMP% extraction, boots with 0 MB free on C:\)'

    if ($null -ne $ReleaseArchiveInfo) {
        $formattedArchiveSize = Format-Megabytes -Bytes $ReleaseArchiveInfo.ArchiveSizeBytes
        Write-Output "  Release Archive : $($ReleaseArchiveInfo.ArchivePath)"
        Write-Output "  Archive Size    : $formattedArchiveSize"
        Write-Output "  SHA-256 File    : $($ReleaseArchiveInfo.ChecksumPath)"
        Write-Output "  SHA-256 Hash    : $($ReleaseArchiveInfo.Sha256Hash)"
    }
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    throw 'OutputDir cannot be empty or whitespace.'
}

if ([string]::IsNullOrWhiteSpace($Configuration)) {
    throw 'Configuration cannot be empty or whitespace.'
}

$resolvedOutputDir = Resolve-FullDirectoryPath -Path $OutputDir
if (Test-Path -LiteralPath $resolvedOutputDir -PathType Leaf) {
    throw "OutputDir '$resolvedOutputDir' points to an existing file; expected a directory path."
}

if (-not $SkipZip -and (Test-IsDriveRootPath -DirectoryPath $resolvedOutputDir)) {
    $exampleSubdirectory = Join-Path -Path $resolvedOutputDir -ChildPath 'C-Clean-USB'
    throw "Cannot create a release ZIP when OutputDir '$resolvedOutputDir' is a drive root. Specify a subdirectory (for example, '$exampleSubdirectory') or pass -SkipZip."
}

$projectPath = Get-PortableProjectPath -ScriptRoot $PSScriptRoot
$version = Get-PortableVersion -ProjectPath $projectPath

if (-not $SkipClean) {
    Clear-BuildArtifacts -TargetDirectory $resolvedOutputDir
}

Invoke-PortablePublish -ProjectPath $projectPath -BuildConfiguration $Configuration -TargetDirectory $resolvedOutputDir
$logsDir = Initialize-PortableDataLayout -TargetDirectory $resolvedOutputDir
$packageInfo = Get-PublishedPackageInfo -TargetDirectory $resolvedOutputDir -ProjectPath $projectPath

$releaseArchiveInfo = $null
if (-not $SkipZip) {
    $releaseArchiveInfo = New-PortableReleaseArchive -TargetDirectory $resolvedOutputDir -Version $version
}

$summaryParams = @{
    Version            = $version
    TargetDirectory    = $resolvedOutputDir
    LogsDirectory      = $logsDir
    PackageInfo        = $packageInfo
    BuildConfiguration = $Configuration
}

if ($null -ne $releaseArchiveInfo) {
    $summaryParams['ReleaseArchiveInfo'] = $releaseArchiveInfo
}

Write-PublishSummary @summaryParams
