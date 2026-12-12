using Cclean.Boundaries;
using Cclean.Drift;
using Cclean.Safety;

namespace Cclean.Portable;

public sealed class SmartSpaceInspector
{
    public const long DefaultMinInsightBytes = 1024L * 1024 * 1024;

    private const int MaxTopFilesPerFolder = 3;
    private const int MaxAdditionalLargeFolders = 10;
    private const int MaxVisitedEntriesPerRoot = 500_000;
    private const long MaxTopFileThresholdCapBytes = 512L * 1024 * 1024;
    private const string WhatsAppPackagePrefix = "5319275A.WhatsAppDesktop_";

    private static readonly DockerVhdxSpec[] KnownDockerVhdxSpecs =
    [
        new("docker-wsl-disk", "Docker WSL (docker_data.vhdx)", @"Docker\wsl\disk\docker_data.vhdx"),
        new("docker-wsl-data", "Docker WSL Data (ext4.vhdx)", @"Docker\wsl\data\ext4.vhdx"),
        new("docker-wsl-main", "Docker WSL Main (ext4.vhdx)", @"Docker\wsl\main\ext4.vhdx")
    ];

    private readonly IFileSystemBoundary _fileSystem;
    private readonly ISystemEnvironmentBoundary _systemEnvironment;
    private readonly long _minInsightBytes;

    public SmartSpaceInspector(
        IFileSystemBoundary fileSystem,
        ISystemEnvironmentBoundary systemEnvironment,
        long minInsightBytes = DefaultMinInsightBytes)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(systemEnvironment);
        ArgumentOutOfRangeException.ThrowIfNegative(minInsightBytes);

        _fileSystem = fileSystem;
        _systemEnvironment = systemEnvironment;
        _minInsightBytes = minInsightBytes;
    }

    public IReadOnlyList<SpaceInsightItem> Inspect(string targetDrive, CancellationToken cancellationToken = default)
    {
        string normalizedTargetDrive = PathNormalization.NormalizeDriveRoot(targetDrive);
        InspectorEnvironment environment = ResolveEnvironment(normalizedTargetDrive);
        InspectionState state = new(normalizedTargetDrive, ComputeTopFileMinBytes());

        InspectTelegramFolders(environment, state, cancellationToken);
        InspectWhatsAppFolders(environment, state, cancellationToken);
        InspectPersonalUserFolders(environment, state, cancellationToken);
        InspectAppleBackupFolders(environment, state, cancellationToken);
        InspectHibernationFile(environment, state, cancellationToken);
        InspectDockerAndWslVhdxFiles(environment, state, cancellationToken);
        InspectAiWorkspaceFolders(environment, state, cancellationToken);
        InspectAdditionalLargeFolders(environment, state, cancellationToken);

        return state.Insights
            .OrderByDescending(insight => insight.SizeBytes)
            .ThenBy(insight => insight.FolderPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private InspectorEnvironment ResolveEnvironment(string targetDrive)
    {
        string? userProfile = ReadTrimmedEnvironmentVariable("USERPROFILE");
        string? localAppData = ReadTrimmedEnvironmentVariable("LOCALAPPDATA")
            ?? CombineIfBasePresent(userProfile, "AppData", "Local");
        string? appData = ReadTrimmedEnvironmentVariable("APPDATA")
            ?? CombineIfBasePresent(userProfile, "AppData", "Roaming");
        string? systemVolumeRoot = PortableCatalogBuilder.TryResolveSystemVolumeRoot(
            _fileSystem,
            _systemEnvironment,
            targetDrive);
        string? programFiles = ResolveTargetDriveDirectoryOrFallback(
            "ProgramFiles",
            targetDrive,
            systemVolumeRoot,
            "Program Files");
        string? programFilesX86 = ResolveTargetDriveDirectoryOrFallback(
            "ProgramFiles(x86)",
            targetDrive,
            systemVolumeRoot,
            "Program Files (x86)");

        return new InspectorEnvironment(
            TargetDrive: targetDrive,
            SystemVolumeRoot: systemVolumeRoot,
            UserProfile: userProfile,
            LocalAppData: localAppData,
            AppData: appData,
            ProgramFiles: programFiles,
            ProgramFilesX86: programFilesX86);
    }

    private string? ResolveTargetDriveDirectoryOrFallback(
        string variableName,
        string targetDrive,
        string? systemVolumeRoot,
        string fallbackFolderName)
    {
        string? fromEnvironment = TryNormalizeTargetDriveSubpath(
            ReadTrimmedEnvironmentVariable(variableName),
            targetDrive);
        if (fromEnvironment is not null)
        {
            return fromEnvironment;
        }

        return systemVolumeRoot is not null
            ? Path.Combine(systemVolumeRoot, fallbackFolderName)
            : null;
    }

    private long ComputeTopFileMinBytes() =>
        Math.Max(1L, Math.Min(_minInsightBytes / 4, MaxTopFileThresholdCapBytes));

    private void InspectTelegramFolders(
        InspectorEnvironment environment,
        InspectionState state,
        CancellationToken cancellationToken)
    {
        InspectNamedDirectory(
            CombineIfBasePresent(environment.AppData, "Telegram Desktop"),
            new FolderInsightSpec(
                Id: "telegram-appdata",
                Kind: SpaceInsightKind.TelegramMedia,
                TitleKey: PortableTextKeys.InsightTelegramTitle,
                DescriptionKey: PortableTextKeys.InsightTelegramDesc,
                DisplayName: "Telegram Desktop",
                CollectTopFiles: false),
            state,
            cancellationToken);

        InspectNamedDirectory(
            CombineIfBasePresent(environment.UserProfile, "Downloads", "Telegram Desktop"),
            new FolderInsightSpec(
                Id: "telegram-downloads",
                Kind: SpaceInsightKind.TelegramMedia,
                TitleKey: PortableTextKeys.InsightTelegramTitle,
                DescriptionKey: PortableTextKeys.InsightTelegramDesc,
                DisplayName: "Telegram Desktop",
                CollectTopFiles: false),
            state,
            cancellationToken);
    }

    private void InspectWhatsAppFolders(
        InspectorEnvironment environment,
        InspectionState state,
        CancellationToken cancellationToken)
    {
        FolderInsightSpec appDataSpec = new(
            Id: "whatsapp-appdata",
            Kind: SpaceInsightKind.WhatsAppMedia,
            TitleKey: PortableTextKeys.InsightWhatsAppTitle,
            DescriptionKey: PortableTextKeys.InsightWhatsAppDesc,
            DisplayName: "WhatsApp Desktop",
            CollectTopFiles: false);

        InspectNamedDirectory(CombineIfBasePresent(environment.AppData, "WhatsApp"), appDataSpec, state, cancellationToken);
        InspectNamedDirectory(
            CombineIfBasePresent(environment.LocalAppData, "WhatsApp"),
            appDataSpec with { Id = "whatsapp-localappdata" },
            state,
            cancellationToken);
        InspectWhatsAppMsixPackages(environment, state, cancellationToken);
    }

    private void InspectWhatsAppMsixPackages(
        InspectorEnvironment environment,
        InspectionState state,
        CancellationToken cancellationToken)
    {
        string? packagesRoot = TryNormalizeExistingSafeDirectory(
            CombineIfBasePresent(environment.LocalAppData, "Packages"),
            state.TargetDrive);
        if (packagesRoot is null)
        {
            return;
        }

        foreach (DirectoryEntrySnapshot packageDir in EnumerateSafeSubdirectories(packagesRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!packageDir.Name.StartsWith(WhatsAppPackagePrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FolderInsightSpec msixSpec = new(
                Id: $"whatsapp-msix-{SanitizeIdToken(packageDir.Name)}",
                Kind: SpaceInsightKind.WhatsAppMedia,
                TitleKey: PortableTextKeys.InsightWhatsAppTitle,
                DescriptionKey: PortableTextKeys.InsightWhatsAppDesc,
                DisplayName: "WhatsApp Desktop",
                CollectTopFiles: false);

            InspectNamedDirectory(packageDir.FullPath, msixSpec, state, cancellationToken);
        }
    }

    private void InspectPersonalUserFolders(
        InspectorEnvironment environment,
        InspectionState state,
        CancellationToken cancellationToken)
    {
        InspectNamedDirectory(
            CombineIfBasePresent(environment.UserProfile, "Downloads"),
            new FolderInsightSpec(
                Id: "downloads-large",
                Kind: SpaceInsightKind.DownloadsLarge,
                TitleKey: PortableTextKeys.InsightDownloadsTitle,
                DescriptionKey: PortableTextKeys.InsightDownloadsDesc,
                DisplayName: "Downloads",
                CollectTopFiles: true),
            state,
            cancellationToken);

        InspectNamedDirectory(
            CombineIfBasePresent(environment.UserProfile, "Desktop"),
            new FolderInsightSpec(
                Id: "desktop-large",
                Kind: SpaceInsightKind.DesktopLarge,
                TitleKey: PortableTextKeys.InsightDesktopTitle,
                DescriptionKey: PortableTextKeys.InsightDesktopDesc,
                DisplayName: "Desktop",
                CollectTopFiles: true),
            state,
            cancellationToken);
    }

    private void InspectAppleBackupFolders(
        InspectorEnvironment environment,
        InspectionState state,
        CancellationToken cancellationToken)
    {
        FolderInsightSpec backupSpec = new(
            Id: "apple-backup-appdata",
            Kind: SpaceInsightKind.AppleMobileBackup,
            TitleKey: PortableTextKeys.InsightAppleBackupTitle,
            DescriptionKey: PortableTextKeys.InsightAppleBackupDesc,
            DisplayName: "Apple MobileSync Backup",
            CollectTopFiles: false);

        InspectNamedDirectory(
            CombineIfBasePresent(environment.AppData, "Apple Computer", "MobileSync", "Backup"),
            backupSpec,
            state,
            cancellationToken);

        InspectNamedDirectory(
            CombineIfBasePresent(environment.UserProfile, "Apple", "MobileSync", "Backup"),
            backupSpec with { Id = "apple-backup-profile" },
            state,
            cancellationToken);
    }

    private void InspectHibernationFile(
        InspectorEnvironment environment,
        InspectionState state,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (environment.SystemVolumeRoot is null)
        {
            return;
        }

        string hiberfilPath = Path.Combine(environment.SystemVolumeRoot, "hiberfil.sys");

        if (_fileSystem.TryGetRawAttributes(hiberfilPath, out int rawAttributes)
            && !IsSafeFileAttributes(rawAttributes))
        {
            return;
        }

        if (!_fileSystem.TryGetFileMetadata(hiberfilPath, out long sizeBytes, out _)
            || sizeBytes < _minInsightBytes)
        {
            return;
        }

        string normalizedPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(hiberfilPath);
        if (!state.TryClaimReportedPath(normalizedPath))
        {
            return;
        }

        state.Insights.Add(CreateHibernationInsight(normalizedPath, sizeBytes));
    }

    private static SpaceInsightItem CreateHibernationInsight(string normalizedPath, long sizeBytes) =>
        new()
        {
            Id = "hibernation-file",
            Kind = SpaceInsightKind.HibernationFile,
            TitleKey = PortableTextKeys.InsightHibernationTitle,
            DescriptionKey = PortableTextKeys.InsightHibernationDesc,
            DisplayName = "hiberfil.sys",
            FolderPath = normalizedPath,
            SizeBytes = sizeBytes,
            CanOpenFolder = false,
            CanDisableHibernation = true,
            TopSubItems = []
        };

    private void InspectDockerAndWslVhdxFiles(
        InspectorEnvironment environment,
        InspectionState state,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(environment.LocalAppData))
        {
            return;
        }

        foreach (DockerVhdxSpec spec in KnownDockerVhdxSpecs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string candidatePath = Path.Combine(environment.LocalAppData, spec.RelativePath);
            InspectSingleVhdxFile(candidatePath, spec.Id, spec.DisplayName, state);
        }

        InspectWslPackageVhdxFiles(environment.LocalAppData, state, cancellationToken);
    }

    private void InspectWslPackageVhdxFiles(
        string localAppData,
        InspectionState state,
        CancellationToken cancellationToken)
    {
        string? packagesRoot = TryNormalizeExistingSafeDirectory(
            Path.Combine(localAppData, "Packages"),
            state.TargetDrive);
        if (packagesRoot is null)
        {
            return;
        }

        foreach (DirectoryEntrySnapshot packageDir in EnumerateSafeSubdirectories(packagesRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string localStateDir = Path.Combine(packageDir.FullPath, "LocalState");
            if (TryNormalizeExistingSafeDirectory(localStateDir, state.TargetDrive) is null)
            {
                continue;
            }

            string vhdxPath = Path.Combine(localStateDir, "ext4.vhdx");
            string insightId = $"wsl-vhdx-{SanitizeIdToken(packageDir.Name)}";
            InspectSingleVhdxFile(vhdxPath, insightId, $"{packageDir.Name} (ext4.vhdx)", state);
        }
    }

    private void InspectSingleVhdxFile(
        string rawVhdxPath,
        string insightId,
        string displayName,
        InspectionState state)
    {
        string? normalizedVhdxPath = TryNormalizeTargetDriveSubpath(rawVhdxPath, state.TargetDrive);
        if (normalizedVhdxPath is null
            || HasReparseOrCloudAncestor(normalizedVhdxPath)
            || !IsExistingSafeFile(normalizedVhdxPath))
        {
            return;
        }

        if (!_fileSystem.TryGetFileMetadata(normalizedVhdxPath, out long sizeBytes, out _)
            || sizeBytes < _minInsightBytes)
        {
            return;
        }

        string? parentFolder = Path.GetDirectoryName(normalizedVhdxPath);
        if (string.IsNullOrWhiteSpace(parentFolder))
        {
            return;
        }

        string normalizedParentFolder = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(parentFolder);
        if (!state.TryClaimReportedPath(normalizedParentFolder))
        {
            return;
        }

        state.ExcludedSubtreePaths.Add(normalizedVhdxPath);
        state.Insights.Add(CreateVhdxInsight(insightId, displayName, normalizedParentFolder, sizeBytes));
    }

    private static SpaceInsightItem CreateVhdxInsight(
        string insightId,
        string displayName,
        string normalizedParentFolder,
        long sizeBytes) =>
        new()
        {
            Id = insightId,
            Kind = SpaceInsightKind.DockerWslVhdx,
            TitleKey = PortableTextKeys.InsightDockerWslTitle,
            DescriptionKey = PortableTextKeys.InsightDockerWslDesc,
            DisplayName = displayName,
            FolderPath = normalizedParentFolder,
            SizeBytes = sizeBytes,
            CanOpenFolder = true,
            CanDisableHibernation = false,
            TopSubItems = []
        };

    private void InspectAiWorkspaceFolders(
        InspectorEnvironment environment,
        InspectionState state,
        CancellationToken cancellationToken)
    {
        InspectNamedDirectory(
            CombineIfBasePresent(environment.LocalAppData, "Claude-Data"),
            new FolderInsightSpec(
                Id: "ai-workspace-claude-data",
                Kind: SpaceInsightKind.AiWorkspaceState,
                TitleKey: PortableTextKeys.InsightAiWorkspaceTitle,
                DescriptionKey: PortableTextKeys.InsightAiWorkspaceDesc,
                DisplayName: "Claude-Data",
                CollectTopFiles: false),
            state,
            cancellationToken);

        InspectNamedDirectory(
            CombineIfBasePresent(environment.UserProfile, ".gemini"),
            new FolderInsightSpec(
                Id: "ai-workspace-gemini",
                Kind: SpaceInsightKind.AiWorkspaceState,
                TitleKey: PortableTextKeys.InsightAiWorkspaceTitle,
                DescriptionKey: PortableTextKeys.InsightAiWorkspaceDesc,
                DisplayName: ".gemini",
                CollectTopFiles: false),
            state,
            cancellationToken);
    }

    private void InspectAdditionalLargeFolders(
        InspectorEnvironment environment,
        InspectionState state,
        CancellationToken cancellationToken)
    {
        LargeFolderParent[] parents =
        [
            new("localappdata", environment.LocalAppData),
            new("appdata", environment.AppData),
            new("program-files", environment.ProgramFiles),
            new("program-files-x86", environment.ProgramFilesX86)
        ];

        List<SpaceInsightItem> largeCandidates = CollectLargeFolderCandidates(parents, state, cancellationToken);
        foreach (SpaceInsightItem selectedInsight in largeCandidates
            .OrderByDescending(candidate => candidate.SizeBytes)
            .ThenBy(candidate => candidate.FolderPath, StringComparer.OrdinalIgnoreCase)
            .Take(MaxAdditionalLargeFolders))
        {
            if (state.TryClaimReportedPath(selectedInsight.FolderPath))
            {
                state.Insights.Add(selectedInsight);
            }
        }
    }

    private List<SpaceInsightItem> CollectLargeFolderCandidates(
        IReadOnlyList<LargeFolderParent> parents,
        InspectionState state,
        CancellationToken cancellationToken)
    {
        HashSet<string> visitedParentRoots = new(StringComparer.OrdinalIgnoreCase);
        LargeFolderScanState scanState = new(state);

        foreach (LargeFolderParent parent in parents)
        {
            string? parentRoot = TryNormalizeExistingSafeDirectory(parent.RawPath, state.TargetDrive);
            if (parentRoot is null || !visitedParentRoots.Add(parentRoot))
            {
                continue;
            }

            AppendLargeSubdirectoryCandidates(parent.IdPrefix, parentRoot, scanState, cancellationToken);
        }

        return scanState.Candidates;
    }

    private void AppendLargeSubdirectoryCandidates(
        string parentIdPrefix,
        string parentRoot,
        LargeFolderScanState scanState,
        CancellationToken cancellationToken)
    {
        foreach (DirectoryEntrySnapshot childDir in EnumerateSafeSubdirectories(parentRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string normalizedChild = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(childDir.FullPath);
            if (scanState.InspectionState.IsPathReported(normalizedChild) || !scanState.VisitedCandidates.Add(normalizedChild))
            {
                continue;
            }

            DirectoryMeasurement measurement = MeasureDirectorySafely(
                normalizedChild,
                excludedSubtreePaths: scanState.InspectionState.ExcludedSubtreePaths,
                topFileMinBytes: null,
                cancellationToken);

            if (measurement.TotalBytes >= _minInsightBytes)
            {
                scanState.Candidates.Add(CreateLargeFolderInsight(parentIdPrefix, childDir.Name, normalizedChild, measurement.TotalBytes));
            }
        }
    }

    private void InspectNamedDirectory(
        string? rawPath,
        FolderInsightSpec spec,
        InspectionState state,
        CancellationToken cancellationToken)
    {
        string? normalizedPath = TryNormalizeExistingSafeDirectory(rawPath, state.TargetDrive);
        if (normalizedPath is null || state.IsPathReported(normalizedPath))
        {
            return;
        }

        long? topFileMinBytes = spec.CollectTopFiles ? state.TopFileMinBytes : null;
        DirectoryMeasurement measurement = MeasureDirectorySafely(
            normalizedPath,
            excludedSubtreePaths: null,
            topFileMinBytes,
            cancellationToken);

        if (measurement.TotalBytes < _minInsightBytes || !state.TryClaimReportedPath(normalizedPath))
        {
            return;
        }

        state.ExcludedSubtreePaths.Add(normalizedPath);
        state.Insights.Add(CreateFolderInsight(spec, normalizedPath, measurement));
    }

    private static SpaceInsightItem CreateFolderInsight(
        FolderInsightSpec spec,
        string normalizedPath,
        DirectoryMeasurement measurement) =>
        new()
        {
            Id = spec.Id,
            Kind = spec.Kind,
            TitleKey = spec.TitleKey,
            DescriptionKey = spec.DescriptionKey,
            DisplayName = spec.DisplayName,
            FolderPath = normalizedPath,
            SizeBytes = measurement.TotalBytes,
            CanOpenFolder = true,
            CanDisableHibernation = false,
            TopSubItems = FormatTopFiles(measurement.TopFiles)
        };

    private DirectoryMeasurement MeasureDirectorySafely(
        string rootDirectory,
        HashSet<string>? excludedSubtreePaths,
        long? topFileMinBytes,
        CancellationToken cancellationToken)
    {
        MeasurementAccumulator accumulator = new(topFileMinBytes);
        Stack<string> pendingDirectories = new();
        pendingDirectories.Push(rootDirectory);

        while (pendingDirectories.Count > 0 && accumulator.VisitedEntries < MaxVisitedEntriesPerRoot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string currentDirectory = pendingDirectories.Pop();
            AccumulateDirectoryEntries(currentDirectory, excludedSubtreePaths, pendingDirectories, accumulator);
        }

        return accumulator.ToMeasurement();
    }

    private void AccumulateDirectoryEntries(
        string currentDirectory,
        HashSet<string>? excludedSubtreePaths,
        Stack<string> pendingDirectories,
        MeasurementAccumulator accumulator)
    {
        try
        {
            foreach (DirectoryEntrySnapshot entry in _fileSystem.EnumerateEntriesSkippingReparse(currentDirectory))
            {
                if (accumulator.VisitedEntries >= MaxVisitedEntriesPerRoot)
                {
                    break;
                }

                accumulator.VisitedEntries++;
                RecordMeasuredEntry(entry, excludedSubtreePaths, pendingDirectories, accumulator);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Report-only sizing skips inaccessible folders without failing the scan.
        }
    }

    private static void RecordMeasuredEntry(
        DirectoryEntrySnapshot entry,
        HashSet<string>? excludedSubtreePaths,
        Stack<string> pendingDirectories,
        MeasurementAccumulator accumulator)
    {
        if (FileAttributeFlags.IsReparsePoint(entry.RawAttributes)
            || FileAttributeFlags.IsCloudPlaceholder(entry.RawAttributes))
        {
            return;
        }

        string normalizedEntryPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(entry.FullPath);
        if (excludedSubtreePaths is not null && excludedSubtreePaths.Contains(normalizedEntryPath))
        {
            return;
        }

        if (entry.IsDirectory)
        {
            pendingDirectories.Push(normalizedEntryPath);
            return;
        }

        long fileSize = Math.Max(0L, entry.Length);
        accumulator.TotalBytes += fileSize;
        accumulator.ConsiderTopFile(entry.Name, fileSize);
    }

    private static IReadOnlyList<string> FormatTopFiles(IReadOnlyList<LargeFileSummary> topFiles) =>
        topFiles
            .OrderByDescending(file => file.SizeBytes)
            .ThenBy(file => file.FileName, StringComparer.OrdinalIgnoreCase)
            .Take(MaxTopFilesPerFolder)
            .Select(file => $"{file.FileName} ({DriftAnalyzer.FormatBytes(file.SizeBytes)})")
            .ToList();

    private static SpaceInsightItem CreateLargeFolderInsight(
        string parentIdPrefix,
        string folderName,
        string normalizedPath,
        long sizeBytes) =>
        new()
        {
            Id = $"large-folder-{parentIdPrefix}-{SanitizeIdToken(folderName)}",
            Kind = SpaceInsightKind.LargeAppDataOrProgramFiles,
            TitleKey = PortableTextKeys.InsightLargeFolderTitle,
            DescriptionKey = PortableTextKeys.InsightLargeFolderDesc,
            DisplayName = folderName,
            FolderPath = normalizedPath,
            SizeBytes = sizeBytes,
            CanOpenFolder = true,
            CanDisableHibernation = false,
            TopSubItems = []
        };

    private IReadOnlyList<DirectoryEntrySnapshot> EnumerateSafeSubdirectories(string directoryPath)
    {
        try
        {
            return _fileSystem.EnumerateEntriesSkippingReparse(directoryPath)
                .Where(entry => entry.IsDirectory && IsSafeDirectoryAttributes(entry.RawAttributes))
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    private string? TryNormalizeExistingSafeDirectory(string? rawPath, string targetDrive)
    {
        string? normalizedPath = TryNormalizeTargetDriveSubpath(rawPath, targetDrive);
        if (normalizedPath is null || HasReparseOrCloudAncestor(normalizedPath))
        {
            return null;
        }

        if (!_fileSystem.TryGetRawAttributes(normalizedPath, out int rawAttributes)
            || !IsSafeDirectoryAttributes(rawAttributes))
        {
            return null;
        }

        return normalizedPath;
    }

    private string? TryNormalizeTargetDriveSubpath(string? rawPath, string targetDrive)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || !PathNormalization.HasValidDriveRootPrefix(rawPath))
        {
            return null;
        }

        string normalized = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
            _fileSystem.NormalizeLongPath(rawPath));
        if (!PathNormalization.HasValidDriveRootPrefix(normalized) || PathNormalization.IsDriveRoot(normalized))
        {
            return null;
        }

        string rootDrive = PathNormalization.NormalizeDriveRoot(normalized[..3]);
        return string.Equals(rootDrive, targetDrive, StringComparison.OrdinalIgnoreCase)
            ? normalized
            : null;
    }

    private bool IsExistingSafeFile(string normalizedPath) =>
        _fileSystem.TryGetRawAttributes(normalizedPath, out int rawAttributes)
        && IsSafeFileAttributes(rawAttributes);

    private bool HasReparseOrCloudAncestor(string normalizedPath)
    {
        foreach (string ancestor in PathNormalization.GetAncestorDirectoriesBelowDriveRoot(normalizedPath))
        {
            if (_fileSystem.TryGetRawAttributes(ancestor, out int ancestorAttributes)
                && (FileAttributeFlags.IsReparsePoint(ancestorAttributes)
                    || FileAttributeFlags.IsCloudPlaceholder(ancestorAttributes)))
            {
                return true;
            }
        }

        return false;
    }

    private string? ReadTrimmedEnvironmentVariable(string variableName)
    {
        string? rawValue = _systemEnvironment.GetEnvironmentVariable(variableName);
        return string.IsNullOrWhiteSpace(rawValue) ? null : rawValue.Trim();
    }

    private static string? CombineIfBasePresent(string? basePath, params string[] segments)
    {
        if (string.IsNullOrWhiteSpace(basePath))
        {
            return null;
        }

        string combined = basePath;
        foreach (string segment in segments)
        {
            combined = Path.Combine(combined, segment);
        }

        return combined;
    }

    private static bool IsSafeDirectoryAttributes(int rawAttributes) =>
        FileAttributeFlags.IsDirectory(rawAttributes)
        && !FileAttributeFlags.IsReparsePoint(rawAttributes)
        && !FileAttributeFlags.IsCloudPlaceholder(rawAttributes);

    private static bool IsSafeFileAttributes(int rawAttributes) =>
        !FileAttributeFlags.IsDirectory(rawAttributes)
        && !FileAttributeFlags.IsReparsePoint(rawAttributes)
        && !FileAttributeFlags.IsCloudPlaceholder(rawAttributes);

    private static string SanitizeIdToken(string rawName)
    {
        char[] buffer = new char[rawName.Length];
        for (int index = 0; index < rawName.Length; index++)
        {
            char character = rawName[index];
            buffer[index] = char.IsAsciiLetterOrDigit(character)
                ? char.ToLowerInvariant(character)
                : '-';
        }

        string sanitized = new string(buffer).Trim('-');
        return sanitized.Length > 0 ? sanitized : "entry";
    }

    private sealed record InspectorEnvironment(
        string TargetDrive,
        string? SystemVolumeRoot,
        string? UserProfile,
        string? LocalAppData,
        string? AppData,
        string? ProgramFiles,
        string? ProgramFilesX86);

    private sealed record FolderInsightSpec(
        string Id,
        SpaceInsightKind Kind,
        string TitleKey,
        string DescriptionKey,
        string DisplayName,
        bool CollectTopFiles);

    private sealed record DockerVhdxSpec(string Id, string DisplayName, string RelativePath);

    private sealed record LargeFolderParent(string IdPrefix, string? RawPath);

    private readonly record struct LargeFileSummary(string FileName, long SizeBytes);

    private sealed record DirectoryMeasurement(long TotalBytes, IReadOnlyList<LargeFileSummary> TopFiles);

    private sealed class LargeFolderScanState(InspectionState inspectionState)
    {
        public InspectionState InspectionState { get; } = inspectionState;
        public HashSet<string> VisitedCandidates { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<SpaceInsightItem> Candidates { get; } = [];
    }

    private sealed class InspectionState(string targetDrive, long topFileMinBytes)
    {
        private readonly HashSet<string> _reportedPaths = new(StringComparer.OrdinalIgnoreCase);

        public string TargetDrive { get; } = targetDrive;
        public long TopFileMinBytes { get; } = topFileMinBytes;
        public HashSet<string> ExcludedSubtreePaths { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<SpaceInsightItem> Insights { get; } = [];

        public bool IsPathReported(string normalizedPath) => _reportedPaths.Contains(normalizedPath);

        public bool TryClaimReportedPath(string normalizedPath) => _reportedPaths.Add(normalizedPath);
    }

    private sealed class MeasurementAccumulator(long? topFileMinBytes)
    {
        private readonly List<LargeFileSummary> _topFiles = topFileMinBytes.HasValue
            ? new(MaxTopFilesPerFolder + 1)
            : [];

        public long TotalBytes { get; set; }
        public int VisitedEntries { get; set; }

        public void ConsiderTopFile(string fileName, long fileSize)
        {
            if (!topFileMinBytes.HasValue || fileSize < topFileMinBytes.Value)
            {
                return;
            }

            if (_topFiles.Count < MaxTopFilesPerFolder)
            {
                _topFiles.Add(new LargeFileSummary(fileName, fileSize));
                return;
            }

            int smallestIndex = FindSmallestTopFileIndex();
            if (fileSize > _topFiles[smallestIndex].SizeBytes)
            {
                _topFiles[smallestIndex] = new LargeFileSummary(fileName, fileSize);
            }
        }

        public DirectoryMeasurement ToMeasurement() => new(TotalBytes, _topFiles);

        private int FindSmallestTopFileIndex()
        {
            int smallestIndex = 0;
            for (int index = 1; index < _topFiles.Count; index++)
            {
                if (_topFiles[index].SizeBytes < _topFiles[smallestIndex].SizeBytes)
                {
                    smallestIndex = index;
                }
            }

            return smallestIndex;
        }
    }
}
