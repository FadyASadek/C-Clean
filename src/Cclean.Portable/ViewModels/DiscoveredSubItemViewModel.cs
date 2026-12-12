using System.ComponentModel;
using Cclean.Drift;
using Cclean.Portable.Localization;

namespace Cclean.Portable.ViewModels;

public sealed class DiscoveredSubItemViewModel : INotifyPropertyChanged
{
    private readonly PortableDiscoveredSubItem _subItem;
    private readonly LocalizationService _localization;
    private readonly Action _onSelectionChanged;
    private bool _isSelected;

    public DiscoveredSubItemViewModel(
        PortableDiscoveredSubItem subItem,
        LocalizationService localization,
        Action onSelectionChanged)
    {
        ArgumentNullException.ThrowIfNull(subItem);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(onSelectionChanged);

        _subItem = subItem;
        _localization = localization;
        _onSelectionChanged = onSelectionChanged;
        _isSelected = subItem.IsSelectable && subItem.CheckedByDefault;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id => _subItem.Id;

    public string AppName => _subItem.AppName;

    public string RelativeLeafLabel => _subItem.RelativeLeafLabel;

    public string FullPath => _subItem.FullPath;

    public long ReclaimableBytes => _subItem.ReclaimableBytes;

    public string SizeText => DriftAnalyzer.FormatBytes(_subItem.ReclaimableBytes);

    public HeuristicConfidence Confidence => _subItem.Confidence;

    public bool IsSelectable => _subItem.IsSelectable;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            bool effectiveSelection = IsSelectable && value;
            if (_isSelected == effectiveSelection)
            {
                return;
            }

            _isSelected = effectiveSelection;
            OnPropertyChanged(nameof(IsSelected));
            _onSelectionChanged();
        }
    }

    public bool HasBlockingProcesses => _subItem.BlockingProcesses.Count > 0;

    public string BlockingProcessesText => HasBlockingProcesses
        ? string.Join(", ", _subItem.BlockingProcesses)
        : string.Empty;

    public string ConfidenceBadgeText => ResolveConfidenceBadgeText();

    public string BadgeVisualKind => HasBlockingProcesses
        ? "Amber"
        : _subItem.Confidence == HeuristicConfidence.High
            ? "SafeDefault"
            : "Optional";

    public void RefreshLocalization() =>
        OnPropertyChanged(nameof(ConfidenceBadgeText));

    private string ResolveConfidenceBadgeText()
    {
        if (HasBlockingProcesses)
        {
            return _localization[PortableTextKeys.BadgeCloseBrowser];
        }

        return _subItem.Confidence == HeuristicConfidence.High
            ? _localization[PortableTextKeys.BadgeHighConfidence]
            : _localization[PortableTextKeys.BadgeMediumConfidence];
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
