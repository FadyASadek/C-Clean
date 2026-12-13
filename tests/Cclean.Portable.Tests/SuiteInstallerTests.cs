using System.Collections;
using System.IO;
using System.IO.Packaging;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Navigation;
using System.Windows.Threading;
using System.Xml.Linq;
using Cclean.SuiteInstaller;
using Xunit;

namespace Cclean.Portable.Tests;

public sealed class SuiteInstallerTests
{
    private static readonly (string Key, object[] Args, string[] ExpectedTokens)[] ParameterizedFormatCases =
    [
        (SuiteTextKeys.InstallingProgressFormat, ["C-Clean", 1, 2], ["C-Clean", "1", "2"]),
        (SuiteTextKeys.MissingInstallerNoticeFormat, ["C-Clean, Battery Doctor"], ["C-Clean, Battery Doctor"]),
        (SuiteTextKeys.LaunchFailedFormat, ["C-Clean", @"E:\Sandbox\CClean.exe"], ["C-Clean", @"E:\Sandbox\CClean.exe"]),
        (SuiteTextKeys.StepFailedFormat, ["Battery Doctor", 1, "Access denied"], ["Battery Doctor", "1", "Access denied"]),
        (SuiteTextKeys.StepFailedNoDetailFormat, ["Battery Doctor", 2], ["Battery Doctor", "2"])
    ];

    [Fact]
    public void SuiteLocalizationCatalog_AllKeys_Have100PercentEnArParityNonEmptyAndFormatCleanly()
    {
        string[] definedKeys = typeof(SuiteTextKeys)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(field => field.IsLiteral && !field.IsInitOnly && field.FieldType == typeof(string))
            .Select(field => Assert.IsType<string>(field.GetRawConstantValue()))
            .ToArray();

        Assert.NotEmpty(definedKeys);
        Assert.Equal(definedKeys.Length, definedKeys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(SuiteLocalizationCatalog.English.Count, SuiteLocalizationCatalog.Arabic.Count);
        Assert.Equal(definedKeys.Length, SuiteLocalizationCatalog.English.Count);

        Assert.All(definedKeys, key =>
        {
            Assert.True(SuiteLocalizationCatalog.English.TryGetValue(key, out string? englishText), $"Missing English key: {key}");
            Assert.True(SuiteLocalizationCatalog.Arabic.TryGetValue(key, out string? arabicText), $"Missing Arabic key: {key}");
            Assert.False(string.IsNullOrWhiteSpace(englishText), $"Empty English value for key: {key}");
            Assert.False(string.IsNullOrWhiteSpace(arabicText), $"Empty Arabic value for key: {key}");
            Assert.Equal(englishText, SuiteLocalizationCatalog.Get(SuiteLanguage.English, key));
            Assert.Equal(arabicText, SuiteLocalizationCatalog.Get(SuiteLanguage.Arabic, key));
        });

        string[] discoveredParameterizedKeys = definedKeys
            .Where(key =>
                SuiteLocalizationCatalog.English[key].Contains('{', StringComparison.Ordinal)
                || SuiteLocalizationCatalog.Arabic[key].Contains('{', StringComparison.Ordinal))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();

        string[] testedParameterizedKeys = ParameterizedFormatCases
            .Select(formatCase => formatCase.Key)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(discoveredParameterizedKeys, testedParameterizedKeys);

        foreach ((string key, object[] args, string[] expectedTokens) in ParameterizedFormatCases)
        {
            foreach (SuiteLanguage language in new[] { SuiteLanguage.English, SuiteLanguage.Arabic })
            {
                string formatted = SuiteLocalizationCatalog.Format(language, key, args);
                Assert.False(string.IsNullOrWhiteSpace(formatted));
                Assert.DoesNotContain("{0", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{1", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{2", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("}", formatted, StringComparison.Ordinal);

                foreach (string token in expectedTokens)
                {
                    Assert.Contains(token, formatted, StringComparison.Ordinal);
                }
            }
        }

        SuiteLocalizationService loc = new(SuiteLanguage.English);
        List<string?> changedProperties = [];
        int languageChangedCount = 0;

        loc.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);
        loc.LanguageChanged += (_, _) => languageChangedCount++;

        Assert.Equal(SuiteLanguage.English, loc.CurrentLanguage);
        Assert.True(loc.IsEnglish);
        Assert.False(loc.IsArabic);
        Assert.Equal(FlowDirection.LeftToRight, loc.RootFlowDirection);
        Assert.Equal(
            SuiteLocalizationCatalog.Get(SuiteLanguage.English, SuiteTextKeys.InstallSelectedAppsButton),
            loc[SuiteTextKeys.InstallSelectedAppsButton]);

        loc.SetLanguage(SuiteLanguage.English);
        Assert.Empty(changedProperties);
        Assert.Equal(0, languageChangedCount);

        loc.ToggleLanguage();

        Assert.Equal(SuiteLanguage.Arabic, loc.CurrentLanguage);
        Assert.True(loc.IsArabic);
        Assert.False(loc.IsEnglish);
        Assert.Equal(FlowDirection.RightToLeft, loc.RootFlowDirection);
        Assert.Equal(1, languageChangedCount);
        Assert.Contains(Binding.IndexerName, changedProperties);
        Assert.Contains(nameof(SuiteLocalizationService.CurrentLanguage), changedProperties);
        Assert.Contains(nameof(SuiteLocalizationService.IsArabic), changedProperties);
        Assert.Contains(nameof(SuiteLocalizationService.IsEnglish), changedProperties);
        Assert.Contains(nameof(SuiteLocalizationService.RootFlowDirection), changedProperties);
        Assert.Equal(
            SuiteLocalizationCatalog.Get(SuiteLanguage.Arabic, SuiteTextKeys.InstallSelectedAppsButton),
            loc[SuiteTextKeys.InstallSelectedAppsButton]);
        Assert.Equal(
            SuiteLocalizationCatalog.Format(SuiteLanguage.Arabic, SuiteTextKeys.InstallingProgressFormat, "C-Clean", 1, 2),
            loc.Format(SuiteTextKeys.InstallingProgressFormat, "C-Clean", 1, 2));

        changedProperties.Clear();
        loc.ToggleLanguage();

        Assert.Equal(SuiteLanguage.English, loc.CurrentLanguage);
        Assert.True(loc.IsEnglish);
        Assert.False(loc.IsArabic);
        Assert.Equal(FlowDirection.LeftToRight, loc.RootFlowDirection);
        Assert.Equal(2, languageChangedCount);
        Assert.Contains(Binding.IndexerName, changedProperties);
        Assert.Contains(nameof(SuiteLocalizationService.RootFlowDirection), changedProperties);
        Assert.Equal(
            SuiteLocalizationCatalog.Get(SuiteLanguage.English, SuiteTextKeys.InstallSelectedAppsButton),
            loc[SuiteTextKeys.InstallSelectedAppsButton]);
    }

    [Fact]
    public void SuiteCliOptions_Parse_ParsesSilentAppsDesktopShortcutPayloadsAndSandboxFlags()
    {
        SuiteCliOptions fullOptions = SuiteCliOptions.Parse(
        [
            "--silent",
            "--apps", "cclean,battery-doctor",
            "--no-desktop-shortcut",
            "--cclean-setup", @"E:\sb\c.exe",
            "--battery-doctor-setup", @"E:\sb\b.exe",
            "--cclean-install-dir", @"E:\sb\ci",
            "--cclean-data-dir", @"E:\sb\cd",
            "--battery-doctor-install-dir", @"E:\sb\bi",
            "--battery-doctor-data-dir", @"E:\sb\bd",
            "--skip-shortcuts",
            "--skip-task",
            "--skip-registry"
        ]);

        Assert.True(fullOptions.Silent);
        Assert.True(fullOptions.InstallCclean);
        Assert.True(fullOptions.InstallBatteryDoctor);
        Assert.False(fullOptions.CreateDesktopShortcuts);
        Assert.Equal(@"E:\sb\c.exe", fullOptions.CcleanSetupPath);
        Assert.Equal(@"E:\sb\b.exe", fullOptions.BatteryDoctorSetupPath);
        Assert.Equal(@"E:\sb\ci", fullOptions.CcleanInstallDirectory);
        Assert.Equal(@"E:\sb\cd", fullOptions.CcleanDataDirectory);
        Assert.Equal(@"E:\sb\bi", fullOptions.BatteryDoctorInstallDirectory);
        Assert.Equal(@"E:\sb\bd", fullOptions.BatteryDoctorDataDirectory);
        Assert.True(fullOptions.SkipShortcuts);
        Assert.True(fullOptions.SkipTask);
        Assert.True(fullOptions.SkipRegistry);

        SuiteInstallRequest convertedRequest = fullOptions.ToInstallRequest(@"E:\sb");
        Assert.True(convertedRequest.InstallCclean);
        Assert.True(convertedRequest.InstallBatteryDoctor);
        Assert.False(convertedRequest.CreateDesktopShortcuts);
        Assert.Equal(@"E:\sb\c.exe", convertedRequest.CcleanSetupPath);
        Assert.Equal(@"E:\sb\b.exe", convertedRequest.BatteryDoctorSetupPath);
        Assert.Equal(@"E:\sb\ci", convertedRequest.CcleanInstallDirectory);
        Assert.Equal(@"E:\sb\cd", convertedRequest.CcleanDataDirectory);
        Assert.Equal(@"E:\sb\bi", convertedRequest.BatteryDoctorInstallDirectory);
        Assert.Equal(@"E:\sb\bd", convertedRequest.BatteryDoctorDataDirectory);
        Assert.True(convertedRequest.SkipShortcuts);
        Assert.True(convertedRequest.SkipTask);
        Assert.True(convertedRequest.SkipRegistry);
        Assert.Equal(@"E:\sb", convertedRequest.SuiteBaseDirectory);

        SuiteCliOptions ccleanOnly = SuiteCliOptions.Parse(["--apps", "cclean"]);
        Assert.False(ccleanOnly.Silent);
        Assert.True(ccleanOnly.InstallCclean);
        Assert.False(ccleanOnly.InstallBatteryDoctor);
        Assert.True(ccleanOnly.CreateDesktopShortcuts);
        Assert.False(ccleanOnly.SkipShortcuts);
        Assert.False(ccleanOnly.SkipTask);
        Assert.False(ccleanOnly.SkipRegistry);

        SuiteCliOptions batteryDoctorOnly = SuiteCliOptions.Parse(["--apps", "battery-doctor"]);
        Assert.False(batteryDoctorOnly.Silent);
        Assert.False(batteryDoctorOnly.InstallCclean);
        Assert.True(batteryDoctorOnly.InstallBatteryDoctor);
        Assert.True(batteryDoctorOnly.CreateDesktopShortcuts);
        Assert.False(batteryDoctorOnly.SkipShortcuts);
        Assert.False(batteryDoctorOnly.SkipTask);
        Assert.False(batteryDoctorOnly.SkipRegistry);

        Assert.Throws<ArgumentException>(() => SuiteCliOptions.Parse(["--apps", "unknown-app"]));
    }

    [Fact]
    public async Task SuiteViewModel_AppSelectionValidation_DisablesInstallWhenZeroAppsSelectedAndReEnablesOnTick()
    {
        using SuiteTestSandbox sandbox = new();
        CreateDummySuitePayloads(sandbox);

        SpySuiteProcessRunner spyRunner = new();
        SuiteInstallerEngine engine = new(spyRunner, typeof(SuiteInstallerTests).Assembly);
        SuiteViewModel viewModel = new(
            engine,
            new SuiteLocalizationService(SuiteLanguage.English),
            CreateSandboxCliOptions(sandbox, skipShortcuts: false),
            sandbox.RootPath);

        int canExecuteChangedCount = 0;
        viewModel.InstallCommand.CanExecuteChanged += (_, _) => canExecuteChangedCount++;

        Assert.True(viewModel.InstallCclean);
        Assert.True(viewModel.InstallBatteryDoctor);
        Assert.True(viewModel.CreateDesktopShortcuts);
        Assert.True(viewModel.HasSelectedApps);
        Assert.True(viewModel.CanInstall);
        Assert.True(viewModel.InstallCommand.CanExecute(null));
        Assert.False(viewModel.ShowSelectAtLeastOneHint);
        Assert.False(viewModel.ShowMissingInstallerNotice);

        viewModel.InstallCclean = false;
        Assert.True(viewModel.HasSelectedApps);
        Assert.True(viewModel.CanInstall);
        Assert.True(viewModel.InstallCommand.CanExecute(null));
        Assert.False(viewModel.ShowSelectAtLeastOneHint);

        viewModel.InstallBatteryDoctor = false;
        Assert.False(viewModel.HasSelectedApps);
        Assert.False(viewModel.CanInstall);
        Assert.False(viewModel.InstallCommand.CanExecute(null));
        Assert.True(viewModel.ShowSelectAtLeastOneHint);

        await viewModel.InstallAsync();
        Assert.Empty(spyRunner.InstallerCalls);
        Assert.True(viewModel.IsReady);
        Assert.False(viewModel.IsCompleted);

        viewModel.InstallBatteryDoctor = true;
        Assert.False(viewModel.InstallCclean);
        Assert.True(viewModel.InstallBatteryDoctor);
        Assert.True(viewModel.HasSelectedApps);
        Assert.True(viewModel.CanInstall);
        Assert.True(viewModel.InstallCommand.CanExecute(null));
        Assert.False(viewModel.ShowSelectAtLeastOneHint);
        Assert.True(canExecuteChangedCount >= 3);
    }

    [Fact]
    public async Task SuiteInstallerEngine_InstallSelectedAsync_RunsSequentialChildInstallersWithExactFlagsAndResolvesAdjacentPayloads()
    {
        using SuiteTestSandbox sandbox = new();
        (string ccleanPayloadPath, string batteryDoctorPayloadPath) = CreateDummySuitePayloads(sandbox);

        string ccleanInstallDir = sandbox.CreateSubPath(@"installed\cclean");
        string ccleanDataDir = sandbox.CreateSubPath(@"data\cclean");
        string batteryInstallDir = sandbox.CreateSubPath(@"installed\battery-doctor");
        string batteryDataDir = sandbox.CreateSubPath(@"data\battery-doctor");

        SpySuiteProcessRunner spyRunner = new();
        SuiteInstallerEngine engine = new(spyRunner, typeof(SuiteInstallerTests).Assembly);
        RecordingProgress<SuiteInstallProgress> progress = new();

        SuiteInstallRequest requestA = new()
        {
            InstallCclean = true,
            InstallBatteryDoctor = true,
            CreateDesktopShortcuts = true,
            CcleanInstallDirectory = ccleanInstallDir,
            CcleanDataDirectory = ccleanDataDir,
            BatteryDoctorInstallDirectory = batteryInstallDir,
            BatteryDoctorDataDirectory = batteryDataDir,
            SkipShortcuts = true,
            SkipTask = true,
            SkipRegistry = true,
            SuiteBaseDirectory = sandbox.RootPath
        };

        SuiteInstallResult resultA = await engine.InstallSelectedAsync(requestA, progress);

        Assert.True(resultA.AllSucceeded);
        Assert.Equal(2, resultA.AppOutcomes.Count);
        Assert.Equal(1, spyRunner.MaxConcurrentInstallerCalls);
        Assert.Equal(2, spyRunner.InstallerCalls.Count);
        SuiteInstallProgress[] expectedProgress =
        [
            new SuiteInstallProgress(0, 2, SuiteAppId.Cclean),
            new SuiteInstallProgress(1, 2, SuiteAppId.BatteryDoctor)
        ];
        Assert.Equal(expectedProgress, progress.Reports.ToArray());

        RecordedInstallerCall ccleanCall = spyRunner.InstallerCalls[0];
        string[] expectedCcleanArgsA =
        [
            "--silent",
            "--desktop-shortcut",
            "--install-dir",
            ccleanInstallDir,
            "--data-dir",
            ccleanDataDir,
            "--skip-shortcuts",
            "--skip-task",
            "--skip-registry"
        ];
        Assert.Equal(ccleanPayloadPath, ccleanCall.ExecutablePath);
        Assert.Equal(expectedCcleanArgsA, ccleanCall.Arguments.ToArray());
        Assert.Equal(SuiteAppId.Cclean, resultA.AppOutcomes[0].AppId);
        Assert.True(resultA.AppOutcomes[0].Succeeded);
        Assert.Equal(
            Path.Combine(ccleanInstallDir, SuiteInstallerEngine.CcleanExecutableName),
            resultA.AppOutcomes[0].InstalledExecutablePath);

        RecordedInstallerCall batteryDoctorCall = spyRunner.InstallerCalls[1];
        string[] expectedBatteryDoctorArgsA =
        [
            "--silent",
            "--install-dir",
            batteryInstallDir,
            "--data-dir",
            batteryDataDir,
            "--skip-shortcuts",
            "--skip-task",
            "--skip-registry"
        ];
        Assert.Equal(batteryDoctorPayloadPath, batteryDoctorCall.ExecutablePath);
        Assert.DoesNotContain("--desktop-shortcut", batteryDoctorCall.Arguments);
        Assert.DoesNotContain("--no-desktop-shortcut", batteryDoctorCall.Arguments);
        Assert.Equal(expectedBatteryDoctorArgsA, batteryDoctorCall.Arguments.ToArray());
        Assert.Equal(SuiteAppId.BatteryDoctor, resultA.AppOutcomes[1].AppId);
        Assert.True(resultA.AppOutcomes[1].Succeeded);
        Assert.Equal(
            Path.Combine(batteryInstallDir, SuiteInstallerEngine.BatteryDoctorExecutableName),
            resultA.AppOutcomes[1].InstalledExecutablePath);

        spyRunner.ResetCalls();
        SuiteInstallRequest requestB = requestA with
        {
            InstallCclean = true,
            InstallBatteryDoctor = false,
            CreateDesktopShortcuts = false
        };

        SuiteInstallResult resultB = await engine.InstallSelectedAsync(requestB);

        Assert.True(resultB.AllSucceeded);
        SuiteAppInstallOutcome outcomeB = Assert.Single(resultB.AppOutcomes);
        Assert.Equal(SuiteAppId.Cclean, outcomeB.AppId);
        RecordedInstallerCall callB = Assert.Single(spyRunner.InstallerCalls);
        Assert.Equal(ccleanPayloadPath, callB.ExecutablePath);
        Assert.Contains("--silent", callB.Arguments);
        Assert.Contains("--no-desktop-shortcut", callB.Arguments);
        Assert.DoesNotContain("--desktop-shortcut", callB.Arguments);
        Assert.DoesNotContain(
            spyRunner.InstallerCalls,
            call => call.ExecutablePath.EndsWith(SuiteInstallerEngine.BatteryDoctorSetupFileName, StringComparison.OrdinalIgnoreCase));

        spyRunner.ResetCalls();
        SuiteInstallRequest requestC = requestA with
        {
            InstallCclean = false,
            InstallBatteryDoctor = true,
            CreateDesktopShortcuts = false
        };

        SuiteInstallResult resultC = await engine.InstallSelectedAsync(requestC);

        Assert.True(resultC.AllSucceeded);
        SuiteAppInstallOutcome outcomeC = Assert.Single(resultC.AppOutcomes);
        Assert.Equal(SuiteAppId.BatteryDoctor, outcomeC.AppId);
        RecordedInstallerCall callC = Assert.Single(spyRunner.InstallerCalls);
        Assert.Equal(batteryDoctorPayloadPath, callC.ExecutablePath);
        Assert.Contains("--silent", callC.Arguments);
        Assert.Contains("--no-desktop-shortcut", callC.Arguments);
        Assert.DoesNotContain("--desktop-shortcut", callC.Arguments);
        Assert.DoesNotContain(
            spyRunner.InstallerCalls,
            call => call.ExecutablePath.EndsWith(SuiteInstallerEngine.CcleanSetupFileName, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SuiteViewModel_InstallSuccessAndFailure_UpdatesLaunchButtonsAndErrorStateCleanly()
    {
        using SuiteTestSandbox sandbox = new();
        CreateDummySuitePayloads(sandbox);

        SuiteCliOptions sandboxCli = CreateSandboxCliOptions(sandbox, skipShortcuts: true);
        string expectedCcleanExe = Path.Combine(
            sandboxCli.CcleanInstallDirectory!,
            SuiteInstallerEngine.CcleanExecutableName);
        string expectedBatteryDoctorExe = Path.Combine(
            sandboxCli.BatteryDoctorInstallDirectory!,
            SuiteInstallerEngine.BatteryDoctorExecutableName);

        SpySuiteProcessRunner successRunner = new();
        SuiteViewModel successVm = new(
            new SuiteInstallerEngine(successRunner, typeof(SuiteInstallerTests).Assembly),
            new SuiteLocalizationService(SuiteLanguage.English),
            sandboxCli,
            sandbox.RootPath);

        await successVm.InstallAsync();

        Assert.False(successVm.IsReady);
        Assert.False(successVm.IsInstalling);
        Assert.True(successVm.IsCompleted);
        Assert.False(successVm.HasError);
        Assert.False(successVm.ShowRetryButton);
        Assert.Equal(100d, successVm.ProgressPercent);
        Assert.True(successVm.CcleanInstalled);
        Assert.False(successVm.CcleanFailed);
        Assert.True(successVm.BatteryDoctorInstalled);
        Assert.False(successVm.BatteryDoctorFailed);
        Assert.Equal(
            SuiteLocalizationCatalog.Get(SuiteLanguage.English, SuiteTextKeys.CompletedHeadline),
            successVm.ResultHeadline);
        Assert.True(successVm.LaunchCcleanCommand.CanExecute(null));
        Assert.True(successVm.LaunchBatteryDoctorCommand.CanExecute(null));

        successVm.LaunchCcleanCommand.Execute(null);
        successVm.LaunchBatteryDoctorCommand.Execute(null);

        string[] expectedLaunchOrder = [expectedCcleanExe, expectedBatteryDoctorExe];
        Assert.Equal(expectedLaunchOrder, successRunner.LaunchedAppPaths.ToArray());

        SpySuiteProcessRunner partialFailureRunner = new((executablePath, _) =>
            executablePath.EndsWith(SuiteInstallerEngine.BatteryDoctorSetupFileName, StringComparison.OrdinalIgnoreCase)
                ? new SuiteProcessOutcome(1, "Simulated Battery Doctor setup failure", FailedToStart: false, ErrorMessage: "Simulated Battery Doctor setup failure")
                : new SuiteProcessOutcome(0, string.Empty, FailedToStart: false));

        SuiteViewModel partialFailureVm = new(
            new SuiteInstallerEngine(partialFailureRunner, typeof(SuiteInstallerTests).Assembly),
            new SuiteLocalizationService(SuiteLanguage.English),
            sandboxCli,
            sandbox.RootPath);

        await partialFailureVm.InstallAsync();

        Assert.True(partialFailureVm.IsCompleted);
        Assert.True(partialFailureVm.HasError);
        Assert.True(partialFailureVm.HasErrorDetails);
        Assert.True(partialFailureVm.ShowRetryButton);
        Assert.True(partialFailureVm.CcleanInstalled);
        Assert.False(partialFailureVm.CcleanFailed);
        Assert.False(partialFailureVm.BatteryDoctorInstalled);
        Assert.True(partialFailureVm.BatteryDoctorFailed);
        Assert.Equal(
            SuiteLocalizationCatalog.Get(SuiteLanguage.English, SuiteTextKeys.PartialCompletedHeadline),
            partialFailureVm.ResultHeadline);
        Assert.Contains("Battery Doctor", partialFailureVm.ErrorDetails, StringComparison.Ordinal);
        Assert.Contains("Simulated Battery Doctor setup failure", partialFailureVm.ErrorDetails, StringComparison.Ordinal);
        Assert.True(partialFailureVm.LaunchCcleanCommand.CanExecute(null));
        Assert.False(partialFailureVm.LaunchBatteryDoctorCommand.CanExecute(null));

        partialFailureVm.LaunchBatteryDoctorCommand.Execute(null);
        Assert.Empty(partialFailureRunner.LaunchedAppPaths);

        partialFailureVm.LaunchCcleanCommand.Execute(null);
        Assert.Equal(expectedCcleanExe, Assert.Single(partialFailureRunner.LaunchedAppPaths));

        using SuiteTestSandbox missingPayloadSandbox = new();
        SpySuiteProcessRunner missingPayloadRunner = new();
        SuiteViewModel missingPayloadVm = new(
            new SuiteInstallerEngine(missingPayloadRunner, typeof(SuiteInstallerTests).Assembly),
            new SuiteLocalizationService(SuiteLanguage.English),
            CreateSandboxCliOptions(missingPayloadSandbox, skipShortcuts: true),
            missingPayloadSandbox.RootPath);

        Assert.True(missingPayloadVm.ShowMissingInstallerNotice);
        Assert.Equal(
            SuiteLocalizationCatalog.Format(
                SuiteLanguage.English,
                SuiteTextKeys.MissingInstallerNoticeFormat,
                "C-Clean, Battery Doctor"),
            missingPayloadVm.MissingInstallerNoticeText);

        await missingPayloadVm.InstallAsync();

        Assert.Empty(missingPayloadRunner.InstallerCalls);
        Assert.True(missingPayloadVm.IsCompleted);
        Assert.True(missingPayloadVm.HasError);
        Assert.True(missingPayloadVm.HasErrorDetails);
        Assert.False(missingPayloadVm.CcleanInstalled);
        Assert.True(missingPayloadVm.CcleanFailed);
        Assert.False(missingPayloadVm.BatteryDoctorInstalled);
        Assert.True(missingPayloadVm.BatteryDoctorFailed);
        Assert.False(missingPayloadVm.LaunchCcleanCommand.CanExecute(null));
        Assert.False(missingPayloadVm.LaunchBatteryDoctorCommand.CanExecute(null));
        Assert.Equal(
            SuiteLocalizationCatalog.Get(SuiteLanguage.English, SuiteTextKeys.FailedHeadline),
            missingPayloadVm.ResultHeadline);
        Assert.Equal(
            SuiteLocalizationCatalog.Get(SuiteLanguage.English, SuiteTextKeys.FailedSubtitle),
            missingPayloadVm.ResultSubtitle);
        Assert.Contains(SuiteInstallerEngine.CcleanSetupFileName, missingPayloadVm.ErrorDetails, StringComparison.Ordinal);
        Assert.Contains(SuiteInstallerEngine.BatteryDoctorSetupFileName, missingPayloadVm.ErrorDetails, StringComparison.Ordinal);

        missingPayloadVm.SetArabicCommand.Execute(null);
        Assert.Equal(
            SuiteLocalizationCatalog.Get(SuiteLanguage.Arabic, SuiteTextKeys.FailedHeadline),
            missingPayloadVm.ResultHeadline);
        Assert.Equal(
            SuiteLocalizationCatalog.Get(SuiteLanguage.Arabic, SuiteTextKeys.FailedSubtitle),
            missingPayloadVm.ResultSubtitle);
        Assert.Contains("فشل تثبيت", missingPayloadVm.ErrorDetails, StringComparison.Ordinal);
    }

    [Fact]
    public void SuiteWindow_StaThread_RendersBilingualControlsAndFlipsRtlLtrLive()
    {
        using SuiteTestSandbox sandbox = new();
        CreateDummySuitePayloads(sandbox);

        RunOnStaThread(() =>
        {
            _ = PackUriHelper.UriSchemePack;
            Application app = Application.Current ?? CreateApplicationSafely();
            ResourceDictionary suiteResources = LoadSuiteAppResourcesDictionary();

            using SuiteResourceAssemblyScope resourceAssemblyScope = new(typeof(SuiteWindow).Assembly);
            app.Resources.MergedDictionaries.Add(suiteResources);

            SuiteWindow? window = null;
            try
            {
                SpySuiteProcessRunner spyRunner = new();
                SuiteInstallerEngine engine = new(spyRunner, typeof(SuiteInstallerTests).Assembly);
                SuiteViewModel viewModel = new(
                    engine,
                    new SuiteLocalizationService(SuiteLanguage.English),
                    CreateSandboxCliOptions(sandbox, skipShortcuts: false),
                    sandbox.RootPath);

                window = new SuiteWindow(viewModel);
                FlushWpfDispatcher();

                Assert.Equal(FlowDirection.LeftToRight, window.FlowDirection);
                Assert.Equal(
                    SuiteLocalizationCatalog.Get(SuiteLanguage.English, SuiteTextKeys.WindowTitle),
                    window.Title);
                Assert.NotNull(window.Icon);
                Assert.True(window.Icon.Width > 0);
                Assert.True(window.Icon.Height > 0);

                Button installButton = FindRequiredBoundElement<Button>(window, Button.CommandProperty, nameof(SuiteViewModel.InstallCommand));
                Button arabicButton = FindRequiredBoundElement<Button>(window, Button.CommandProperty, nameof(SuiteViewModel.SetArabicCommand));
                Button englishButton = FindRequiredBoundElement<Button>(window, Button.CommandProperty, nameof(SuiteViewModel.SetEnglishCommand));
                CheckBox ccleanCheckBox = FindRequiredBoundElement<CheckBox>(window, CheckBox.IsCheckedProperty, nameof(SuiteViewModel.InstallCclean));
                CheckBox batteryDoctorCheckBox = FindRequiredBoundElement<CheckBox>(window, CheckBox.IsCheckedProperty, nameof(SuiteViewModel.InstallBatteryDoctor));
                CheckBox desktopShortcutsCheckBox = FindRequiredBoundElement<CheckBox>(window, CheckBox.IsCheckedProperty, nameof(SuiteViewModel.CreateDesktopShortcuts));
                TextBlock heroTitleBlock = FindRequiredBoundElement<TextBlock>(window, TextBlock.TextProperty, $"Loc[{SuiteTextKeys.HeroTitle}]");
                TextBlock headerTitleBlock = FindRequiredBoundElement<TextBlock>(window, TextBlock.TextProperty, $"Loc[{SuiteTextKeys.HeaderTitle}]");
                Border languageSwitcherBorder = FindRequiredBoundElement<Border>(window, FrameworkElement.ToolTipProperty, $"Loc[{SuiteTextKeys.LanguageToggleTooltip}]");

                Assert.Same(viewModel.InstallCommand, installButton.Command);
                Assert.Same(viewModel.SetArabicCommand, arabicButton.Command);
                Assert.Same(viewModel.SetEnglishCommand, englishButton.Command);
                Assert.True(ccleanCheckBox.IsChecked);
                Assert.True(batteryDoctorCheckBox.IsChecked);
                Assert.True(desktopShortcutsCheckBox.IsChecked);
                Assert.Equal(
                    SuiteLocalizationCatalog.Get(SuiteLanguage.English, SuiteTextKeys.InstallSelectedAppsButton),
                    Assert.IsType<string>(installButton.Content));
                Assert.Equal(
                    SuiteLocalizationCatalog.Get(SuiteLanguage.English, SuiteTextKeys.HeroTitle),
                    heroTitleBlock.Text);

                viewModel.SetArabicCommand.Execute(null);
                FlushWpfDispatcher();

                Assert.Equal(FlowDirection.RightToLeft, window.FlowDirection);
                Assert.Equal(FlowDirection.RightToLeft, heroTitleBlock.FlowDirection);
                Assert.Equal(FlowDirection.LeftToRight, headerTitleBlock.FlowDirection);
                Assert.Equal(FlowDirection.LeftToRight, languageSwitcherBorder.FlowDirection);
                Assert.Equal(
                    SuiteLocalizationCatalog.Get(SuiteLanguage.Arabic, SuiteTextKeys.WindowTitle),
                    window.Title);
                Assert.Equal(
                    SuiteLocalizationCatalog.Get(SuiteLanguage.Arabic, SuiteTextKeys.InstallSelectedAppsButton),
                    Assert.IsType<string>(installButton.Content));
                Assert.Equal(
                    SuiteLocalizationCatalog.Get(SuiteLanguage.Arabic, SuiteTextKeys.HeroTitle),
                    heroTitleBlock.Text);

                viewModel.SetEnglishCommand.Execute(null);
                FlushWpfDispatcher();

                Assert.Equal(FlowDirection.LeftToRight, window.FlowDirection);
                Assert.Equal(FlowDirection.LeftToRight, heroTitleBlock.FlowDirection);
                Assert.Equal(
                    SuiteLocalizationCatalog.Get(SuiteLanguage.English, SuiteTextKeys.WindowTitle),
                    window.Title);
                Assert.Equal(
                    SuiteLocalizationCatalog.Get(SuiteLanguage.English, SuiteTextKeys.InstallSelectedAppsButton),
                    Assert.IsType<string>(installButton.Content));
                Assert.Equal(
                    SuiteLocalizationCatalog.Get(SuiteLanguage.English, SuiteTextKeys.HeroTitle),
                    heroTitleBlock.Text);
            }
            finally
            {
                if (window is not null)
                {
                    window.Close();
                    window.DataContext = null;
                }

                app.Resources.MergedDictionaries.Remove(suiteResources);
            }
        });
    }

    private static (string CcleanPayloadPath, string BatteryDoctorPayloadPath) CreateDummySuitePayloads(SuiteTestSandbox sandbox)
    {
        string ccleanPayloadPath = sandbox.CreateDummyFile(
            Path.Combine(SuiteInstallerEngine.InstallersFolderName, SuiteInstallerEngine.CcleanSetupFileName));
        string batteryDoctorPayloadPath = sandbox.CreateDummyFile(
            Path.Combine(SuiteInstallerEngine.InstallersFolderName, SuiteInstallerEngine.BatteryDoctorSetupFileName));
        return (ccleanPayloadPath, batteryDoctorPayloadPath);
    }

    private static SuiteCliOptions CreateSandboxCliOptions(SuiteTestSandbox sandbox, bool skipShortcuts) =>
        new(
            Silent: false,
            InstallCclean: true,
            InstallBatteryDoctor: true,
            CreateDesktopShortcuts: true,
            CcleanSetupPath: null,
            BatteryDoctorSetupPath: null,
            CcleanInstallDirectory: sandbox.CreateSubPath(@"installed\cclean"),
            CcleanDataDirectory: sandbox.CreateSubPath(@"data\cclean"),
            BatteryDoctorInstallDirectory: sandbox.CreateSubPath(@"installed\battery-doctor"),
            BatteryDoctorDataDirectory: sandbox.CreateSubPath(@"data\battery-doctor"),
            SkipShortcuts: skipShortcuts,
            SkipTask: true,
            SkipRegistry: true);

    private static void RunOnStaThread(Action action)
    {
        ExceptionDispatchInfo? capturedException = null;
        Thread staThread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                capturedException = ExceptionDispatchInfo.Capture(ex);
            }
        })
        {
            IsBackground = true
        };

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        staThread.Join();

        capturedException?.Throw();
    }

    private static void FlushWpfDispatcher()
    {
        DispatcherFrame frame = new();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new DispatcherOperationCallback(_ =>
            {
                frame.Continue = false;
                return null;
            }),
            null);
        Dispatcher.PushFrame(frame);
    }

    private static Application CreateApplicationSafely()
    {
        try
        {
            return new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };
        }
        catch (InvalidOperationException) when (Application.Current is not null)
        {
            return Application.Current;
        }
    }

    // SuiteInstaller App.xaml has an <Application> root rather than <ResourceDictionary>, so its inner dictionary is parsed standalone to avoid creating a second Application singleton.
    private static ResourceDictionary LoadSuiteAppResourcesDictionary()
    {
        string appXamlPath = Path.Combine(LocateRepositoryRoot(), "src", "Cclean.SuiteInstaller", "App.xaml");
        Assert.True(File.Exists(appXamlPath), $"Expected SuiteInstaller App.xaml at '{appXamlPath}'.");

        XDocument document = XDocument.Load(appXamlPath);
        XElement root = document.Root
            ?? throw new InvalidOperationException($"SuiteInstaller App.xaml at '{appXamlPath}' has no root element.");

        XNamespace presentationNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XElement resourceDictionaryElement = root
            .Element(presentationNamespace + "Application.Resources")
            ?.Element(presentationNamespace + "ResourceDictionary")
            ?? throw new InvalidOperationException($"SuiteInstaller App.xaml at '{appXamlPath}' does not define Application.Resources.");

        XElement standaloneDictionary = new(resourceDictionaryElement);
        foreach (XAttribute namespaceAttribute in root.Attributes().Where(attribute => attribute.IsNamespaceDeclaration))
        {
            if (standaloneDictionary.Attribute(namespaceAttribute.Name) is null)
            {
                standaloneDictionary.Add(new XAttribute(namespaceAttribute.Name, namespaceAttribute.Value));
            }
        }

        ResourceDictionary suiteResources = Assert.IsType<ResourceDictionary>(XamlReader.Parse(standaloneDictionary.ToString()));
        foreach (DictionaryEntry entry in suiteResources)
        {
            if (entry.Value is Freezable freezable && freezable.CanFreeze)
            {
                freezable.Freeze();
            }
        }

        return suiteResources;
    }

    private static string LocateRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "cclean.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate repository root containing 'cclean.sln' starting from '{AppContext.BaseDirectory}'.");
    }

    private static TElement FindRequiredBoundElement<TElement>(
        DependencyObject root,
        DependencyProperty property,
        string bindingPath)
        where TElement : DependencyObject
    {
        IReadOnlyList<TElement> matches = FindAllBoundElements<TElement>(root, property, bindingPath);
        if (matches.Count == 0)
        {
            throw new InvalidOperationException(
                $"Could not find {typeof(TElement).Name} with binding path '{bindingPath}' on {property.Name}.");
        }

        return matches[0];
    }

    private static IReadOnlyList<TElement> FindAllBoundElements<TElement>(
        DependencyObject root,
        DependencyProperty property,
        string bindingPath)
        where TElement : DependencyObject
    {
        List<TElement> matches = [];
        foreach (DependencyObject node in EnumerateLogicalTree(root))
        {
            if (node is not TElement candidate)
            {
                continue;
            }

            BindingExpression? expression = BindingOperations.GetBindingExpression(candidate, property);
            if (string.Equals(expression?.ParentBinding.Path?.Path, bindingPath, StringComparison.Ordinal))
            {
                matches.Add(candidate);
            }
        }

        return matches;
    }

    private static IEnumerable<DependencyObject> EnumerateLogicalTree(DependencyObject root)
    {
        Queue<DependencyObject> pending = new();
        pending.Enqueue(root);

        while (pending.Count > 0)
        {
            DependencyObject current = pending.Dequeue();
            yield return current;

            foreach (object child in LogicalTreeHelper.GetChildren(current))
            {
                if (child is DependencyObject dependencyChild)
                {
                    pending.Enqueue(dependencyChild);
                }
            }
        }
    }

    private sealed record RecordedInstallerCall(string ExecutablePath, IReadOnlyList<string> Arguments);

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        private readonly List<T> _reports = [];

        public IReadOnlyList<T> Reports => _reports;

        public void Report(T value) => _reports.Add(value);
    }

    private sealed class SpySuiteProcessRunner(
        Func<string, IReadOnlyList<string>, SuiteProcessOutcome>? outcomeResolver = null,
        Func<string, bool>? launchHandler = null) : ISuiteProcessRunner
    {
        private readonly object _syncRoot = new();
        private readonly List<RecordedInstallerCall> _installerCalls = [];
        private readonly List<string> _launchedAppPaths = [];
        private readonly Func<string, IReadOnlyList<string>, SuiteProcessOutcome> _outcomeResolver =
            outcomeResolver ?? ((_, _) => new SuiteProcessOutcome(0, string.Empty, FailedToStart: false));
        private readonly Func<string, bool> _launchHandler = launchHandler ?? (_ => true);

        private int _activeInstallerCalls;
        private int _maxConcurrentInstallerCalls;

        public IReadOnlyList<RecordedInstallerCall> InstallerCalls
        {
            get
            {
                lock (_syncRoot)
                {
                    return _installerCalls.ToArray();
                }
            }
        }

        public IReadOnlyList<string> LaunchedAppPaths
        {
            get
            {
                lock (_syncRoot)
                {
                    return _launchedAppPaths.ToArray();
                }
            }
        }

        public int MaxConcurrentInstallerCalls => Volatile.Read(ref _maxConcurrentInstallerCalls);

        public void ResetCalls()
        {
            lock (_syncRoot)
            {
                _installerCalls.Clear();
                _launchedAppPaths.Clear();
            }

            Interlocked.Exchange(ref _maxConcurrentInstallerCalls, 0);
        }

        public async Task<SuiteProcessOutcome> RunInstallerAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int activeCount = Interlocked.Increment(ref _activeInstallerCalls);
            UpdateMaxConcurrency(activeCount);
            try
            {
                await Task.Yield();
                string[] capturedArguments = arguments.ToArray();
                lock (_syncRoot)
                {
                    _installerCalls.Add(new RecordedInstallerCall(executablePath, capturedArguments));
                }

                return _outcomeResolver(executablePath, capturedArguments);
            }
            finally
            {
                Interlocked.Decrement(ref _activeInstallerCalls);
            }
        }

        public bool TryLaunchInstalledApp(string executablePath)
        {
            lock (_syncRoot)
            {
                _launchedAppPaths.Add(executablePath);
            }

            return _launchHandler(executablePath);
        }

        private void UpdateMaxConcurrency(int candidate)
        {
            while (true)
            {
                int current = Volatile.Read(ref _maxConcurrentInstallerCalls);
                if (candidate <= current)
                {
                    return;
                }

                if (Interlocked.CompareExchange(ref _maxConcurrentInstallerCalls, candidate, current) == current)
                {
                    return;
                }
            }
        }
    }

    // SuiteWindow.xaml references pack://application:,,,/Assets/cclean.ico without a ;component prefix, so xUnit's testhost entry assembly must temporarily redirect to Laptop-Care-Suite-Setup.
    private sealed class SuiteResourceAssemblyScope : IDisposable
    {
        private static readonly FieldInfo? ApplicationResourceAssemblyField = FindStaticAssemblyField(typeof(Application));
        private static readonly FieldInfo? BaseUriHelperResourceAssemblyField = FindStaticAssemblyField(typeof(BaseUriHelper));
        private static readonly FieldInfo? ResourceContainerAppManagerField = FindResourceContainerAppManagerField();

        private readonly Assembly? _previousApplicationAssembly;
        private readonly Assembly? _previousBaseUriHelperAssembly;
        private readonly object? _previousAppManagerWrapper;
        private bool _disposed;

        public SuiteResourceAssemblyScope(Assembly targetAssembly)
        {
            _previousApplicationAssembly = (Assembly?)ApplicationResourceAssemblyField?.GetValue(null);
            _previousBaseUriHelperAssembly = (Assembly?)BaseUriHelperResourceAssemblyField?.GetValue(null);
            _previousAppManagerWrapper = ResourceContainerAppManagerField?.GetValue(null);

            ApplicationResourceAssemblyField?.SetValue(null, targetAssembly);
            BaseUriHelperResourceAssemblyField?.SetValue(null, targetAssembly);
            ResourceContainerAppManagerField?.SetValue(null, null);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ResourceContainerAppManagerField?.SetValue(null, _previousAppManagerWrapper);
            BaseUriHelperResourceAssemblyField?.SetValue(null, _previousBaseUriHelperAssembly);
            ApplicationResourceAssemblyField?.SetValue(null, _previousApplicationAssembly);
        }

        private static FieldInfo? FindStaticAssemblyField(Type ownerType)
        {
            const BindingFlags Flags = BindingFlags.Static | BindingFlags.NonPublic;
            return ownerType.GetField("_resourceAssembly", Flags)
                ?? ownerType.GetFields(Flags).FirstOrDefault(field => field.FieldType == typeof(Assembly));
        }

        private static FieldInfo? FindResourceContainerAppManagerField()
        {
            Type? resourceContainerType = typeof(Application).Assembly.GetType("MS.Internal.AppModel.ResourceContainer");
            if (resourceContainerType is null)
            {
                return null;
            }

            const BindingFlags Flags = BindingFlags.Static | BindingFlags.NonPublic;
            return resourceContainerType.GetField("_applicationResourceManagerWrapper", Flags)
                ?? resourceContainerType.GetFields(Flags)
                    .FirstOrDefault(field => string.Equals(field.FieldType.Name, "ResourceManagerWrapper", StringComparison.Ordinal));
        }
    }

    private sealed class SuiteTestSandbox : IDisposable
    {
        private static readonly string SandboxesRoot = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, ".suite-installer-test-sandboxes"));

        private bool _disposed;

        public SuiteTestSandbox()
        {
            RootPath = Path.GetFullPath(Path.Combine(SandboxesRoot, Guid.NewGuid().ToString("N")));
            ThrowIfOnSystemDriveC(RootPath);
            Directory.CreateDirectory(RootPath);
        }

        public string RootPath { get; }

        public string CreateSubPath(string relativePath)
        {
            string fullPath = Path.GetFullPath(Path.Combine(RootPath, relativePath));
            ThrowIfOnSystemDriveC(fullPath);
            return fullPath;
        }

        public string CreateDummyFile(string relativePath)
        {
            string fullPath = CreateSubPath(relativePath);
            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                ThrowIfOnSystemDriveC(directory);
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(fullPath, "dummy-suite-installer-payload");
            return fullPath;
        }

        public static void ThrowIfOnSystemDriveC(string path)
        {
            string fullPath = Path.GetFullPath(path);
            if (fullPath.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase)
                || fullPath.StartsWith("C:/", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Refusing to touch C:\\ path in test sandbox: {fullPath}");
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ThrowIfOnSystemDriveC(RootPath);

            if (Directory.Exists(RootPath))
            {
                ClearReadOnlyAttributes(RootPath);
                Directory.Delete(RootPath, recursive: true);
            }

            TryDeleteEmptyParentRoot();
        }

        private static void ClearReadOnlyAttributes(string rootDirectory)
        {
            foreach (string filePath in Directory.EnumerateFiles(rootDirectory, "*", SearchOption.AllDirectories))
            {
                FileAttributes attributes = File.GetAttributes(filePath);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(filePath, FileAttributes.Normal);
                }
            }
        }

        private static void TryDeleteEmptyParentRoot()
        {
            try
            {
                if (Directory.Exists(SandboxesRoot))
                {
                    Directory.Delete(SandboxesRoot, recursive: false);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
