using Microsoft.Win32;

namespace GlassDesk.Services;

/// <summary>
/// 主题字典切换。只做资源字典替换，不涉及任何渲染特效。
/// </summary>
internal static class ThemeService
{
    private const string DarkDictionary = "pack://application:,,,/Themes/Dark.xaml";
    private const string LightDictionary = "pack://application:,,,/Themes/Light.xaml";

    public static bool IsLightTheme { get; private set; }

    public static void Initialize()
    {
        IsLightTheme = ReadLightThemePreference();
    }

    public static void ApplyTo(System.Windows.Application application)
    {
        var dictionaries = application.Resources.MergedDictionaries;

        // 只替换主题字典，保留 SettingsUi.xaml 等其它合并字典
        for (var i = dictionaries.Count - 1; i >= 0; i--)
        {
            var source = dictionaries[i].Source?.OriginalString ?? "";
            if (source.Contains("Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
                source.Contains("Themes/Light.xaml", StringComparison.OrdinalIgnoreCase))
                dictionaries.RemoveAt(i);
        }

        var dictionary = new System.Windows.ResourceDictionary
        {
            Source = new Uri(IsLightTheme ? LightDictionary : DarkDictionary, UriKind.Absolute)
        };

        dictionaries.Insert(0, dictionary);
    }

    private static bool ReadLightThemePreference()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");

            if (key?.GetValue("AppsUseLightTheme") is int value)
                return value > 0;
        }
        catch
        {
            // 读不到注册表时按深色处理
        }

        return false;
    }
}
