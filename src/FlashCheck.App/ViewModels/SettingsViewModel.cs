using FlashCheck.App.Localization;
using FlashCheck.App.Services;
using FlashCheck.App.Themes;
using FlashCheck.App.ViewModels;

namespace FlashCheck.App.ViewModels;

/// <summary>Настройки: тема, язык, обновления, пороги. Изменения применяются немедленно.</summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private readonly AppSettings _settings;
    private string _theme;
    private string _language;
    private bool _checkUpdates;
    private double _lowWriteSpeed;

    public SettingsViewModel(AppSettings settings)
    {
        _settings = settings;
        _theme = settings.Theme;
        _language = settings.Language;
        _checkUpdates = settings.CheckUpdatesOnStart;
        _lowWriteSpeed = settings.LowWriteSpeedMbps;
    }

    public string Theme
    {
        get => _theme;
        set
        {
            if (Set(ref _theme, value))
            {
                _settings.Theme = value;
                _settings.Save();
                ThemeManager.Apply(value);
            }
        }
    }

    public string Language
    {
        get => _language;
        set
        {
            if (Set(ref _language, value))
            {
                _settings.Language = value;
                _settings.Save();
                Loc.SetLanguage(value);
            }
        }
    }

    public bool CheckUpdates
    {
        get => _checkUpdates;
        set
        {
            if (Set(ref _checkUpdates, value))
            {
                _settings.CheckUpdatesOnStart = value;
                _settings.Save();
            }
        }
    }

    public double LowWriteSpeed
    {
        get => _lowWriteSpeed;
        set
        {
            if (Set(ref _lowWriteSpeed, value))
            {
                _settings.LowWriteSpeedMbps = value;
                _settings.Save();
            }
        }
    }

    public string DataLocation => AppSettings.Directory;
}
