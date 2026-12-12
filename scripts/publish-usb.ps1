[CmdletBinding()]
param(
    [string]$OutputDir = (Join-Path (Split-Path $PSScriptRoot -Parent) 'dist\C-Clean-USB'),
    [string]$Configuration = 'Release',
    [switch]$SkipClean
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
        '-p:IncludeNativeLibrariesForSelfExtract=true',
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

    return $logsDir
}

function Get-PublishedExecutableInfo {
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

    $fileInfo = Get-Item -LiteralPath $executablePath
    $sizeMb = [Math]::Round(($fileInfo.Length / 1MB), 2)

    return [pscustomobject]@{
        ExecutablePath = $fileInfo.FullName
        SizeBytes      = $fileInfo.Length
        SizeMb         = $sizeMb
    }
}

function Write-PublishSummary {
    param(
        [Parameter(Mandatory = $true)]
        [string]$TargetDirectory,

        [Parameter(Mandatory = $true)]
        [string]$LogsDirectory,

        [Parameter(Mandatory = $true)]
        [pscustomobject]$ExecutableInfo,

        [Parameter(Mandatory = $true)]
        [string]$BuildConfiguration
    )

    $formattedSize = [string]::Format(
        [System.Globalization.CultureInfo]::InvariantCulture,
        '{0:0.00} MB',
        $ExecutableInfo.SizeMb
    )

    Write-Output ''
    Write-Output 'C-Clean Portable USB package ready.'
    Write-Output "  Output Folder : $TargetDirectory"
    Write-Output "  Executable    : $($ExecutableInfo.ExecutablePath)"
    Write-Output "  Size          : $formattedSize"
    Write-Output "  Data Folder   : $LogsDirectory"
    Write-Output "  Configuration : $BuildConfiguration"
    Write-Output '  Deployment    : Self-contained win-x64 single-file executable (no .NET installation required)'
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

$projectPath = Get-PortableProjectPath -ScriptRoot $PSScriptRoot

if (-not $SkipClean) {
    Clear-BuildArtifacts -TargetDirectory $resolvedOutputDir
}

Invoke-PortablePublish -ProjectPath $projectPath -BuildConfiguration $Configuration -TargetDirectory $resolvedOutputDir
$logsDir = Initialize-PortableDataLayout -TargetDirectory $resolvedOutputDir
$executableInfo = Get-PublishedExecutableInfo -TargetDirectory $resolvedOutputDir -ProjectPath $projectPath

Write-PublishSummary -TargetDirectory $resolvedOutputDir -LogsDirectory $logsDir -ExecutableInfo $executableInfo -BuildConfiguration $Configuration
