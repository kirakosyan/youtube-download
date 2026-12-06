namespace StreamNest.App.Services;

internal enum ColorTheme { Green, GlossyRed }

internal static class ColorPalette
{
    public static void Apply(ResourceDictionary resources, ColorTheme theme, AppTheme mode)
    {
        bool red = theme == ColorTheme.GlossyRed;
        bool dark = mode == AppTheme.Dark;
        Color Tone(string greenLight, string greenDark, string redLight, string redDark) =>
            Color.FromArgb(red ? (dark ? redDark : redLight) : (dark ? greenDark : greenLight));

        resources["PageColor"] = Tone("#F4F7F5", "#111D1B", "#F7F6F6", "#171617");
        resources["SurfaceColor"] = Tone("#FFFFFF", "#1C2B28", "#FFFFFF", "#242223");
        resources["BodyInk"] = Tone("#182C2C", "#E8F2ED", "#291F22", "#F5F0F1");
        resources["MutedInk"] = Tone("#4A6161", "#A9BDB5", "#61575B", "#C2B8BD");
        resources["OutlineBrush"] = new SolidColorBrush(Tone("#D6E1DE", "#42564F", "#DED8DA", "#50494C"));
        resources["DividerColor"] = Tone("#E3EAE7", "#42564F", "#E9E3E5", "#50494C");
        var accent = Tone("#155E53", "#89D7BC", "#BC2233", "#FF9399");
        resources["AccentColor"] = accent;
        resources["AccentOutlineBrush"] = new SolidColorBrush(accent);
        resources["SecondaryBrush"] = new SolidColorBrush(Tone("#E6F0ED", "#2A4039", "#F4E9EA", "#3D2B30"));
        resources["SecondaryInk"] = Tone("#155748", "#BAE4D5", "#8B1D2C", "#FFD1D4");
        resources["ModeIdleBrush"] = new SolidColorBrush(Tone("#EFF3F1", "#293C37", "#F1EDEE", "#353034"));
        resources["ModeIdleInk"] = Tone("#39534D", "#FFFFFF", "#54454A", "#F6EDF0");
        resources["NoticeInk"] = Tone("#155748", "#9ADBC7", "#4D4146", "#E7DDE1");
        resources["ErrorInk"] = Color.FromArgb(dark ? "#FFB4AA" : "#9B382F");

        var glossy = (Brush)resources["GlossyRedSwatch"];
        resources["PrimaryBrush"] = red ? glossy : resources["GreenSwatch"];
        resources["BrandBrush"] = red ? glossy : new SolidColorBrush(Color.FromArgb("#185B50"));
        resources["ModeSelectedBrush"] = red ? glossy : new SolidColorBrush(Color.FromArgb(dark ? "#356D60" : "#21574F"));
    }
}
