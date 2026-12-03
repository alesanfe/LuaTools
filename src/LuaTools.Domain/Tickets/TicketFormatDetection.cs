using System.Security.Cryptography;
using System.Text;

namespace LuaTools.Domain.Tickets;

/// <summary>LT-UNLOCK-005/006: outcome of a non-destructive format detection. When the shape is
/// ambiguous the verdict is Unknown — never a guessed compatibility (acceptance criterion).</summary>
public sealed record FormatDetection(
    TicketMechanism Mechanism,
    bool Ambiguous,
    int? FormatVersion,
    string Reason);

/// <summary>
/// LT-UNLOCK-005/006 (inspection phases): structural shape analysis of hex payloads as they
/// appear in lua call arguments. NON-destructive by construction — it reads bytes and reports;
/// modification, unpacking or application are separate capabilities behind the LT-UNLOCK-016
/// gate and do not live here.
/// <para>
/// Honesty rules, per the epic's acceptance criteria: detection is structural (not name-based),
/// ambiguous shapes report <c>Ambiguous</c> instead of a mechanism, unknown versions are never
/// interpreted as known ones, and truncated input fails safe.
/// </para>
/// </summary>
public static class TicketFormatDetection
{
    // Steam ownership tickets (binary, when hex-encoded) carry a length-prefixed sectioned
    // structure; observed sizes cluster roughly 100-400 bytes. Legacy cd-keys are short ASCII.
    // These are SHAPE observations, not a spec — anything outside reports Unknown, not a guess.
    private const int MinPlausibleTicketBytes = 60;
    private const int MaxPlausibleTicketBytes = 4096;
    private static readonly char[] KeySeparators = ['-', ' '];

    /// <summary>Analyse a hex-or-text payload captured from a lua argument.</summary>
    public static FormatDetection Analyze(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
            return new(TicketMechanism.Unknown, false, null, "empty payload");

        // Legacy cd-key shape: mostly alphanumerics with separators, short. A real key is
        // indistinguishable from a synthetic one — both are "legacy key material" structurally.
        int separators = payload.Count(c => KeySeparators.Contains(c));
        if (payload.Length is >= 5 and <= 64 && separators >= 1 &&
            payload.All(c => char.IsLetterOrDigit(c) || KeySeparators.Contains(c)))
            return new(TicketMechanism.LegacyCdKey, false, null, "short separated alphanumeric");

        if (!IsHex(payload))
        {
            bool printable = payload.All(c => !char.IsControl(c));
            return new(TicketMechanism.Unknown, !printable, null,
                printable ? "non-hex printable — no ticket structure" : "binary/control chars — ambiguous");
        }

        int byteLen = payload.Length / 2;
        if (byteLen < MinPlausibleTicketBytes)
            return new(TicketMechanism.Unknown, false, null, "hex too short for any known ticket");
        if (byteLen > MaxPlausibleTicketBytes)
            return new(TicketMechanism.Unknown, true, null, "hex oversized — ambiguous");

        // First dword little-endian is a length/version prefix in the observed family; a
        // self-consistent prefix is evidence, its absence is ambiguity — never a hard negative.
        byte[] bytes = Convert.FromHexString(payload);
        uint prefix = BitConverter.ToUInt32(bytes, 0);
        bool selfConsistent = prefix > 0 && prefix <= byteLen;
        if (selfConsistent && byteLen >= 100)
            return new(TicketMechanism.SteamOwnership, false, null, "length-prefixed structure");
        return new(TicketMechanism.Unknown, true, null,
            "hex in ticket size range but no consistent structure — ambiguous");
    }

    private static bool IsHex(string s) =>
        s.Length % 2 == 0 && s.Length > 0 && s.All(Uri.IsHexDigit);

    /// <summary>SHA-256 over raw payload bytes — the inspection identity (LT-UNLOCK-003).</summary>
    public static string HashPayload(string payload) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
}

/// <summary>
/// LT-UNLOCK-006 (detection phase): SteamStub presence in a PE executable, read-only. Steamless
/// (which the app already integrates for removal) is the APPLY path; this is strictly detection
/// — it never writes. The heuristic is the ".bind" section the protected binaries carry;
/// anything short of a confident section-table read reports unknown/ambiguous.
/// </summary>
public static class SteamStubDetection
{
    /// <summary>Detection verdict for one executable.</summary>
    public sealed record Result(bool Detected, bool Ambiguous, string? VariantNote, string Reason);

    /// <summary>Scan PE section names for the SteamStub marker. Bytes only — never mutates.</summary>
    public static Result Scan(byte[] pe)
    {
        if (pe.Length < 0x40 || pe[0] != 'M' || pe[1] != 'Z')
            return new(false, false, null, "not a PE executable");

        int peOffset = BitConverter.ToInt32(pe, 0x3C);
        if (peOffset <= 0 || peOffset + 0x18 > pe.Length)
            return new(false, true, null, "truncated PE header — ambiguous");
        if (pe[peOffset] != 'P' || pe[peOffset + 1] != 'E')
            return new(false, false, null, "missing PE signature");

        int sections = BitConverter.ToUInt16(pe, peOffset + 6);
        int optSize = BitConverter.ToUInt16(pe, peOffset + 0x14);
        int table = peOffset + 0x18 + optSize;
        if (sections <= 0 || table + sections * 40 > pe.Length)
            return new(false, true, null, "truncated section table — ambiguous");

        for (int i = 0; i < sections; i++)
        {
            int at = table + i * 40;
            if (pe[at] == '.' && pe[at + 1] == 'b' && pe[at + 2] == 'i' && pe[at + 3] == 'n' && pe[at + 4] == 'd')
                return new(true, false, "variant undetermined", ".bind section present");
        }
        return new(false, false, null, "no .bind section");
    }
}
