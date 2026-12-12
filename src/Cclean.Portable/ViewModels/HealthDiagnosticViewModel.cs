using System.ComponentModel;
using Cclean.Portable.Localization;

namespace Cclean.Portable.ViewModels;

public sealed class HealthDiagnosticViewModel : INotifyPropertyChanged
{
    private readonly HealthDiagnosticItem _diagnostic;
    private readonly LocalizationService _localization;

    public HealthDiagnosticViewModel(
        HealthDiagnosticItem diagnostic,
        LocalizationService localization,
        Action<string> openFolder)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(openFolder);

        _diagnostic = diagnostic;
        _localization = localization;

        OpenFolderCommand = new RelayCommand(
            () => openFolder(_diagnostic.AffectedPath!),
            () => HasAffectedPath);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id => _diagnostic.Id;

    public DiagnosticSeverity Severity => _diagnostic.Severity;

    public string SeverityKind => _diagnostic.Severity switch
    {
        DiagnosticSeverity.Critical => "Critical",
        DiagnosticSeverity.Warning => "Warning",
        _ => "Info"
    };

    public string Title => _localization[_diagnostic.TitleKey];

    public string Summary => ResolveSummary();

    public string Recommendation => ResolveRecommendation();

    public string AffectedPath => _diagnostic.AffectedPath ?? string.Empty;

    public bool HasAffectedPath => !string.IsNullOrWhiteSpace(_diagnostic.AffectedPath);

    public string OpenFolderButtonText => _localization[PortableTextKeys.OpenFolderButton];

    public RelayCommand OpenFolderCommand { get; }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Recommendation));
        OnPropertyChanged(nameof(OpenFolderButtonText));
    }

    private string ResolveSummary()
    {
        if (_diagnostic.FormatArgs.Count == 0)
        {
            return _localization[_diagnostic.SummaryKey];
        }

        object[] formatArgs = _diagnostic.FormatArgs.Cast<object>().ToArray();
        return _localization.Format(_diagnostic.SummaryKey, formatArgs);
    }

    private string ResolveRecommendation()
    {
        if (string.Equals(_diagnostic.RecommendationKey, PortableTextKeys.DoctorDockerLoopRecommendation, StringComparison.Ordinal)
            && _diagnostic.FormatArgs.Count > 0)
        {
            return _localization.Format(_diagnostic.RecommendationKey, _diagnostic.FormatArgs[0]);
        }

        return _localization[_diagnostic.RecommendationKey];
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
