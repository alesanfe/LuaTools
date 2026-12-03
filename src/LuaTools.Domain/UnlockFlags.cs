namespace LuaTools.Domain;

/// <summary>
/// LT-UNLOCK-013: effective feature-flag resolution — every flag defaults OFF (null means
/// "never set" = off, same convention as the other nullable settings). A flag governs only its
/// own inspection/recognition surface: it cannot lift an application block (that is the
/// LT-UNLOCK-016 gate's job, per feature) and nothing here bypasses compile-time blocks.
/// </summary>
public static class UnlockFlags
{
    /// <summary>Ticket inspection surfaces (metadata/hashes only).</summary>
    public static bool TicketInspection(AppSettings s) => s.UnlockTicketInspection == true;

    /// <summary>Blocked capability — flag exists for the gate, never grants extraction.</summary>
    public static bool TicketExtraction(AppSettings s) => s.UnlockTicketExtraction == true;

    /// <summary>Denuvo-family format detection surfaces.</summary>
    public static bool DenuvoCompatibility(AppSettings s) => s.UnlockDenuvoCompatibility == true;

    /// <summary>SteamStub detection surfaces (read-only).</summary>
    public static bool SteamStubCompatibility(AppSettings s) => s.UnlockSteamStubCompatibility == true;

    /// <summary>Family-sharing metadata surfaces.</summary>
    public static bool FamilySharing(AppSettings s) => s.UnlockFamilySharing == true;

    /// <summary>Blocked capability — design/package analysis only, never installation.</summary>
    public static bool OnlineFix(AppSettings s) => s.UnlockOnlineFix == true;

    /// <summary>setAppTicket recognition/round-trip in the lua editor. Application stays blocked.</summary>
    public static bool LuaAppTicket(AppSettings s) => s.LuaSetAppTicket == true;

    /// <summary>setlegacycdkey recognition/round-trip. Application stays blocked.</summary>
    public static bool LuaLegacyCdKey(AppSettings s) => s.LuaSetLegacyCdKey == true;

    /// <summary>Restricted round-trip preservation mode.</summary>
    public static bool LuaRestrictedRoundTrip(AppSettings s) => s.LuaRestrictedRoundTrip == true;
}
