using System.ComponentModel;
using System.Windows;
using System.Windows.Data;

namespace Cclean.Portable.Localization;

public sealed class LocalizationService : INotifyPropertyChanged
{
    public LocalizationService(PortableLanguage initialLanguage)
    {
        CurrentLanguage = initialLanguage;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? LanguageChanged;

    public PortableLanguage CurrentLanguage { get; private set; }

    public bool IsArabic => CurrentLanguage == PortableLanguage.Arabic;

    public bool IsEnglish => CurrentLanguage == PortableLanguage.English;

    public FlowDirection RootFlowDirection => IsArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public string this[string key] => LocalizationCatalog.Get(CurrentLanguage, key);

    public string Format(string key, params object[] args) =>
        LocalizationCatalog.Format(CurrentLanguage, key, args);

    public void SetLanguage(PortableLanguage language)
    {
        if (CurrentLanguage == language)
        {
            return;
        }

        CurrentLanguage = language;
        NotifyLanguagePropertiesChanged();
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleLanguage() =>
        SetLanguage(IsArabic ? PortableLanguage.English : PortableLanguage.Arabic);

    private void NotifyLanguagePropertiesChanged()
    {
        OnPropertyChanged(Binding.IndexerName);
        OnPropertyChanged(nameof(CurrentLanguage));
        OnPropertyChanged(nameof(IsArabic));
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(RootFlowDirection));
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
