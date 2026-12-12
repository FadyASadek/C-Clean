using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Cclean.Boundaries;
using Cclean.Cli;
using Cclean.Config;
using Cclean.Drift;
using Cclean.Execution;
using Cclean.Planning;
using Cclean.Safety;
using Cclean.Scanning;
using Cclean.Serialization;
using Cclean.Storage;
using Microsoft.Data.Sqlite;

namespace Cclean;

public sealed class CcleanApplicationOptions
{
    public TimeProvider? TimeProvider { get; init; }
    public TextWriter? Stdout { get; init; }
    public TextWriter? Stderr { get; init; }
}

public sealed class CcleanApplication
{
    public const int ExitSuccess = 0;
    public const int ExitRuntimeError = 1;
    public const int ExitUsageError = 2;
    public const int ExitGuardrailRejection = 3;

    private readonly IFileSystemBoundary _fileSystem;
    private readonly IProcessInspector _processInspector;
    private readonly IToolCommandRunner _toolCommandRunner;
    private readonly TimeProvider _timeProvider;
    private readonly TextWriter _stdout;
    private readonly TextWriter _stderr;

    public CcleanApplication(
        IFileSystemBoundary fileSystem,
        IProcessInspector processInspector,
        IToolCommandRunner toolCommandRunner,
        CcleanApplicationOptions? options = null)
    {
        _fileSystem = fileSystem;
        _processInspector = processInspector;
        _toolCommandRunner = toolCommandRunner;
        _timeProvider = options?.TimeProvider ?? TimeProvider.System;
        _stdout = options?.Stdout ?? Console.Out;
        _stderr = options?.Stderr ?? Console.Error;
    }

    public int Run(string[] arguments)
    {
        CliParseOutcome parsed = CliParser.Parse(arguments);
        if (!parsed.IsSuccess)
        {
            _stderr.WriteLine($"Error: {parsed.ErrorMessage}");
            _stderr.WriteLine(ConsoleFormatter.BuildHelpText());
            return ExitUsageError;
        }

        try
        {
            return DispatchCommand(parsed.Command!);
        }
        catch (Exception exception) when (exception is ArgumentException
            or InvalidDataException
            or JsonException
            or FileNotFoundException
            or DirectoryNotFoundException
            or InvalidOperationException)
        {
            _stderr.WriteLine($"Input/config error: {exception.Message}");
            return ExitUsageError;
        }
        catch (Exception exception) when (exception is SqliteException
            or IOException
            or UnauthorizedAccessException
            or Win32Exception)
        {
            _stderr.WriteLine($"Runtime error: {exception.Message}");
            return ExitRuntimeError;
        }
    }

    private int DispatchCommand(CliCommand command) =>
        command switch
        {
            HelpCommand => WriteHelp(),
            ScanCommand scanCommand => ExecuteScan(scanCommand),
            DriftCommand driftCommand => ExecuteDrift(driftCommand),
            PlanCommand planCommand => ExecutePlan(planCommand),
            ApplyCommand applyCommand => ExecuteApply(applyCommand),
            _ => ExitUsageError
        };

    private int WriteHelp()
    {
        _stdout.WriteLine(ConsoleFormatter.BuildHelpText());
        return ExitSuccess;
    }

    private int ExecuteScan(ScanCommand command)
    {
        ResolvedConfig config = LoadConfig(command.ConfigPath, command.MachineName);
        string scanRoot = string.IsNullOrWhiteSpace(command.RootPath)
            ? config.TargetDrive
            : command.RootPath;
        int maxDepth = command.MaxDepth ?? config.ScanDepth;
        string databasePath = ResolveDatabasePath(command.DatabasePath, config);

        ScanOutcome scanOutcome = string.IsNullOrWhiteSpace(command.WizTreeCsvPath)
            ? new FilesystemScanner(_fileSystem, _timeProvider).Scan(
                new FilesystemScanRequest(scanRoot, maxDepth, config.KnownScanRoots, config.Machine.MachineName))
            : new WizTreeCsvImporter(_timeProvider).ImportFromFile(
                command.WizTreeCsvPath,
                new WizTreeImportRequest(scanRoot, maxDepth, config.KnownScanRoots, config.Machine.MachineName));

        SnapshotStore store = new(databasePath);
        long snapshotId = store.SaveSnapshot(scanOutcome.Metadata, scanOutcome.Entries);

        _stdout.Write(ConsoleFormatter.FormatScanSummary(snapshotId, scanOutcome, store.DatabasePath));
        return ExitSuccess;
    }

    private int ExecuteDrift(DriftCommand command)
    {
        ResolvedConfig config = LoadConfig(command.ConfigPath, command.MachineName);
        string databasePath = ResolveDatabasePath(command.DatabasePath, config);
        SnapshotStore store = new(databasePath);

        DriftAnalyzer analyzer = new();
        DriftReport driftReport = analyzer.Analyze(store, config, command.SinceExpression);
        string markdown = analyzer.FormatMarkdown(driftReport);

        _stdout.Write(markdown);
        if (!string.IsNullOrWhiteSpace(command.OutputPath))
        {
            WriteUtf8File(command.OutputPath, markdown);
        }

        return ExitSuccess;
    }

    private int ExecutePlan(PlanCommand command)
    {
        ResolvedConfig config = LoadConfig(command.ConfigPath, command.MachineName);
        WslAdvisor wslAdvisor = new(_fileSystem, _processInspector);
        PlanGenerator generator = new(_fileSystem, _processInspector, wslAdvisor, _timeProvider);
        CleanupPlan plan = generator.Generate(config, command.Tier);

        if (!string.IsNullOrWhiteSpace(command.OutputPath))
        {
            string serializedPlan = JsonSerializer.Serialize(plan, CcleanJsonContext.Default.CleanupPlan);
            WriteUtf8File(command.OutputPath, serializedPlan);
        }

        _stdout.Write(ConsoleFormatter.FormatPlanSummary(plan, command.OutputPath));
        return ExitSuccess;
    }

    private int ExecuteApply(ApplyCommand command)
    {
        ResolvedConfig config = LoadConfig(command.ConfigPath, command.MachineName);
        if (!File.Exists(command.PlanPath))
        {
            throw new FileNotFoundException($"Plan file not found: {command.PlanPath}", command.PlanPath);
        }

        string planJson = File.ReadAllText(command.PlanPath);
        CleanupPlan? plan = JsonSerializer.Deserialize(planJson, CcleanJsonContext.Default.CleanupPlan);
        if (plan is null)
        {
            throw new InvalidDataException("Plan JSON deserialized to null.");
        }

        PlanExecutor executor = new(_fileSystem, _processInspector, _toolCommandRunner, _timeProvider);
        ApplyAuditReport auditReport = executor.Execute(plan, config, command.PlanPath);

        string auditOutputPath = ResolveAuditOutputPath(command.AuditOutputPath, config, auditReport.AppliedAtUtc);
        string serializedAudit = JsonSerializer.Serialize(auditReport, CcleanJsonContext.Default.ApplyAuditReport);
        WriteUtf8File(auditOutputPath, serializedAudit);

        _stdout.Write(ConsoleFormatter.FormatAuditSummary(auditReport, auditOutputPath));
        return auditReport.HasHardRejections ? ExitGuardrailRejection : ExitSuccess;
    }

    private ResolvedConfig LoadConfig(string? explicitConfigPath, string? machineName)
    {
        string configPath = ConfigLoader.DiscoverDefaultConfigPath(explicitConfigPath);
        ConfigLoader loader = new(_fileSystem);
        return loader.LoadFromFile(configPath, new ConfigLoadContext { MachineName = machineName });
    }

    private static string ResolveDatabasePath(string? explicitDbPath, ResolvedConfig config) =>
        string.IsNullOrWhiteSpace(explicitDbPath)
            ? config.DefaultDatabasePath
            : Path.GetFullPath(explicitDbPath);

    private static string ResolveAuditOutputPath(
        string? explicitAuditPath,
        ResolvedConfig config,
        DateTime appliedAtUtc)
    {
        if (!string.IsNullOrWhiteSpace(explicitAuditPath))
        {
            return Path.GetFullPath(explicitAuditPath);
        }

        string stateDirectory = Path.GetDirectoryName(config.DefaultDatabasePath)
            ?? Path.Combine(AppContext.BaseDirectory, ".cclean-state");

        return Path.Combine(stateDirectory, $"audit-{appliedAtUtc:yyyyMMdd-HHmmss}.json");
    }

    private static void WriteUtf8File(string filePath, string content)
    {
        string fullPath = Path.GetFullPath(filePath);
        string? parentDirectory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parentDirectory))
        {
            Directory.CreateDirectory(parentDirectory);
        }

        File.WriteAllText(fullPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
