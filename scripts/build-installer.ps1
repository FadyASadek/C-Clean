[CmdletBinding()]
param(
    [string]$OutputDir,
    [string]$Configuration = 'Release',
    [switch]$SkipClean
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-FullDirectoryPath {
    [CmdletBinding()]
    param(
        [string]$Path
    )

    if ([string]::IsNullOrWhiteSpace($Path)) {
        throw 'OutputDir must be a non-empty directory path.'
    }

    $trimmedPath = $Path.Trim()
    [System.Management.Automation.ProviderInfo]$provider = $null
    [System.Management.Automation.PSDriveInfo]$drive = $null
    $resolvedPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath(
        $trimmedPath,
        [ref]$provider,
        [ref]$drive
    )

    if ($null -eq $provider -or $provider.Name -ne 'FileSystem') {
        throw "OutputDir '$Path' must resolve to a FileSystem path."
    }

    $root = [System.IO.Path]::GetPathRoot($resolvedPath)
    $trimmedResolved = $resolvedPath.TrimEnd('\', '/')
    $resolvedPath = if ($trimmedResolved.Length -ge $root.Length) { $trimmedResolved } else { $root }

    if (Test-Path -LiteralPath $resolvedPath -PathType Leaf) {
        throw "OutputDir '$resolvedPath' points to an existing file."
    }

    return $resolvedPath
}

function Get-RequiredToolPath {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$ToolName,

        [Parameter(Mandatory = $true)]
        [string]$InstallHint
    )

    $command = Get-Command -Name $ToolName -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -eq $command) {
        throw "The '$ToolName' CLI was not found on PATH. $InstallHint"
    }

    return $command.Source
}

function Get-ProjectFilePath {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$RepositoryRoot,

        [Parameter(Mandatory = $true)]
        [string]$RelativePath
    )

    $projectPath = Join-Path -Path $RepositoryRoot -ChildPath $RelativePath
    if (-not (Test-Path -LiteralPath $projectPath -PathType Leaf)) {
        throw "Required project file not found at '$projectPath'."
    }

    return $projectPath
}

function Initialize-ApplicationIcon {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$RepositoryRoot
    )

    $iconPath = Join-Path -Path $RepositoryRoot -ChildPath 'src\Cclean.Portable\Assets\cclean.ico'
    if (Test-Path -LiteralPath $iconPath -PathType Leaf) {
        return $iconPath
    }

    $generatorScript = Join-Path -Path $RepositoryRoot -ChildPath 'scripts\generate-icon.py'
    if (-not (Test-Path -LiteralPath $generatorScript -PathType Leaf)) {
        throw "Application icon missing at '$iconPath' and generator script not found at '$generatorScript'."
    }

    $pythonPath = Get-RequiredToolPath -ToolName 'python' -InstallHint 'Install Python 3 with Pillow or provide cclean.ico.'
    & $pythonPath $generatorScript
    if ($LASTEXITCODE -ne 0) {
        throw "Icon generation failed with exit code $LASTEXITCODE."
    }

    if (-not (Test-Path -LiteralPath $iconPath -PathType Leaf)) {
        throw "Icon generation succeeded but '$iconPath' was not created."
    }

    return $iconPath
}

function Clear-OutputArtifacts {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$OutputDirectory
    )

    if (-not (Test-Path -LiteralPath $OutputDirectory -PathType Container)) {
        return
    }

    $artifactExtensions = @('.exe', '.pdb', '.dll')
    $artifacts = @(
        Get-ChildItem -LiteralPath $OutputDirectory -File |
            Where-Object { $_.Extension -in $artifactExtensions }
    )

    foreach ($artifact in $artifacts) {
        Remove-Item -LiteralPath $artifact.FullName -Force
    }
}

function Remove-StagingDirectory {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$StagingDirectory
    )

    if (Test-Path -LiteralPath $StagingDirectory -PathType Container) {
        Remove-Item -LiteralPath $StagingDirectory -Recurse -Force
    }
}

function Invoke-DotnetPublish {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$DotnetPath,

        [Parameter(Mandatory = $true)]
        [string[]]$PublishArguments
    )

    & $DotnetPath @PublishArguments | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }
}

function Publish-PayloadExecutable {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$DotnetPath,

        [Parameter(Mandatory = $true)]
        [string]$PortableProjectPath,

        [Parameter(Mandatory = $true)]
        [string]$BuildConfiguration,

        [Parameter(Mandatory = $true)]
        [string]$StagingDirectory
    )

    Remove-StagingDirectory -StagingDirectory $StagingDirectory
    [void][System.IO.Directory]::CreateDirectory($StagingDirectory)

    $publishArgs = @(
        'publish'
        $PortableProjectPath
        '-c', $BuildConfiguration
        '-r', 'win-x64'
        '--self-contained', 'true'
        '-p:PublishSingleFile=true'
        '-p:IncludeNativeLibrariesForSelfExtract=true'
        '-p:EnableCompressionInSingleFile=true'
        '-p:DebugType=none'
        '-p:DebugSymbols=false'
        '-o', $StagingDirectory
    )

    Invoke-DotnetPublish -DotnetPath $DotnetPath -PublishArguments $publishArgs

    $publishedExePath = Join-Path -Path $StagingDirectory -ChildPath 'C-Clean-Portable.exe'
    $stagedExePath = Join-Path -Path $StagingDirectory -ChildPath 'CClean.exe'
    if (-not (Test-Path -LiteralPath $publishedExePath -PathType Leaf)) {
        throw "Expected published portable payload executable was not found at '$publishedExePath'."
    }

    Move-Item -LiteralPath $publishedExePath -Destination $stagedExePath -Force
    return $stagedExePath
}

function Publish-SetupExecutable {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$DotnetPath,

        [Parameter(Mandatory = $true)]
        [string]$InstallerProjectPath,

        [Parameter(Mandatory = $true)]
        [string]$PayloadExePath,

        [Parameter(Mandatory = $true)]
        [psobject]$PublishTarget
    )

    $publishArgs = @(
        'publish'
        $InstallerProjectPath
        '-c', $PublishTarget.Configuration
        '-r', 'win-x64'
        '--self-contained', 'true'
        '-p:PublishSingleFile=true'
        '-p:IncludeNativeLibrariesForSelfExtract=true'
        '-p:EnableCompressionInSingleFile=true'
        '-p:DebugType=none'
        '-p:DebugSymbols=false'
        ("-p:PayloadExePath={0}" -f $PayloadExePath)
        '-o', $PublishTarget.OutputDirectory
    )

    Invoke-DotnetPublish -DotnetPath $DotnetPath -PublishArguments $publishArgs
}

function Get-SetupArtifactSummary {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$OutputDirectory
    )

    $setupExePath = Join-Path -Path $OutputDirectory -ChildPath 'C-Clean-Setup.exe'
    if (-not (Test-Path -LiteralPath $setupExePath -PathType Leaf)) {
        throw "Expected installer executable was not found at '$setupExePath'."
    }

    $setupFile = Get-Item -LiteralPath $setupExePath
    $sizeMegabytes = ($setupFile.Length / 1MB).ToString('0.00', [System.Globalization.CultureInfo]::InvariantCulture)
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    try {
        $fileStream = [System.IO.File]::OpenRead($setupExePath)
        try {
            $hashBytes = $sha256.ComputeHash($fileStream)
        }
        finally {
            $fileStream.Dispose()
        }
    }
    finally {
        $sha256.Dispose()
    }
    $fileHash = [System.BitConverter]::ToString($hashBytes).Replace('-', '').ToLowerInvariant()

    return [pscustomobject]@{
        Path                   = $setupFile.FullName
        SizeBytes              = $setupFile.Length
        SizeMegabytesFormatted = $sizeMegabytes
        Sha256                 = $fileHash
    }
}

function Write-BuildSummary {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$OutputDirectory,

        [Parameter(Mandatory = $true)]
        [psobject]$SetupArtifact,

        [Parameter(Mandatory = $true)]
        [string]$BuildConfiguration
    )

    $summaryLines = @(
        ''
        '=== C-Clean Setup Installer Build Complete ==='
        ("Output Folder : {0}" -f $OutputDirectory)
        ("Installer     : {0}" -f $SetupArtifact.Path)
        ("Size (MB)     : {0} MB" -f $SetupArtifact.SizeMegabytesFormatted)
        ("SHA-256       : {0}" -f $SetupArtifact.Sha256)
        ("Configuration : {0}" -f $BuildConfiguration)
        'Mode          : Self-contained per-user win-x64 setup (embeds CClean.exe).'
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
if (-not $PSBoundParameters.ContainsKey('OutputDir')) {
    $OutputDir = Join-Path -Path $repositoryRoot -ChildPath 'dist\C-Clean-Installer'
}

$resolvedConfiguration = $Configuration.Trim()
$resolvedOutputDir = Resolve-FullDirectoryPath -Path $OutputDir
$stagingDirectory = Join-Path -Path $repositoryRoot -ChildPath 'obj\installer-stage'
$portableProjectPath = Get-ProjectFilePath -RepositoryRoot $repositoryRoot -RelativePath 'src\Cclean.Portable\Cclean.Portable.csproj'
$installerProjectPath = Get-ProjectFilePath -RepositoryRoot $repositoryRoot -RelativePath 'src\Cclean.Installer\Cclean.Installer.csproj'
$dotnetPath = Get-RequiredToolPath -ToolName 'dotnet' -InstallHint 'Install the .NET SDK and retry.'

[void](Initialize-ApplicationIcon -RepositoryRoot $repositoryRoot)

if (-not $SkipClean) {
    Clear-OutputArtifacts -OutputDirectory $resolvedOutputDir
}

$publishTarget = [pscustomobject]@{
    Configuration   = $resolvedConfiguration
    OutputDirectory = $resolvedOutputDir
}

try {
    $stagedPayloadExe = Publish-PayloadExecutable `
        -DotnetPath $dotnetPath `
        -PortableProjectPath $portableProjectPath `
        -BuildConfiguration $resolvedConfiguration `
        -StagingDirectory $stagingDirectory

    Publish-SetupExecutable `
        -DotnetPath $dotnetPath `
        -InstallerProjectPath $installerProjectPath `
        -PayloadExePath $stagedPayloadExe `
        -PublishTarget $publishTarget
}
finally {
    Remove-StagingDirectory -StagingDirectory $stagingDirectory
}

$setupArtifact = Get-SetupArtifactSummary -OutputDirectory $resolvedOutputDir
Write-BuildSummary -OutputDirectory $resolvedOutputDir -SetupArtifact $setupArtifact -BuildConfiguration $resolvedConfiguration
