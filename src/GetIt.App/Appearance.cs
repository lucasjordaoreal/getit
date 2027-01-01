using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace GetIt_App;

internal static class Appearance
{
    public static string[] Choices { get; } = ["Menta", "Azul", "Lavanda", "Coral"];

    public static void Apply(string name)
    {
        var palette = name switch
        {
            "Azul" => (0x155CA2, 0xDBEEFF, 0x8ACBFF, 0x193853),
            "Lavanda" => (0x6B46A8, 0xF0E7FF, 0xC9A9FF, 0x382C51),
            "Coral" => (0xA83933, 0xFFE5DE, 0xFFAB98, 0x4B302F),
            _ => (0x006D63, 0xDCF4ED, 0x63E3C1, 0x193D3D)
        };
        Change("Light", palette.Item1, palette.Item2);
        Change("Dark", palette.Item3, palette.Item4);
    }

    private static void Change(string key, int accent, int soft)
    {
        if (Application.Current.Resources.ThemeDictionaries[key] is not ResourceDictionary theme) return;
        Set("AppAccentBrush", accent);
        Set("AppAccentSoftBrush", soft);
        Set("AppHighlightBrush", accent, 17);
        void Set(string resource, int rgb, byte alpha = 255)
        {
            if (theme[resource] is SolidColorBrush brush)
                brush.Color = Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }
    }
}
