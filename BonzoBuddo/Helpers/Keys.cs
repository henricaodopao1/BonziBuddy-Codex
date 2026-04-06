namespace BonzoBuddo.Helpers;

/// <summary>
///     Local API key accessors. Values are read from environment variables so
///     the project can build without committing secrets.
/// </summary>
public static class Keys
{
    public static string NinjaKey()
    {
        return GetValue("BONZI_NINJA_KEY");
    }

    public static string NewsKey()
    {
        return GetValue("BONZI_NEWS_KEY");
    }

    public static string OpenWeatherKey()
    {
        return GetValue("BONZI_OPENWEATHER_KEY");
    }

    private static string GetValue(string variableName)
    {
        return Environment.GetEnvironmentVariable(variableName) ?? string.Empty;
    }
}
