namespace LuaTools.Domain;


/// <summary>The slice of app-details used by the Manage page filters/sorts. Parsed from the cached
/// full blob; fields are best-effort (null/empty when absent).</summary>
public record AppFilterData(
    string? Type,                  // game / dlc / demo / …
    IReadOnlyList<string> Genres,  // e.g. ["Action","RPG"]
    bool Windows, bool Mac, bool Linux,
    int? ReleaseYear,
    DateTime? ReleaseDate,         // full parsed release date (for accurate newest-first sort)
    string? ReleaseDateText,       // the raw Steam date string (for display, e.g. "24 Feb, 2022")
    bool IsFree,
    int? Metacritic,
    long? Reviews,                 // recommendations.total
    bool IsAdult);                 // has a nudity/sexual Steam content descriptor (id 1, 3, or 4)
