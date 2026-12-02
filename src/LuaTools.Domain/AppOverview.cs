namespace LuaTools.Domain;


/// <summary>
/// Display-only slice of the cached appdetails blob, for the Manage flyout. Separate from
/// <see cref="AppFilterData"/> on purpose: that one is parsed for every game on every filter pass,
/// while these fields are only ever needed for the one game whose flyout is open.
/// </summary>
public record AppOverview(
    string? ShortDescription,
    IReadOnlyList<string> Developers,
    IReadOnlyList<string> Publishers,
    IReadOnlyList<string> Genres)
{
    public string DeveloperLabel => string.Join(", ", Developers);
    public string PublisherLabel => string.Join(", ", Publishers);

    public bool HasDescription => !string.IsNullOrWhiteSpace(ShortDescription);
    public bool HasDeveloper => Developers.Count > 0;

    /// <summary>
    /// Developer and publisher are the SAME studio for roughly 40% of apps. Showing both lines then
    /// just reads as a duplicated typo, so the publisher line is only worth rendering when it differs.
    /// </summary>
    public bool HasDistinctPublisher =>
        Publishers.Count > 0 &&
        !string.Equals(PublisherLabel, DeveloperLabel, StringComparison.OrdinalIgnoreCase);

    public bool HasGenres => Genres.Count > 0;

    /// <summary>True when there's anything at all worth rendering (else the section stays collapsed).</summary>
    public bool HasAnything => HasDescription || HasDeveloper || HasGenres;
}
