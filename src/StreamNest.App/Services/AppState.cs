namespace StreamNest.App.Services;

// An unpackaged UI test build supplies isolated storage and in-memory preferences.
#if !STREAMNEST_UI_TESTS
internal static class AppState
{
    public static string Directory => FileSystem.AppDataDirectory;
    public static string Get(string key, string fallback) => Preferences.Default.Get(key, fallback);
    public static void Set(string key, string value) => Preferences.Default.Set(key, value);
}
#endif
