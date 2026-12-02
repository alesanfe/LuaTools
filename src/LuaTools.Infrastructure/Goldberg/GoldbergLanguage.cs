using System.Globalization;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// Maps the current UI culture to the language token Steam/Goldberg expect
/// (<c>l=</c> on GetSchemaForGame, <c>language=</c> in configs.user.ini, per-language
/// schema cache files). Same vocabulary SteamAutoCrack ships — minus its de→dutch
/// copy/paste bug (de correctly maps to german here).
/// </summary>
internal static class GoldbergLanguage
{
    /// <summary>Steam language name for <see cref="CultureInfo.CurrentUICulture"/>,
    /// "english" when the culture has no Steam equivalent.</summary>
    public static string Name()
    {
        string name = CultureInfo.CurrentUICulture.Name.ToLowerInvariant();
        return name switch
        {
            "ar" or "ar-*" => "arabic",
            "bg" or "bg-*" => "bulgarian",
            "zh" or "zh-cn" or "zh-hans" or "zh-sg" => "schinese",
            "zh-hant" or "zh-hk" or "zh-mo" or "zh-tw" => "tchinese",
            "cs" or "cs-*" or "cz" => "czech",
            "da" or "da-*" => "danish",
            "nl" or "nl-*" => "dutch",
            "fi" or "fi-*" => "finnish",
            "fr" or "fr-*" => "french",
            "de" or "de-*" => "german",
            "el" or "el-*" => "greek",
            "hu" or "hu-*" => "hungarian",
            "it" or "it-*" => "italian",
            "ja" or "ja-*" => "japanese",
            "ko" or "ko-*" => "koreana",
            "no" or "no-*" or "nb" or "nb-*" or "nn" or "nn-*" => "norwegian",
            "pl" or "pl-*" => "polish",
            "pt-br" or "pt-br-*" => "brazilian", // before pt-* or the wildcard shadows it
            "pt" or "pt-*" => "portuguese",
            "ro" or "ro-*" => "romanian",
            "ru" or "ru-*" => "russian",
            "es" or "es-*" => "spanish",
            "sv" or "sv-*" => "swedish",
            "th" or "th-*" => "thai",
            "tr" or "tr-*" => "turkish",
            "uk" or "uk-*" => "ukrainian",
            "vi" or "vi-*" => "vietnamese",
            _ => "english",
        };
    }
}
