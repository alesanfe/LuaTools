using System.Net;
using System.Net.Http;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Network;

// ── SEC-001 (client side): explicit rejection of insecure transport ──────────
// Two enforceable halves of the issue that don't need the server to change:
//   1. RequireHttps — a configured/user URL that says http:// fails LOUDLY, not silently.
//   2. SecureRedirectHandler — an HTTPS URL that 3xx's to http:// is a downgrade attack and
//      gets refused, because the shared handler's auto-redirect can't be audited hop by hop.
// The legacy manifest backend (still http://, no TLS endpoint exists yet) is the remaining
// server-side half — tracked in BACKLOG.md SEC-001.

public static class EndpointSecurity
{
    /// <summary>
    /// Returns the URI unchanged if https; throws <see cref="InsecureEndpointException"/>
    /// for http (or anything else). Call at every boundary where a URL enters the system:
    /// configuration load, provider file URLs, redirect targets.
    /// </summary>
    public static Uri RequireHttps(Uri uri, string? context = null) =>
        string.Equals(uri.Scheme, Uri.UriSchemeHttps)
            ? uri
            : throw new InsecureEndpointException(FormatMessage(uri, context));

    private static string FormatMessage(Uri uri, string? context)
    {
        var suffix = context is null ? "" : $" ({context})";
        return $"Refusing insecure endpoint '{uri}'{suffix}: https required";
    }

    /// <summary>Non-throwing probe for UI validation.</summary>
    public static bool IsHttps(Uri? uri) => string.Equals(uri?.Scheme, Uri.UriSchemeHttps);
}

