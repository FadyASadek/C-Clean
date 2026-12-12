using System.ComponentModel;
using Cclean.Drift;
using Cclean.Portable.Localization;

namespace Cclean.Portable.ViewModels;

public sealed record SpaceInsightActions(
    bool IsElevated,
    Action<string> OpenFolder,
    Func<SpaceInsightViewModel, Task> DisableHibernation,
    Func<bool> CanExecuteActions);

public sealed class SpaceInsightViewModel : INotifyPropertyChanged
{
    private readonly SpaceInsightItem _insight;
    private readonly LocalizationService _localization;
    private readonly SpaceInsightActions _actions;

    public SpaceInsightViewModel(
        SpaceInsightItem insight,
        LocalizationService localization,
        SpaceInsightActions actions)
    {
        ArgumentNullException.ThrowIfNull(insight);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(actions);

        _insight = insight;
        _localization = localization;
        _actions = actions;

        OpenFolderCommand = new RelayCommand(
            () => _actions.OpenFolder(_insight.FolderPath),
            () => CanOpenFolder && !string.IsNullOrWhiteSpace(_insight.FolderPath));

        DisableHibernationCommand = new AsyncRelayCommand(
            () => _actions.DisableHibernation(this),
            () => CanDisableHibernation && _actions.CanExecuteActions());
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id => _insight.Id;

    public SpaceInsightKind Kind => _insight.Kind;

    public string Title => _localization[_insight.TitleKey];

    public string Description => _localization[_insight.DescriptionKey];

    public string DisplayName => _insight.DisplayName;

    public bool HasDisplayName => !string.IsNullOrWhiteSpace(_insight.DisplayName);

    public string FolderPath => _insight.FolderPath;

    public long SizeBytes => _insight.SizeBytes;

    public string SizeText => DriftAnalyzer.FormatBytes(_insight.SizeBytes);

    public IReadOnlyList<string> TopSubItems => _insight.TopSubItems;

    public bool HasTopSubItems => _insight.TopSubItems.Count > 0;

    public string ReportOnlyBadgeText => _localization[PortableTextKeys.BadgeReportOnly];

    public bool CanOpenFolder => _insight.CanOpenFolder;

    public bool CanDisableHibernation => _insight.CanDisableHibernation && _actions.IsElevated;

    public bool ShowDisableHibernationRequiresAdmin => _insight.CanDisableHibernation && !_actions.IsElevated;

    public string OpenFolderButtonText => _localization[PortableTextKeys.OpenFolderButton];

    public string DisableHibernationButtonText => _localization[PortableTextKeys.DisableHibernationButton];

    public string RequiresAdminBadgeText => _localization[PortableTextKeys.BadgeRequiresAdmin];

    public RelayCommand OpenFolderCommand { get; }

    public AsyncRelayCommand DisableHibernationCommand { get; }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(ReportOnlyBadgeText));
        OnPropertyChanged(nameof(OpenFolderButtonText));
        OnPropertyChanged(nameof(DisableHibernationButtonText));
        OnPropertyChanged(nameof(RequiresAdminBadgeText));
    }

    public void RaiseCommandStatesChanged()
    {
        OpenFolderCommand.RaiseCanExecuteChanged();
        DisableHibernationCommand.RaiseCanExecuteChanged();
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
