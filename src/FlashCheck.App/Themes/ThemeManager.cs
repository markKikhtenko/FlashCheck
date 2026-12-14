using System.Windows;
using System.Windows.Media;
using FlashCheck.App.Services;

namespace FlashCheck.App.Themes;

/// <summary>Светлая и тёмная темы. Применяются заменой словаря ресурсов приложения.</summary>
public static class ThemeManager
{
    public static string Current { get; private set; } = "dark";

    public static void Apply(string theme)
    {
        Current = theme == "light" ? "light" : "dark";
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var old = dictionaries.FirstOrDefault(d => d.Source?.OriginalString.Contains("Theme.") == true);
        var source = new Uri($"/Themes/Theme.{Current}.xaml", UriKind.Relative);
        if (old is null)
        {
            dictionaries.Insert(0, new ResourceDictionary { Source = source });
        }
        else
        {
            int index = dictionaries.IndexOf(old);
            dictionaries[index] = new ResourceDictionary { Source = source };
        }
    }
}
