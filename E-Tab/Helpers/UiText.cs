using System;
using System.Globalization;
using ETab.Managers;

namespace ETab.Helpers;

internal static class UiText
{
    internal static bool IsChinese(InterfaceLanguage language, CultureInfo systemCulture) =>
        language == InterfaceLanguage.SimplifiedChinese ||
        (language == InterfaceLanguage.System &&
         systemCulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase));

    internal static string T(string english, string chinese) =>
        IsChinese(SettingsManager.Language, CultureInfo.CurrentUICulture) ? chinese : english;
}
