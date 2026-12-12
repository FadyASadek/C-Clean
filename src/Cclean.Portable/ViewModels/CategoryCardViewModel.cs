using System.Collections.ObjectModel;
using System.ComponentModel;
using Cclean.Drift;
using Cclean.Portable.Localization;

namespace Cclean.Portable.ViewModels;

public sealed class CategoryCardViewModel : INotifyPropertyChanged
{
    private readonly PortableCategoryScanItem _scanItem;
    private readonly LocalizationService _localization;
    private readonly Action _onSelectionChanged;
    private bool _isSelected;
    private bool _syncingSubItems;

    public CategoryCardViewModel(
        PortableCategoryScanItem scanItem,
        LocalizationService localization,
        Action onSelectionChanged)
    {
        ArgumentNullException.ThrowIfNull(scanItem);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(onSelectionChanged);

        _scanItem = scanItem;
        _localization = localization;
        _onSelectionChanged = onSelectionChanged;

        foreach (PortableDiscoveredSubItem subItem in scanItem.SubItems)
        {
            SubItems.Add(new DiscoveredSubItemViewModel(subItem, localization, OnSubItemSelectionChanged));
        }

        _isSelected = HasSubItems
            ? scanItem.IsSelectable && SubItems.Any(subItem => subItem.IsSelected)
            : scanItem.IsSelectable && scanItem.CheckedByDefault;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<DiscoveredSubItemViewModel> SubItems { get; } = [];

    public bool HasSubItems => SubItems.Count > 0;

    public string SubItemsExpandHintText => _localization[PortableTextKeys.SubItemsExpandHint];

    public bool HasWarningNote => !string.IsNullOrWhiteSpace(_scanItem.WarningNoteKey);

    public string WarningNoteText => HasWarningNote
        ? _localization[_scanItem.WarningNoteKey!]
        : string.Empty;

    public string Id => _scanItem.Id;

    public PortableCategoryKind Kind => _scanItem.Kind;

    public PortableCategoryBlockReason BlockReason => _scanItem.BlockReason;

    public long ReclaimableBytes => _scanItem.ReclaimableBytes;

    public long SelectedReclaimableBytes => HasSubItems
        ? SubItems.Where(subItem => subItem.IsSelected).Sum(subItem => Math.Max(0L, subItem.ReclaimableBytes))
        : IsSelected
            ? Math.Max(0L, ReclaimableBytes)
            : 0L;

    public long ItemCount => _scanItem.ItemCount;

    public bool IsSelectable => _scanItem.IsSelectable;

    public bool CheckedByDefault => _scanItem.CheckedByDefault;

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

            if (HasSubItems)
            {
                RunWithoutSubItemSync(effectiveSelection
                    ? SelectAllAvailableSubItemsIfNoneSelected
                    : DeselectAllSubItems);
                effectiveSelection = effectiveSelection && SubItems.Any(subItem => subItem.IsSelected);
                if (_isSelected == effectiveSelection)
                {
                    return;
                }
            }

            _isSelected = effectiveSelection;
            OnPropertyChanged(nameof(IsSelected));
            OnPropertyChanged(nameof(SelectedReclaimableBytes));
            OnPropertyChanged(nameof(SizeText));
            _onSelectionChanged();
        }
    }

    public string Title => _localization[_scanItem.TitleKey];

    public string Description => _localization[_scanItem.DescriptionKey];

    public string SizeText => DriftAnalyzer.FormatBytes(
        HasSubItems && IsSelected ? SelectedReclaimableBytes : _scanItem.ReclaimableBytes);

    public string StatusBadgeText => ResolveStatusBadgeText();

    public bool HasRecycleBinSubtitle => _scanItem.Kind == PortableCategoryKind.RecycleBin;

    public string RecycleBinSubtitle => HasRecycleBinSubtitle
        ? _localization.Format(PortableTextKeys.RecycleBinItemsFormat, _scanItem.ItemCount)
        : string.Empty;

    public bool IsWarningAmber =>
        _scanItem.BlockReason is PortableCategoryBlockReason.BrowserRunning
            or PortableCategoryBlockReason.WindowsUpdateActive;

    public bool IsWarningInfo =>
        _scanItem.BlockReason == PortableCategoryBlockReason.RequiresElevation;

    public bool IsWarningMuted =>
        _scanItem.BlockReason == PortableCategoryBlockReason.None && IsAlreadyClean;

    public bool HasWarningBadge => IsWarningAmber || IsWarningInfo || IsWarningMuted;

    public bool IsOptionalCategory => !HasWarningBadge && !_scanItem.CheckedByDefault;

    public string BadgeVisualKind => ResolveBadgeVisualKind();

    public IReadOnlyList<string> GetSelectedSubItemIds() =>
        SubItems
            .Where(subItem => subItem.IsSelected)
            .Select(subItem => subItem.Id)
            .ToList();

    public void RefreshLocalization()
    {
        foreach (DiscoveredSubItemViewModel subItem in SubItems)
        {
            subItem.RefreshLocalization();
        }

        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(RecycleBinSubtitle));
        OnPropertyChanged(nameof(SubItemsExpandHintText));
        OnPropertyChanged(nameof(WarningNoteText));
    }

    private bool IsAlreadyClean =>
        !_scanItem.IsSelectable
        || (_scanItem.Kind != PortableCategoryKind.DismComponentCleanup
            && _scanItem.ReclaimableBytes <= 0
            && _scanItem.ItemCount <= 0);

    private void RunWithoutSubItemSync(Action updateSubItems)
    {
        _syncingSubItems = true;
        try
        {
            updateSubItems();
        }
        finally
        {
            _syncingSubItems = false;
        }
    }

    private void SelectAllAvailableSubItemsIfNoneSelected()
    {
        if (SubItems.Any(subItem => subItem.IsSelected))
        {
            return;
        }

        foreach (DiscoveredSubItemViewModel subItem in SubItems)
        {
            if (subItem.IsSelectable)
            {
                subItem.IsSelected = true;
            }
        }
    }

    private void DeselectAllSubItems()
    {
        foreach (DiscoveredSubItemViewModel subItem in SubItems)
        {
            subItem.IsSelected = false;
        }
    }

    private void OnSubItemSelectionChanged()
    {
        if (_syncingSubItems)
        {
            return;
        }

        bool anySelected = IsSelectable && SubItems.Any(subItem => subItem.IsSelected);
        if (_isSelected != anySelected)
        {
            _isSelected = anySelected;
            OnPropertyChanged(nameof(IsSelected));
        }

        OnPropertyChanged(nameof(SelectedReclaimableBytes));
        OnPropertyChanged(nameof(SizeText));
        _onSelectionChanged();
    }

    private string ResolveStatusBadgeText()
    {
        return _scanItem.BlockReason switch
        {
            PortableCategoryBlockReason.BrowserRunning => _localization[PortableTextKeys.BadgeCloseBrowser],
            PortableCategoryBlockReason.RequiresElevation => _localization[PortableTextKeys.BadgeRequiresAdmin],
            PortableCategoryBlockReason.WindowsUpdateActive => _localization[PortableTextKeys.BadgeWindowsUpdateActive],
            _ when IsAlreadyClean => _localization[PortableTextKeys.BadgeAlreadyClean],
            _ when _scanItem.CheckedByDefault => _localization[PortableTextKeys.BadgeSafeDefault],
            _ => _localization[PortableTextKeys.BadgeOptional]
        };
    }

    private string ResolveBadgeVisualKind()
    {
        if (IsWarningAmber)
        {
            return "Amber";
        }

        if (IsWarningInfo)
        {
            return "Info";
        }

        if (IsWarningMuted)
        {
            return "Muted";
        }

        return IsOptionalCategory ? "Optional" : "SafeDefault";
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
