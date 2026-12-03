using Microsoft.Win32;
using ETab.Managers;

namespace ETab.Helpers;

/// <summary>
/// Tracks the Windows app theme (light/dark) for the custom tray menu. The
/// notification icon itself follows the system, so this only caches the value
/// needed by the menu palette and refreshes it when Windows changes themes.
/// </summary>
public static class ThemeManager
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static volatile bool _systemDark = true;

    public static bool IsDark => ResolveDark(SettingsManager.Theme, _systemDark);

    internal static bool ResolveDark(InterfaceTheme theme, bool systemDark) => theme switch
    {
        InterfaceTheme.Light => false,
        InterfaceTheme.Dark => true,
        _ => systemDark,
    };

    public static void Initialize()
    {
        _systemDark = IsSystemDarkMode();
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
                _systemDark = IsSystemDarkMode();
        };
    }

    public static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            if (key?.GetValue("AppsUseLightTheme") is int value)
                return value == 0;
        }
        catch
        {
            // Fall through to the dark default.
        }

        return true;
    }
}
