using System.Globalization;

namespace AgentBar;

/// Turkish when the OS UI language is Turkish, English otherwise.
public static class L
{
    static bool Tr = UsesTurkish(null, CultureInfo.CurrentUICulture);

    internal static bool UsesTurkish(string? preference, CultureInfo osLanguage) => preference switch
    {
        "tr" => true,
        "en" => false,
        _ => osLanguage.TwoLetterISOLanguageName == "tr",
    };

    public static void Configure(string? preference) => Tr = UsesTurkish(preference, CultureInfo.CurrentUICulture);

    public static CultureInfo Culture => Tr ? CultureInfo.GetCultureInfo("tr-TR") : CultureInfo.GetCultureInfo("en-US");

    public static string T(string tr, string en) => Tr ? tr : en;

    /// 3.8G, 512M: one decimal under 10 GB, none above.
    public static string Bytes(long b) => b >= 10L << 30 ? $"{b / (double)(1L << 30):F0}G"
        : b >= 1L << 30 ? $"{b / (double)(1L << 30):F1}G".Replace(",", ".")
        : $"{b >> 20}M";
}
