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
    private readonly long _effectiveReclaimableBytes;
    private bool _isSelected;
    private bool _syncingSubItems;
    private bool _clearedAfterAction;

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

        foreach (PortableDiscoveredSubItem subItem in scanItem.SubItems
            .Where(item => item.Confidence == HeuristicConfidence.High))
        {
            SubItems.Add(new DiscoveredSubItemViewModel(subItem, localization, OnSubItemSelectionChanged));
        }

        _effectiveReclaimableBytes = HasSubItems
            ? SubItems.Sum(subItem => Math.Max(0L, subItem.ReclaimableBytes))
            : Math.Max(0L, scanItem.ReclaimableBytes);

        _isSelected = HasSubItems
            ? IsSelectable && SubItems.Any(subItem => subItem.IsSelected)
            : IsSelectable && scanItem.CheckedByDefault;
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

    public long ReclaimableBytes => _clearedAfterAction ? 0L : _effectiveReclaimableBytes;

    public long SelectedReclaimableBytes => _clearedAfterAction
        ? 0L
        : HasSubItems
            ? SubItems.Where(subItem => subItem.IsSelected).Sum(subItem => Math.Max(0L, subItem.ReclaimableBytes))
            : IsSelected
                ? Math.Max(0L, ReclaimableBytes)
                : 0L;

    public long ItemCount => _clearedAfterAction ? 0L : _scanItem.ItemCount;

    public bool IsSelectable =>
        !_clearedAfterAction
        && _scanItem.IsSelectable
        && (!HasSubItems || SubItems.Any(subItem => subItem.IsSelectable));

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
        HasSubItems && IsSelected ? SelectedReclaimableBytes : ReclaimableBytes);

    public string StatusBadgeText => ResolveStatusBadgeText();

    public bool HasRecycleBinSubtitle =>
        _scanItem.Kind is PortableCategoryKind.RecycleBin or PortableCategoryKind.RecycleBinAged;

    public string RecycleBinSubtitle => _scanItem.Kind switch
    {
        PortableCategoryKind.RecycleBin => _localization.Format(PortableTextKeys.RecycleBinItemsFormat, ItemCount),
        PortableCategoryKind.RecycleBinAged => _localization.Format(PortableTextKeys.RecycleBinAgedItemsFormat, ItemCount),
        _ => string.Empty
    };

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

    public void MarkCleared()
    {
        if (_clearedAfterAction)
        {
            return;
        }

        _clearedAfterAction = true;
        if (_isSelected)
        {
            _isSelected = false;
            OnPropertyChanged(nameof(IsSelected));
        }

        OnPropertyChanged(nameof(IsSelectable));
        OnPropertyChanged(nameof(ReclaimableBytes));
        OnPropertyChanged(nameof(SelectedReclaimableBytes));
        OnPropertyChanged(nameof(ItemCount));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(RecycleBinSubtitle));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(BadgeVisualKind));
        OnPropertyChanged(nameof(IsWarningMuted));
        OnPropertyChanged(nameof(HasWarningBadge));
        OnPropertyChanged(nameof(IsOptionalCategory));
        _onSelectionChanged();
    }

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
        _clearedAfterAction
        || !IsSelectable
        || (_scanItem.Kind != PortableCategoryKind.DismComponentCleanup
            && ReclaimableBytes <= 0
            && ItemCount <= 0);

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
