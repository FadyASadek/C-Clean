using System.Collections.Concurrent;
using Cclean.Boundaries;
using Cclean.Portable;
using Cclean.Safety;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class DevCacheRelocatorTests
{
    private const long MiB = 1024L * 1024L;
    private const long GiB = 1024L * 1024L * 1024L;
    private const long TwentyGiB = 20L * GiB;
    private const long NineteenPointNineGiB = 21_367_462_297L;
    private const long SmallMinCacheBytes = 1024L;

    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    public enum RejectedDestinationCase
    {
        UsbFixedDrive,
        PortableHostScsiDrive,
        SystemTargetDrive,
        LowSpaceInternalDrive,
        UnknownMissingDrive
    }

    [Theory]
    [InlineData(StorageBusKind.Nvme)]
    [InlineData(StorageBusKind.Sata)]
    [InlineData(StorageBusKind.Sas)]
    [InlineData(StorageBusKind.Scsi)]
    [InlineData(StorageBusKind.Raid)]
    [InlineData(StorageBusKind.Ata)]
    [InlineData(StorageBusKind.Atapi)]
    [InlineData(StorageBusKind.Spaces)]
    [InlineData(StorageBusKind.Scm)]
    public void IsEligibleInternalFixedDrive_AllowedInternalBusesAtMinimumCapacity_ReturnsTrue(
        StorageBusKind internalBusKind)
    {
        StorageDriveDescriptor drive = new(
            DriveRoot: @"D:\",
            DriveType: DriveType.Fixed,
            BusKind: internalBusKind,
            TotalBytes: 500L * GiB,
            FreeBytes: TwentyGiB,
            IsReady: true);

        bool eligible = DevCacheRelocator.IsEligibleInternalFixedDrive(
            drive,
            systemDriveRoot: @"C:\",
            portableHostDriveRoot: @"F:\",
            minFreeBytes: TwentyGiB);

        Assert.True(eligible);
    }

    [Theory]
    [InlineData(StorageBusKind.Usb)]
    [InlineData(StorageBusKind.Sd)]
    [InlineData(StorageBusKind.Mmc)]
    [InlineData(StorageBusKind.Unknown)]
    [InlineData(StorageBusKind.Ieee1394)]
    [InlineData(StorageBusKind.Ssa)]
    [InlineData(StorageBusKind.Fibre)]
    [InlineData(StorageBusKind.IScsi)]
    [InlineData(StorageBusKind.Virtual)]
    [InlineData(StorageBusKind.FileBackedVirtual)]
    [InlineData(StorageBusKind.Ufs)]
    [InlineData((StorageBusKind)999)]
    public void IsEligibleInternalFixedDrive_UsbAndNonInternalBusesEvenWhenFixed_ReturnsFalse(
        StorageBusKind disallowedBusKind)
    {
        StorageDriveDescriptor drive = new(
            DriveRoot: @"D:\",
            DriveType: DriveType.Fixed,
            BusKind: disallowedBusKind,
            TotalBytes: 1000L * GiB,
            FreeBytes: 500L * GiB,
            IsReady: true);

        bool eligible = DevCacheRelocator.IsEligibleInternalFixedDrive(
            drive,
            systemDriveRoot: @"C:\",
            portableHostDriveRoot: @"F:\",
            minFreeBytes: TwentyGiB);

        Assert.False(eligible);
    }

    [Theory]
    [InlineData(DriveType.Removable)]
    [InlineData(DriveType.Network)]
    [InlineData(DriveType.CDRom)]
    [InlineData(DriveType.Ram)]
    [InlineData(DriveType.Unknown)]
    [InlineData(DriveType.NoRootDirectory)]
    public void IsEligibleInternalFixedDrive_NonFixedDriveTypesEvenWithNvmeBus_ReturnsFalse(
        DriveType nonFixedDriveType)
    {
        StorageDriveDescriptor drive = new(
            DriveRoot: @"D:\",
            DriveType: nonFixedDriveType,
            BusKind: StorageBusKind.Nvme,
            TotalBytes: 500L * GiB,
            FreeBytes: 250L * GiB,
            IsReady: true);

        bool eligible = DevCacheRelocator.IsEligibleInternalFixedDrive(
            drive,
            systemDriveRoot: @"C:\",
            portableHostDriveRoot: @"F:\",
            minFreeBytes: TwentyGiB);

        Assert.False(eligible);
    }

    [Theory]
    [InlineData(@"D:\", StorageBusKind.Nvme, 200L * GiB, false, @"C:\", @"F:\")]
    [InlineData(@"C:\", StorageBusKind.Nvme, 200L * GiB, true, @"C:\", @"F:\")]
    [InlineData("c:/", StorageBusKind.Nvme, 200L * GiB, true, @"C:\", @"F:\")]
    [InlineData(@"F:\", StorageBusKind.Scsi, 200L * GiB, true, @"C:\", @"F:\")]
    [InlineData(@"F:\", StorageBusKind.Nvme, 200L * GiB, true, @"C:\", @"f:\Portable\C-Clean")]
    [InlineData(@"D:\", StorageBusKind.Nvme, NineteenPointNineGiB, true, @"C:\", @"F:\")]
    [InlineData(@"D:\", StorageBusKind.Nvme, TwentyGiB - 1L, true, @"C:\", @"F:\")]
    [InlineData(@"\\server\share", StorageBusKind.Nvme, 200L * GiB, true, @"C:\", @"F:\")]
    public void IsEligibleInternalFixedDrive_IneligibleStateIdentityOrCapacity_ReturnsFalse(
        string driveRoot,
        StorageBusKind busKind,
        long freeBytes,
        bool isReady,
        string systemDriveRoot,
        string portableHostDriveRoot)
    {
        StorageDriveDescriptor drive = new(
            DriveRoot: driveRoot,
            DriveType: DriveType.Fixed,
            BusKind: busKind,
            TotalBytes: Math.Max(freeBytes, 500L * GiB),
            FreeBytes: freeBytes,
            IsReady: isReady);

        bool eligible = DevCacheRelocator.IsEligibleInternalFixedDrive(
            drive,
            systemDriveRoot,
            portableHostDriveRoot,
            TwentyGiB);

        Assert.False(eligible);
    }

    [Fact]
    public void DetectOpportunity_MixedDrivesAndPopulatedCaches_SurfacesOnlyEligibleInternalDriveAndAllCacheRoots()
    {
        using IsolatedSandbox sandbox = new();
        SandboxDevCacheFixture caches = PopulateThreeSandboxCaches(sandbox, nugetBytes: 600, npmBytes: 500, pipBytes: 700);
        DriveTopology topology = CreateDriveTopology(sandbox.DriveRoot);

        InlineStorageDriveInspector driveInspector = new(
            new StorageDriveDescriptor(topology.SystemDrive, DriveType.Fixed, StorageBusKind.Nvme, 500L * GiB, 150L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.EligibleInternalDrive, DriveType.Fixed, StorageBusKind.Sata, 500L * GiB, 80L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.UsbFixedDrive, DriveType.Fixed, StorageBusKind.Usb, 1000L * GiB, 500L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.PortableHostDrive, DriveType.Fixed, StorageBusKind.Scsi, 500L * GiB, 200L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.LowSpaceInternalDrive, DriveType.Fixed, StorageBusKind.Nvme, 256L * GiB, 10L * GiB, IsReady: true));

        DevCacheRelocator relocator = CreateRelocator(
            sandbox,
            driveInspector,
            portableHostRootDirectory: Path.Combine(topology.PortableHostDrive, "C-Clean"),
            minCacheBytes: SmallMinCacheBytes);

        DevRelocationOpportunity opportunity = relocator.DetectOpportunity(sandbox.DriveRoot);

        Assert.True(opportunity.IsAvailable);
        InternalDriveCandidate selectedDrive = Assert.Single(opportunity.EligibleInternalDrives);
        Assert.Equal(topology.EligibleInternalDrive, selectedDrive.DriveRoot);
        Assert.Equal(StorageBusKind.Sata, selectedDrive.BusKind);
        Assert.Equal(80L * GiB, selectedDrive.FreeBytes);
        Assert.Equal(Path.Combine(topology.EligibleInternalDrive, "DevCache"), selectedDrive.SuggestedDevCacheRoot);

        Assert.Equal(caches.TotalBytes, opportunity.CurrentSystemDriveCacheBytes);
        Assert.Equal(3, opportunity.DetectedCacheRoots.Count);
        Assert.Contains(caches.NugetV3CacheDir, opportunity.DetectedCacheRoots, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(caches.NpmCacheDir, opportunity.DetectedCacheRoots, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(caches.PipCacheDir, opportunity.DetectedCacheRoots, StringComparer.OrdinalIgnoreCase);
        Assert.Empty(opportunity.ActiveBlockingProcesses);
    }

    [Fact]
    public void DetectOpportunity_CacheBytesBelowMinimumThreshold_ReturnsEmptyCacheRootsAndUnavailable()
    {
        using IsolatedSandbox sandbox = new();
        SandboxDevCacheFixture caches = PopulateThreeSandboxCaches(sandbox, nugetBytes: 200, npmBytes: 200, pipBytes: 112);
        DriveTopology topology = CreateDriveTopology(sandbox.DriveRoot);

        InlineStorageDriveInspector driveInspector = new(
            new StorageDriveDescriptor(topology.SystemDrive, DriveType.Fixed, StorageBusKind.Nvme, 500L * GiB, 150L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.EligibleInternalDrive, DriveType.Fixed, StorageBusKind.Sata, 500L * GiB, 80L * GiB, IsReady: true));

        DevCacheRelocator relocator = CreateRelocator(
            sandbox,
            driveInspector,
            portableHostRootDirectory: Path.Combine(topology.PortableHostDrive, "C-Clean"),
            minCacheBytes: SmallMinCacheBytes);

        DevRelocationOpportunity opportunity = relocator.DetectOpportunity(sandbox.DriveRoot);

        Assert.Equal(caches.TotalBytes, opportunity.CurrentSystemDriveCacheBytes);
        Assert.Empty(opportunity.DetectedCacheRoots);
        Assert.Single(opportunity.EligibleInternalDrives);
        Assert.False(opportunity.IsAvailable);
    }

    [Fact]
    public void DetectOpportunity_OnlyUsbPortableHostAndLowSpaceDrives_ReturnsNoEligibleDrivesAndUnavailable()
    {
        using IsolatedSandbox sandbox = new();
        SandboxDevCacheFixture caches = PopulateThreeSandboxCaches(sandbox, nugetBytes: 800, npmBytes: 700, pipBytes: 600);
        DriveTopology topology = CreateDriveTopology(sandbox.DriveRoot);

        InlineStorageDriveInspector driveInspector = new(
            new StorageDriveDescriptor(topology.SystemDrive, DriveType.Fixed, StorageBusKind.Nvme, 500L * GiB, 150L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.UsbFixedDrive, DriveType.Fixed, StorageBusKind.Usb, 1000L * GiB, 500L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.PortableHostDrive, DriveType.Fixed, StorageBusKind.Scsi, 500L * GiB, 200L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.LowSpaceInternalDrive, DriveType.Fixed, StorageBusKind.Nvme, 256L * GiB, 10L * GiB, IsReady: true));

        DevCacheRelocator relocator = CreateRelocator(
            sandbox,
            driveInspector,
            portableHostRootDirectory: Path.Combine(topology.PortableHostDrive, "C-Clean"),
            minCacheBytes: SmallMinCacheBytes);

        DevRelocationOpportunity opportunity = relocator.DetectOpportunity(sandbox.DriveRoot);

        Assert.Equal(caches.TotalBytes, opportunity.CurrentSystemDriveCacheBytes);
        Assert.Equal(3, opportunity.DetectedCacheRoots.Count);
        Assert.Empty(opportunity.EligibleInternalDrives);
        Assert.False(opportunity.IsAvailable);
    }

    [Theory]
    [InlineData(RejectedDestinationCase.UsbFixedDrive)]
    [InlineData(RejectedDestinationCase.PortableHostScsiDrive)]
    [InlineData(RejectedDestinationCase.SystemTargetDrive)]
    [InlineData(RejectedDestinationCase.LowSpaceInternalDrive)]
    [InlineData(RejectedDestinationCase.UnknownMissingDrive)]
    public async Task RelocateAsync_IneligibleDestinationDrive_RejectsWithoutSideEffectsAndPreservesCaches(
        RejectedDestinationCase destinationCase)
    {
        using IsolatedSandbox sandbox = new();
        SandboxDevCacheFixture caches = PopulateThreeSandboxCaches(sandbox, nugetBytes: 600, npmBytes: 500, pipBytes: 700);
        DriveTopology topology = CreateDriveTopology(sandbox.DriveRoot);

        InlineStorageDriveInspector driveInspector = new(
            new StorageDriveDescriptor(topology.SystemDrive, DriveType.Fixed, StorageBusKind.Nvme, 500L * GiB, 150L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.EligibleInternalDrive, DriveType.Fixed, StorageBusKind.Sata, 500L * GiB, 80L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.UsbFixedDrive, DriveType.Fixed, StorageBusKind.Usb, 1000L * GiB, 500L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.PortableHostDrive, DriveType.Fixed, StorageBusKind.Scsi, 500L * GiB, 200L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.LowSpaceInternalDrive, DriveType.Fixed, StorageBusKind.Nvme, 256L * GiB, 10L * GiB, IsReady: true));
        InlineUserEnvironmentBoundary userEnvironment = new();
        InlinePortableActionRunner actionRunner = new();

        DevCacheRelocator relocator = CreateRelocator(
            sandbox,
            driveInspector,
            portableHostRootDirectory: Path.Combine(topology.PortableHostDrive, "C-Clean"),
            minCacheBytes: SmallMinCacheBytes,
            userEnvironment: userEnvironment,
            actionRunner: actionRunner);

        string requestedDestination = destinationCase switch
        {
            RejectedDestinationCase.UsbFixedDrive => topology.UsbFixedDrive,
            RejectedDestinationCase.PortableHostScsiDrive => topology.PortableHostDrive,
            RejectedDestinationCase.SystemTargetDrive => topology.SystemDrive,
            RejectedDestinationCase.LowSpaceInternalDrive => topology.LowSpaceInternalDrive,
            RejectedDestinationCase.UnknownMissingDrive => topology.MissingDrive,
            _ => throw new ArgumentOutOfRangeException(nameof(destinationCase), destinationCase, null)
        };

        DevRelocationResult result = await relocator.RelocateAsync(sandbox.DriveRoot, requestedDestination);

        Assert.False(result.Succeeded);
        Assert.Equal(string.Empty, result.TargetDevCacheRoot);
        Assert.Equal(0L, result.BytesClearedFromSystemDrive);
        Assert.Empty(result.AppliedEnvironmentVariables);
        Assert.Empty(result.BlockingProcesses);
        Assert.False(string.IsNullOrWhiteSpace(result.Details));
        Assert.Empty(userEnvironment.SetCalls);
        Assert.Empty(userEnvironment.Variables);
        Assert.Empty(actionRunner.CommandCalls);
        AssertSandboxCachesIntact(caches);
    }

    [Theory]
    [InlineData("dotnet", "dotnet")]
    [InlineData("dotnet.exe", "dotnet")]
    [InlineData("node", "node")]
    [InlineData("NODE.EXE", "node")]
    [InlineData("Code", "Code")]
    [InlineData("code.exe", "Code")]
    [InlineData("devenv", "devenv")]
    [InlineData("devenv.exe", "devenv")]
    [InlineData("rider64", "rider64")]
    [InlineData("rider64.exe", "rider64")]
    [InlineData("python", "python")]
    [InlineData("python.exe", "python")]
    [InlineData("pythonw.exe", "pythonw")]
    [InlineData("pip", "pip")]
    [InlineData("pip.exe", "pip")]
    [InlineData("npm", "npm")]
    [InlineData("npm.exe", "npm")]
    public async Task RelocateAsync_ActiveDevToolRunning_RefusesRelocationWithoutSideEffects(
        string runningProcessName,
        string expectedBlockerName)
    {
        using IsolatedSandbox sandbox = new();
        SandboxDevCacheFixture caches = PopulateThreeSandboxCaches(sandbox, nugetBytes: 600, npmBytes: 500, pipBytes: 700);
        DriveTopology topology = CreateDriveTopology(sandbox.DriveRoot);

        InlineStorageDriveInspector driveInspector = new(
            new StorageDriveDescriptor(topology.SystemDrive, DriveType.Fixed, StorageBusKind.Nvme, 500L * GiB, 150L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.EligibleInternalDrive, DriveType.Fixed, StorageBusKind.Sata, 500L * GiB, 80L * GiB, IsReady: true));
        InlineUserEnvironmentBoundary userEnvironment = new();
        InlinePortableActionRunner actionRunner = new();

        DevCacheRelocator relocator = CreateRelocator(
            sandbox,
            driveInspector,
            portableHostRootDirectory: Path.Combine(topology.PortableHostDrive, "C-Clean"),
            minCacheBytes: SmallMinCacheBytes,
            processInspector: new StubProcessInspector(runningProcessName),
            userEnvironment: userEnvironment,
            actionRunner: actionRunner);

        DevRelocationResult result = await relocator.RelocateAsync(sandbox.DriveRoot, topology.EligibleInternalDrive);

        Assert.False(result.Succeeded);
        Assert.Equal(string.Empty, result.TargetDevCacheRoot);
        Assert.Equal(0L, result.BytesClearedFromSystemDrive);
        Assert.Empty(result.AppliedEnvironmentVariables);
        string blocker = Assert.Single(result.BlockingProcesses);
        Assert.Equal(expectedBlockerName, blocker, ignoreCase: true);
        Assert.Empty(userEnvironment.SetCalls);
        Assert.Empty(userEnvironment.Variables);
        Assert.Empty(actionRunner.CommandCalls);
        AssertSandboxCachesIntact(caches);
    }

    [Fact]
    public async Task RelocateAsync_EligibleSandboxedDestination_CreatesLayoutAppliesVerifiedEnvVarsAndConfiguresNpm()
    {
        using IsolatedSandbox sandbox = new();
        // Use a synthetic system drive letter distinct from sandbox.DriveRoot so relocation targets
        // a directory inside IsolatedSandbox instead of creating DevCache at a real drive root.
        string syntheticSystemDrive = PickDistinctDriveRoot(@"M:\", @"C:\", sandbox.DriveRoot);
        string portableHostDrive = PickDistinctDriveRoot(@"F:\", @"C:\", sandbox.DriveRoot, syntheticSystemDrive);
        string sandboxTargetDriveDir = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "SimulatedInternalDrive"));

        InlineStorageDriveInspector driveInspector = new(
            new StorageDriveDescriptor(sandboxTargetDriveDir, DriveType.Fixed, StorageBusKind.Nvme, 1000L * GiB, 250L * GiB, IsReady: true));
        InlineUserEnvironmentBoundary userEnvironment = new();
        InlinePortableActionRunner actionRunner = new();

        DevCacheRelocator relocator = CreateRelocator(
            sandbox,
            driveInspector,
            portableHostRootDirectory: Path.Combine(portableHostDrive, "C-Clean"),
            minCacheBytes: SmallMinCacheBytes,
            userEnvironment: userEnvironment,
            actionRunner: actionRunner);

        DevRelocationResult result = await relocator.RelocateAsync(syntheticSystemDrive, sandboxTargetDriveDir);

        string expectedDevCacheRoot = Path.Combine(sandboxTargetDriveDir, "DevCache");
        string expectedNugetPackages = Path.Combine(expectedDevCacheRoot, "nuget-packages");
        string expectedNugetHttpCache = Path.Combine(expectedDevCacheRoot, "nuget-http-cache");
        string expectedNpmCache = Path.Combine(expectedDevCacheRoot, "npm-cache");
        string expectedPipCache = Path.Combine(expectedDevCacheRoot, "pip-cache");

        Assert.True(result.Succeeded);
        Assert.Equal(expectedDevCacheRoot, result.TargetDevCacheRoot, ignoreCase: true);
        Assert.Empty(result.BlockingProcesses);
        Assert.True(Directory.Exists(expectedNugetPackages));
        Assert.True(Directory.Exists(expectedNugetHttpCache));
        Assert.True(Directory.Exists(expectedNpmCache));
        Assert.True(Directory.Exists(expectedPipCache));

        Assert.Equal(4, result.AppliedEnvironmentVariables.Count);
        Assert.Equal(expectedNugetPackages, Assert.Contains("NUGET_PACKAGES", result.AppliedEnvironmentVariables), ignoreCase: true);
        Assert.Equal(expectedNugetHttpCache, Assert.Contains("NUGET_HTTP_CACHE_PATH", result.AppliedEnvironmentVariables), ignoreCase: true);
        Assert.Equal(expectedNpmCache, Assert.Contains("npm_config_cache", result.AppliedEnvironmentVariables), ignoreCase: true);
        Assert.Equal(expectedPipCache, Assert.Contains("PIP_CACHE_DIR", result.AppliedEnvironmentVariables), ignoreCase: true);

        Assert.Equal(4, userEnvironment.Variables.Count);
        RecordedCommandCall npmCommand = Assert.Single(actionRunner.CommandCalls);
        Assert.Equal("npm", npmCommand.Executable, ignoreCase: true);
        Assert.Equal($"config set cache \"{expectedNpmCache}\"", npmCommand.Arguments, ignoreCase: true);
    }

    [Fact]
    public async Task RelocateAsync_TargetDevCacheRootIsReparseJunction_RejectsWithoutTouchingVictimOrEnvironment()
    {
        using IsolatedSandbox sandbox = new();
        string syntheticSystemDrive = PickDistinctDriveRoot(@"M:\", @"C:\", sandbox.DriveRoot);
        string portableHostDrive = PickDistinctDriveRoot(@"F:\", @"C:\", sandbox.DriveRoot, syntheticSystemDrive);
        string sandboxTargetDriveDir = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "SimulatedInternalDrive"));
        sandbox.CreateJunction(Path.Combine(sandboxTargetDriveDir, "DevCache"), sandbox.VictimPath);

        InlineStorageDriveInspector driveInspector = new(
            new StorageDriveDescriptor(sandboxTargetDriveDir, DriveType.Fixed, StorageBusKind.Nvme, 1000L * GiB, 250L * GiB, IsReady: true));
        InlineUserEnvironmentBoundary userEnvironment = new();
        InlinePortableActionRunner actionRunner = new();

        DevCacheRelocator relocator = CreateRelocator(
            sandbox,
            driveInspector,
            portableHostRootDirectory: Path.Combine(portableHostDrive, "C-Clean"),
            minCacheBytes: SmallMinCacheBytes,
            userEnvironment: userEnvironment,
            actionRunner: actionRunner);

        DevRelocationResult result = await relocator.RelocateAsync(syntheticSystemDrive, sandboxTargetDriveDir);

        Assert.False(result.Succeeded);
        Assert.Empty(result.AppliedEnvironmentVariables);
        Assert.Empty(userEnvironment.SetCalls);
        Assert.Empty(actionRunner.CommandCalls);
        Assert.Empty(Directory.EnumerateFileSystemEntries(sandbox.VictimPath));
    }

    [Fact]
    public async Task RelocateAsync_UserEnvironmentReadBackMismatch_FailsAndReportsOnlyVerifiedVariables()
    {
        using IsolatedSandbox sandbox = new();
        string syntheticSystemDrive = PickDistinctDriveRoot(@"M:\", @"C:\", sandbox.DriveRoot);
        string portableHostDrive = PickDistinctDriveRoot(@"F:\", @"C:\", sandbox.DriveRoot, syntheticSystemDrive);
        string sandboxTargetDriveDir = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "SimulatedInternalDrive"));

        InlineStorageDriveInspector driveInspector = new(
            new StorageDriveDescriptor(sandboxTargetDriveDir, DriveType.Fixed, StorageBusKind.Nvme, 1000L * GiB, 250L * GiB, IsReady: true));
        InlineUserEnvironmentBoundary userEnvironment = new();
        userEnvironment.DropOnReadBack("PIP_CACHE_DIR");
        InlinePortableActionRunner actionRunner = new();

        DevCacheRelocator relocator = CreateRelocator(
            sandbox,
            driveInspector,
            portableHostRootDirectory: Path.Combine(portableHostDrive, "C-Clean"),
            minCacheBytes: SmallMinCacheBytes,
            userEnvironment: userEnvironment,
            actionRunner: actionRunner);

        DevRelocationResult result = await relocator.RelocateAsync(syntheticSystemDrive, sandboxTargetDriveDir);

        Assert.False(result.Succeeded);
        Assert.Equal(3, result.AppliedEnvironmentVariables.Count);
        Assert.DoesNotContain("PIP_CACHE_DIR", result.AppliedEnvironmentVariables.Keys, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("PIP_CACHE_DIR", result.Details, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PortableCleanupEngine_ScanAsync_OmitsDevRelocationWithOnlyUsbDrivesAndSurfacesEligibleInternalDrive()
    {
        using IsolatedSandbox sandbox = new();
        SandboxDevCacheFixture caches = PopulateThreeSandboxCaches(sandbox, nugetBytes: 600, npmBytes: 500, pipBytes: 700);
        DriveTopology topology = CreateDriveTopology(sandbox.DriveRoot);

        // PortableCleanupEngine uses DefaultMinCacheBytes (500 MiB); overlay reported length on one
        // sandbox cache file so USB exclusion is exercised non-vacuously without allocating 600 MB on disk.
        SizeOverlayFileSystemBoundary fileSystem = new();
        fileSystem.SetReportedSize(caches.NugetFile, 600L * MiB);

        InlineStorageDriveInspector driveInspector = new(
            new StorageDriveDescriptor(topology.SystemDrive, DriveType.Fixed, StorageBusKind.Nvme, 500L * GiB, 150L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.UsbFixedDrive, DriveType.Fixed, StorageBusKind.Usb, 1000L * GiB, 500L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.PortableHostDrive, DriveType.Fixed, StorageBusKind.Scsi, 500L * GiB, 200L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.LowSpaceInternalDrive, DriveType.Fixed, StorageBusKind.Nvme, 256L * GiB, 10L * GiB, IsReady: true));

        PortableCleanupEngine engine = CreateEngine(
            sandbox,
            fileSystem,
            driveInspector,
            portableHostRootDirectory: Path.Combine(topology.PortableHostDrive, "C-Clean"));

        PortableScanResult usbOnlyScan = await engine.ScanAsync();
        Assert.Null(usbOnlyScan.DevRelocation);

        driveInspector.SetDrives(
            new StorageDriveDescriptor(topology.SystemDrive, DriveType.Fixed, StorageBusKind.Nvme, 500L * GiB, 150L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.EligibleInternalDrive, DriveType.Fixed, StorageBusKind.Sata, 500L * GiB, 80L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.UsbFixedDrive, DriveType.Fixed, StorageBusKind.Usb, 1000L * GiB, 500L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.PortableHostDrive, DriveType.Fixed, StorageBusKind.Scsi, 500L * GiB, 200L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.LowSpaceInternalDrive, DriveType.Fixed, StorageBusKind.Nvme, 256L * GiB, 10L * GiB, IsReady: true));

        PortableScanResult withInternalScan = await engine.ScanAsync();
        Assert.NotNull(withInternalScan.DevRelocation);
        Assert.True(withInternalScan.DevRelocation.IsAvailable);
        Assert.True(withInternalScan.DevRelocation.CurrentSystemDriveCacheBytes >= 600L * MiB);
        InternalDriveCandidate candidate = Assert.Single(withInternalScan.DevRelocation.EligibleInternalDrives);
        Assert.Equal(topology.EligibleInternalDrive, candidate.DriveRoot);
        Assert.Equal(StorageBusKind.Sata, candidate.BusKind);
    }

    [Fact]
    public async Task PortableCleanupEngine_RelocateDevCachesAsync_EnforcesUsbPortableHostAndActiveProcessGuards()
    {
        using IsolatedSandbox sandbox = new();
        SandboxDevCacheFixture caches = PopulateThreeSandboxCaches(sandbox, nugetBytes: 600, npmBytes: 500, pipBytes: 700);
        DriveTopology topology = CreateDriveTopology(sandbox.DriveRoot);

        MutableProcessInspector processInspector = new();
        InlineStorageDriveInspector driveInspector = new(
            new StorageDriveDescriptor(topology.SystemDrive, DriveType.Fixed, StorageBusKind.Nvme, 500L * GiB, 150L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.EligibleInternalDrive, DriveType.Fixed, StorageBusKind.Sata, 500L * GiB, 80L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.UsbFixedDrive, DriveType.Fixed, StorageBusKind.Usb, 1000L * GiB, 500L * GiB, IsReady: true),
            new StorageDriveDescriptor(topology.PortableHostDrive, DriveType.Fixed, StorageBusKind.Scsi, 500L * GiB, 200L * GiB, IsReady: true));
        InlineUserEnvironmentBoundary userEnvironment = new();
        InlinePortableActionRunner actionRunner = new();

        PortableCleanupEngine engine = CreateEngine(
            sandbox,
            new WindowsFileSystemBoundary(),
            driveInspector,
            portableHostRootDirectory: Path.Combine(topology.PortableHostDrive, "C-Clean"),
            processInspector: processInspector,
            userEnvironment: userEnvironment,
            actionRunner: actionRunner);

        DevRelocationResult usbResult = await engine.RelocateDevCachesAsync(topology.UsbFixedDrive);
        Assert.False(usbResult.Succeeded);
        Assert.Equal(0L, usbResult.BytesClearedFromSystemDrive);
        Assert.Empty(usbResult.AppliedEnvironmentVariables);
        Assert.Empty(usbResult.BlockingProcesses);

        DevRelocationResult portableHostResult = await engine.RelocateDevCachesAsync(topology.PortableHostDrive);
        Assert.False(portableHostResult.Succeeded);
        Assert.Equal(0L, portableHostResult.BytesClearedFromSystemDrive);
        Assert.Empty(portableHostResult.AppliedEnvironmentVariables);
        Assert.Empty(portableHostResult.BlockingProcesses);

        processInspector.Add("dotnet.exe");
        DevRelocationResult activeProcessResult = await engine.RelocateDevCachesAsync(topology.EligibleInternalDrive);
        Assert.False(activeProcessResult.Succeeded);
        Assert.Equal(0L, activeProcessResult.BytesClearedFromSystemDrive);
        Assert.Empty(activeProcessResult.AppliedEnvironmentVariables);
        Assert.Equal("dotnet", Assert.Single(activeProcessResult.BlockingProcesses), ignoreCase: true);

        Assert.Empty(userEnvironment.SetCalls);
        Assert.Empty(userEnvironment.Variables);
        Assert.Empty(actionRunner.CommandCalls);
        AssertSandboxCachesIntact(caches);
    }

    [Fact]
    public async Task PortableCleanupEngine_RelocateDevCachesAsync_SandboxedEligibleDestination_DelegatesToV3Boundaries()
    {
        using IsolatedSandbox sandbox = new();
        string syntheticSystemDrive = PickDistinctDriveRoot(@"M:\", @"C:\", sandbox.DriveRoot);
        string portableHostDrive = PickDistinctDriveRoot(@"F:\", @"C:\", sandbox.DriveRoot, syntheticSystemDrive);
        string sandboxTargetDriveDir = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "EngineInternalDrive"));

        StubSystemEnvironmentBoundary systemEnvironment = StubSystemEnvironmentBoundary.ForSandbox(sandbox);
        systemEnvironment.SystemDriveRoot = syntheticSystemDrive;

        InlineStorageDriveInspector driveInspector = new(
            new StorageDriveDescriptor(sandboxTargetDriveDir, DriveType.Fixed, StorageBusKind.Nvme, 1000L * GiB, 250L * GiB, IsReady: true));
        InlineUserEnvironmentBoundary userEnvironment = new();
        InlinePortableActionRunner actionRunner = new();

        PortableCleanupEngine engine = CreateEngine(
            sandbox,
            new WindowsFileSystemBoundary(),
            driveInspector,
            portableHostRootDirectory: Path.Combine(portableHostDrive, "C-Clean"),
            systemEnvironment: systemEnvironment,
            userEnvironment: userEnvironment,
            actionRunner: actionRunner);

        DevRelocationResult result = await engine.RelocateDevCachesAsync(sandboxTargetDriveDir);

        string expectedDevCacheRoot = Path.Combine(sandboxTargetDriveDir, "DevCache");
        Assert.True(result.Succeeded);
        Assert.Equal(expectedDevCacheRoot, result.TargetDevCacheRoot, ignoreCase: true);
        Assert.Equal(4, result.AppliedEnvironmentVariables.Count);
        Assert.Equal(4, userEnvironment.Variables.Count);
        RecordedCommandCall npmCommand = Assert.Single(actionRunner.CommandCalls);
        Assert.Equal("npm", npmCommand.Executable, ignoreCase: true);
    }

    private static DevCacheRelocator CreateRelocator(
        IsolatedSandbox sandbox,
        IStorageDriveInspector driveInspector,
        string portableHostRootDirectory,
        long minCacheBytes = DevCacheRelocator.DefaultMinCacheBytes,
        long minTargetDriveFreeBytes = DevCacheRelocator.DefaultMinTargetDriveFreeBytes,
        IProcessInspector? processInspector = null,
        StubSystemEnvironmentBoundary? systemEnvironment = null,
        IUserEnvironmentBoundary? userEnvironment = null,
        IPortableActionRunner? actionRunner = null)
    {
        DevRelocatorBoundaries boundaries = new(
            new WindowsFileSystemBoundary(),
            processInspector ?? new StubProcessInspector(),
            systemEnvironment ?? StubSystemEnvironmentBoundary.ForSandbox(sandbox),
            driveInspector,
            userEnvironment ?? new InlineUserEnvironmentBoundary(),
            actionRunner ?? new InlinePortableActionRunner());

        return new DevCacheRelocator(
            boundaries,
            portableHostRootDirectory,
            minCacheBytes,
            minTargetDriveFreeBytes);
    }

    private static PortableCleanupEngine CreateEngine(
        IsolatedSandbox sandbox,
        IFileSystemBoundary fileSystem,
        IStorageDriveInspector driveInspector,
        string portableHostRootDirectory,
        IProcessInspector? processInspector = null,
        StubSystemEnvironmentBoundary? systemEnvironment = null,
        IUserEnvironmentBoundary? userEnvironment = null,
        IPortableActionRunner? actionRunner = null)
    {
        PortableEngineBoundaries boundaries = new(
            fileSystem,
            processInspector ?? new StubProcessInspector(),
            new StubRecycleBinBoundary(),
            systemEnvironment ?? StubSystemEnvironmentBoundary.ForSandbox(sandbox));

        PortableEngineV3Boundaries v3Boundaries = PortableEngineV3Boundaries.CreatePassiveNoOp() with
        {
            StorageDriveInspector = driveInspector,
            UserEnvironment = userEnvironment ?? new InlineUserEnvironmentBoundary(),
            ActionRunner = actionRunner ?? new InlinePortableActionRunner()
        };

        return new PortableCleanupEngine(
            boundaries,
            new PortableStorageManager(portableHostRootDirectory),
            new FixedTimeProvider(FixedNowUtc),
            v3Boundaries);
    }

    private static SandboxDevCacheFixture PopulateThreeSandboxCaches(
        IsolatedSandbox sandbox,
        int nugetBytes,
        int npmBytes,
        int pipBytes)
    {
        string nugetDir = Path.Combine(sandbox.LocalAppDataPath, "NuGet", "v3-cache");
        string npmDir = Path.Combine(sandbox.LocalAppDataPath, "npm-cache");
        string pipDir = Path.Combine(sandbox.LocalAppDataPath, "pip", "cache");

        string nugetContent = new('N', nugetBytes);
        string npmContent = new('M', npmBytes);
        string pipContent = new('P', pipBytes);

        string nugetFile = sandbox.CreateFile(Path.Combine(nugetDir, "pkg.dat"), nugetContent);
        string npmFile = sandbox.CreateFile(Path.Combine(npmDir, "index.json"), npmContent);
        string pipFile = sandbox.CreateFile(Path.Combine(pipDir, "wheel.whl"), pipContent);

        long totalBytes = new FileInfo(nugetFile).Length
            + new FileInfo(npmFile).Length
            + new FileInfo(pipFile).Length;

        return new SandboxDevCacheFixture(
            nugetDir,
            npmDir,
            pipDir,
            nugetFile,
            npmFile,
            pipFile,
            nugetContent,
            npmContent,
            pipContent,
            totalBytes);
    }

    private static void AssertSandboxCachesIntact(SandboxDevCacheFixture caches)
    {
        Assert.True(File.Exists(caches.NugetFile));
        Assert.Equal(caches.NugetContent, File.ReadAllText(caches.NugetFile));
        Assert.True(File.Exists(caches.NpmFile));
        Assert.Equal(caches.NpmContent, File.ReadAllText(caches.NpmFile));
        Assert.True(File.Exists(caches.PipFile));
        Assert.Equal(caches.PipContent, File.ReadAllText(caches.PipFile));
    }

    private static DriveTopology CreateDriveTopology(string sandboxDriveRoot)
    {
        string systemDrive = PathNormalization.NormalizeDriveRoot(sandboxDriveRoot);
        string eligibleInternalDrive = PickDistinctDriveRoot(@"D:\", @"C:\", systemDrive);
        string usbFixedDrive = PickDistinctDriveRoot(@"F:\", @"C:\", systemDrive, eligibleInternalDrive);
        string portableHostDrive = PickDistinctDriveRoot(@"G:\", @"C:\", systemDrive, eligibleInternalDrive, usbFixedDrive);
        string lowSpaceInternalDrive = PickDistinctDriveRoot(@"H:\", @"C:\", systemDrive, eligibleInternalDrive, usbFixedDrive, portableHostDrive);
        string missingDrive = PickDistinctDriveRoot(@"Z:\", @"C:\", systemDrive, eligibleInternalDrive, usbFixedDrive, portableHostDrive, lowSpaceInternalDrive);

        return new DriveTopology(
            systemDrive,
            eligibleInternalDrive,
            usbFixedDrive,
            portableHostDrive,
            lowSpaceInternalDrive,
            missingDrive);
    }

    private static string PickDistinctDriveRoot(string preferredDriveRoot, params string[] excludedDriveRoots)
    {
        HashSet<string> excluded = new(StringComparer.OrdinalIgnoreCase);
        foreach (string root in excludedDriveRoots)
        {
            excluded.Add(PathNormalization.NormalizeDriveRoot(root));
        }

        string normalizedPreferred = PathNormalization.NormalizeDriveRoot(preferredDriveRoot);
        if (!excluded.Contains(normalizedPreferred))
        {
            return normalizedPreferred;
        }

        for (char letter = 'D'; letter <= 'Z'; letter++)
        {
            string candidate = $"{letter}:\\";
            if (!excluded.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("No distinct synthetic drive letter available.");
    }

    private sealed record DriveTopology(
        string SystemDrive,
        string EligibleInternalDrive,
        string UsbFixedDrive,
        string PortableHostDrive,
        string LowSpaceInternalDrive,
        string MissingDrive);

    private sealed record SandboxDevCacheFixture(
        string NugetV3CacheDir,
        string NpmCacheDir,
        string PipCacheDir,
        string NugetFile,
        string NpmFile,
        string PipFile,
        string NugetContent,
        string NpmContent,
        string PipContent,
        long TotalBytes);

    private sealed record RecordedCommandCall(string Executable, string Arguments, TimeSpan Timeout);

    private sealed class InlineStorageDriveInspector : IStorageDriveInspector
    {
        private readonly object _sync = new();
        private StorageDriveDescriptor[] _drives;

        public InlineStorageDriveInspector(params StorageDriveDescriptor[] drives)
        {
            _drives = drives;
        }

        public void SetDrives(params StorageDriveDescriptor[] drives)
        {
            lock (_sync)
            {
                _drives = drives;
            }
        }

        public IReadOnlyList<StorageDriveDescriptor> GetDrives()
        {
            lock (_sync)
            {
                return _drives.ToArray();
            }
        }
    }

    private sealed class InlineUserEnvironmentBoundary : IUserEnvironmentBoundary
    {
        private readonly object _sync = new();
        private readonly Dictionary<string, string> _variables = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string Name, string Value)> _setCalls = [];
        private readonly HashSet<string> _droppedOnReadBack = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<(string Name, string Value)> SetCalls
        {
            get
            {
                lock (_sync)
                {
                    return _setCalls.ToArray();
                }
            }
        }

        public IReadOnlyDictionary<string, string> Variables
        {
            get
            {
                lock (_sync)
                {
                    return new Dictionary<string, string>(_variables, StringComparer.OrdinalIgnoreCase);
                }
            }
        }

        public void DropOnReadBack(string variableName)
        {
            lock (_sync)
            {
                _droppedOnReadBack.Add(variableName);
            }
        }

        public string? GetUserEnvironmentVariable(string variableName)
        {
            lock (_sync)
            {
                if (_droppedOnReadBack.Contains(variableName))
                {
                    return null;
                }

                return _variables.TryGetValue(variableName, out string? value) ? value : null;
            }
        }

        public void SetUserEnvironmentVariable(string variableName, string value)
        {
            lock (_sync)
            {
                _setCalls.Add((variableName, value));
                _variables[variableName] = value;
            }
        }
    }

    private sealed class InlinePortableActionRunner : IPortableActionRunner
    {
        private readonly object _sync = new();
        private readonly List<RecordedCommandCall> _commandCalls = [];

        public ToolCommandExecutionOutcome NextCommandOutcome { get; set; } = new(
            ExitCode: 0,
            StandardOutput: string.Empty,
            StandardError: string.Empty,
            FailedToStart: false,
            ErrorMessage: null);

        public IReadOnlyList<RecordedCommandCall> CommandCalls
        {
            get
            {
                lock (_sync)
                {
                    return _commandCalls.ToArray();
                }
            }
        }

        public ToolCommandExecutionOutcome RunCommand(string executable, string arguments, TimeSpan timeout)
        {
            lock (_sync)
            {
                _commandCalls.Add(new RecordedCommandCall(executable, arguments, timeout));
                return NextCommandOutcome;
            }
        }

        public bool TryOpenFolder(string directoryPath) => false;
    }

    private sealed class MutableProcessInspector : IProcessInspector
    {
        private readonly object _sync = new();
        private readonly HashSet<string> _processes = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string processName)
        {
            lock (_sync)
            {
                _processes.Add(processName);
            }
        }

        public IReadOnlyCollection<string> GetRunningProcessNames()
        {
            lock (_sync)
            {
                return _processes.ToArray();
            }
        }
    }

    private sealed class SizeOverlayFileSystemBoundary : IFileSystemBoundary
    {
        private readonly IFileSystemBoundary _inner;
        private readonly ConcurrentDictionary<string, long> _sizeOverrides = new(StringComparer.OrdinalIgnoreCase);

        public SizeOverlayFileSystemBoundary(IFileSystemBoundary? inner = null)
        {
            _inner = inner ?? new WindowsFileSystemBoundary();
        }

        public void SetReportedSize(string path, long reportedBytes)
        {
            _sizeOverrides[NormalizeKey(path)] = reportedBytes;
        }

        public bool TryGetRawAttributes(string path, out int rawAttributes) =>
            _inner.TryGetRawAttributes(path, out rawAttributes);

        public bool TryResolveFinalPath(string path, out string finalPath, out int win32Error) =>
            _inner.TryResolveFinalPath(path, out finalPath, out win32Error);

        public string NormalizeLongPath(string path) => _inner.NormalizeLongPath(path);

        public IEnumerable<DirectoryEntrySnapshot> EnumerateEntriesSkippingReparse(string directoryPath) =>
            ApplySizeOverlays(_inner.EnumerateEntriesSkippingReparse(directoryPath));

        public IEnumerable<DirectoryEntrySnapshot> EnumerateAllEntriesForAudit(string directoryPath) =>
            ApplySizeOverlays(_inner.EnumerateAllEntriesForAudit(directoryPath));

        public bool TryGetFileMetadata(string path, out long sizeBytes, out DateTime lastWriteTimeUtc)
        {
            if (!_inner.TryGetFileMetadata(path, out sizeBytes, out lastWriteTimeUtc))
            {
                return false;
            }

            if (_sizeOverrides.TryGetValue(NormalizeKey(path), out long overriddenSize))
            {
                sizeBytes = overriddenSize;
            }

            return true;
        }

        public bool TryGetDirectoryWriteTimeUtc(string path, out DateTime lastWriteTimeUtc) =>
            _inner.TryGetDirectoryWriteTimeUtc(path, out lastWriteTimeUtc);

        public bool TryReadTextFile(string path, out string content) =>
            _inner.TryReadTextFile(path, out content);

        public void DeleteFile(string path) => _inner.DeleteFile(path);

        public void DeleteEmptyDirectory(string path) => _inner.DeleteEmptyDirectory(path);

        private IEnumerable<DirectoryEntrySnapshot> ApplySizeOverlays(IEnumerable<DirectoryEntrySnapshot> entries)
        {
            foreach (DirectoryEntrySnapshot entry in entries)
            {
                if (!entry.IsDirectory && _sizeOverrides.TryGetValue(NormalizeKey(entry.FullPath), out long overriddenSize))
                {
                    yield return entry with { Length = overriddenSize };
                }
                else
                {
                    yield return entry;
                }
            }
        }

        private static string NormalizeKey(string path) =>
            PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(Path.GetFullPath(path));
    }
}
