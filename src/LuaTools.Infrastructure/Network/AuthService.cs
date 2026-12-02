using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using LuaTools.Domain;

using System.Globalization;
namespace LuaTools.Infrastructure.Network;

public sealed class AuthService : IDisposable
{
    private readonly IFileSystem _fs;
    private readonly IClock _clock;
    private readonly IAppStrings _strings;

    public AuthService(IFileSystem? fs = null, IClock? clock = null, IAppStrings? strings = null)
    {
        _fs = fs ?? PhysicalFileSystem.Instance;
        _clock = clock ?? SystemClock.Instance;
        _strings = strings ?? NullAppStrings.Instance;
    }

    public void Dispose()
    {
        _http.Dispose();
        _refreshLock.Dispose();
    }

    private static readonly string AuthFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui", "auth.dat");

    private readonly HttpClient _http = AppHttp.Create(TimeSpan.FromSeconds(30));
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private string? _accessToken;
    private string? _refreshToken;
    private DateTimeOffset _expiresAt;

    public string? DisplayName { get; private set; }
    public string? Email { get; private set; }
    public string? AvatarUrl { get; private set; }

    /// <summary>True when a real (Discord) account is signed in. Guests have no session.</summary>
    public bool IsSignedIn => _refreshToken is not null;

    /// <summary>True when browsing as a guest (no account signed in).</summary>
    public bool IsGuest => !IsSignedIn;

    /// <summary>True when the signed-in session is a Discord bot placeholder account
    /// (email @bot.lua.tools) rather than a full linked lua.tools account.</summary>
    public bool IsBotProvisioned =>
        IsSignedIn && Email?.EndsWith(AppConfig.BotAccountEmailDomain, StringComparison.OrdinalIgnoreCase) == true;

    public event EventHandler? AuthStateChanged;

    // ── Session restore ─────────────────────────────────────────────

    /// <summary>
    /// Restore a persisted session if one exists. Guests have no session and simply
    /// browse with the public endpoints. Returns true when an account is signed in.
    /// </summary>
    public async Task<bool> InitializeAsync()
    {
        StoredAuth? stored = LoadStored();
        if (stored is null || string.IsNullOrEmpty(stored.RefreshToken)) return false;

        _accessToken = stored.AccessToken;
        _refreshToken = stored.RefreshToken;
        _expiresAt = stored.ExpiresAt;
        DisplayName = stored.DisplayName;
        Email = stored.Email;
        AvatarUrl = stored.AvatarUrl;

        // Token still comfortably valid, or refresh succeeds → keep the session
        if (_expiresAt > _clock.UtcNow.AddMinutes(2))
        {
            AuthStateChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        try
        {
            await RefreshAsync().ConfigureAwait(false);
            AuthStateChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch
        {
            ClearSession(); // revoked/expired. Fall back to guest
            AuthStateChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }
    }

    // ── Interactive sign-in ─────────────────────────────────────────

    /// <summary>
    /// Full PKCE sign-in: opens Discord OAuth in the default browser and
    /// captures the redirect on a localhost listener.
    /// </summary>
    public async Task SignInAsync(CancellationToken ct = default)
    {
        string verifier = CreateCodeVerifier();
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        string authorizeUrl =
            $"{AppConfig.SupabaseUrl}/auth/v1/authorize?provider=discord" +
            $"&redirect_to={Uri.EscapeDataString(AppConfig.OAuthCallbackUrl)}" +
            $"&code_challenge={challenge}&code_challenge_method=s256";

        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{AppConfig.OAuthCallbackPort}/");
        listener.Start();

        using var browser = Process.Start(new ProcessStartInfo(authorizeUrl) { UseShellExecute = true });

        string code;
        try
        {
            code = await WaitForCallbackAsync(listener, _strings, ct).ConfigureAwait(false);
        }
        finally
        {
            listener.Stop();
        }

        var session = await ExchangeCodeAsync(code, verifier, ct).ConfigureAwait(false);
        ApplySession(session);
        AuthStateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ── Discord bot code sign-in ────────────────────────────────────

    /// <summary>
    /// Sign in with a 6-character Discord bot code (from <c>/login</c>): redeem it for a magic-link
    /// token, then verify that token into a real Supabase session. Single-use, 5-minute TTL.
    /// </summary>
    public async Task SignInWithCodeAsync(string code, CancellationToken ct = default)
    {
        // Step 1: redeem the code for a Supabase magic-link token hash. The code itself is the credential.
        using var redeemReq = new HttpRequestMessage(HttpMethod.Post, $"{AppConfig.ApiBaseUrl}/api/auth/code/redeem")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { code = code.Trim().ToUpperInvariant() }),
                Encoding.UTF8, "application/json"),
        };

        using var redeemRes = await _http.SendAsync(redeemReq, ct).ConfigureAwait(false);
        string redeemBody = await redeemRes.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!redeemRes.IsSuccessStatusCode)
            throw new AuthException(redeemRes.StatusCode switch
            {
                HttpStatusCode.Gone => _strings.Get(StringKey.Settings_BotCode_Expired),
                HttpStatusCode.NotFound => _strings.Get(StringKey.Settings_BotCode_Invalid),
                HttpStatusCode.BadRequest => _strings.Get(StringKey.Settings_BotCode_Invalid),
                _ => _strings.Get(StringKey.Settings_BotCode_ServerError),
            });

        var redeem = JsonSerializer.Deserialize<CodeRedeemResponse>(redeemBody);
        if (redeem is null || string.IsNullOrEmpty(redeem.Token))
            throw new AuthException(_strings.Get(StringKey.Settings_BotCode_ServerError));

        // Step 2: verify the magic-link token hash into an access/refresh session.
        var session = await VerifyMagicTokenAsync(redeem.Token, ct).ConfigureAwait(false);
        ApplySession(session);
        AuthStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task<SupabaseSession> VerifyMagicTokenAsync(string tokenHash, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{AppConfig.SupabaseUrl}/auth/v1/verify")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { type = "magiclink", token_hash = tokenHash }),
                Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("apikey", AppConfig.SupabaseAnonKey);

        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        string body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            throw new AuthException(_strings.Get(StringKey.Settings_BotCode_ServerError));

        return JsonSerializer.Deserialize<SupabaseSession>(body)
               ?? throw new AuthException(_strings.Get(StringKey.Settings_BotCode_ServerError));
    }

    private static async Task<string> WaitForCallbackAsync(HttpListener listener, IAppStrings strings, CancellationToken ct)
    {
        // 5 minute window for the user to complete the browser flow
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));

        while (true)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw new AuthException(strings.Get(StringKey.Auth_Err_Timeout));
            }

            string? code = HttpUtility.ParseQueryString(ctx.Request.Url?.Query ?? "").Get("code");
            string? error = HttpUtility.ParseQueryString(ctx.Request.Url?.Query ?? "").Get("error_description");

            if (code is null && error is null)
            {
                // Favicon or stray request: ignore and keep waiting
                ctx.Response.StatusCode = 404;
                ctx.Response.Close();
                continue;
            }

            bool ok = code is not null;
            byte[] page = Encoding.UTF8.GetBytes(ResultPage(ok, error));
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.ContentLength64 = page.Length;
            await ctx.Response.OutputStream.WriteAsync(page, timeout.Token).ConfigureAwait(false);
            ctx.Response.Close();

            if (!ok) throw new AuthException(error ?? "Sign-in was denied.");
            return code!;
        }
    }

    private async Task<SupabaseSession> ExchangeCodeAsync(string code, string verifier, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{AppConfig.SupabaseUrl}/auth/v1/token?grant_type=pkce")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { auth_code = code, code_verifier = verifier }),
                Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("apikey", AppConfig.SupabaseAnonKey);

        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        string body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            throw new AuthException(_strings.Format(StringKey.Auth_Err_TokenExchangeFailed, (int)res.StatusCode, body));

        return JsonSerializer.Deserialize<SupabaseSession>(body)
               ?? throw new AuthException(_strings.Get(StringKey.Auth_Err_TokenExchangeEmpty));
    }

    // ── Token access / refresh ──────────────────────────────────────

    /// <summary>Returns a valid access token, refreshing first when close to expiry. Throws for guests.</summary>
    public async Task<string> GetValidAccessTokenAsync()
    {
        if (_refreshToken is null) throw new AuthException(_strings.Get(StringKey.Auth_Err_NotSignedIn));

        if (_expiresAt <= _clock.UtcNow.AddMinutes(2))
        {
            await _refreshLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_expiresAt <= _clock.UtcNow.AddMinutes(2))
                    await RefreshAsync().ConfigureAwait(false);
            }
            finally
            {
                _refreshLock.Release();
            }
        }
        return _accessToken!;
    }

    private async Task RefreshAsync()
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{AppConfig.SupabaseUrl}/auth/v1/token?grant_type=refresh_token")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { refresh_token = _refreshToken }),
                Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("apikey", AppConfig.SupabaseAnonKey);

        using var res = await _http.SendAsync(req).ConfigureAwait(false);
        string body = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            throw new AuthException(_strings.Format(StringKey.Auth_Err_RefreshFailed, (int)res.StatusCode));

        var session = JsonSerializer.Deserialize<SupabaseSession>(body)
                      ?? throw new AuthException(_strings.Get(StringKey.Auth_Err_RefreshEmpty));
        ApplySession(session);
    }

    /// <summary>Sign out of the account and return to guest browsing (app stays usable).</summary>
    public void SignOut()
    {
        ClearSession();
        AuthStateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ── Internals ───────────────────────────────────────────────────

    private void ApplySession(SupabaseSession session)
    {
        _accessToken = session.AccessToken;
        _refreshToken = session.RefreshToken;
        _expiresAt = _clock.UtcNow.AddSeconds(session.ExpiresIn);

        if (session.User is not null)
        {
            var meta = session.User.Metadata;
            DisplayName = meta?.CustomClaims?.GlobalName ?? meta?.FullName ?? meta?.Name ?? session.User.Email;
            Email = session.User.Email;
            AvatarUrl = meta?.AvatarUrl;
        }

        SaveStored(new StoredAuth
        {
            RefreshToken = _refreshToken,
            AccessToken = _accessToken,
            ExpiresAt = _expiresAt,
            DisplayName = DisplayName,
            Email = Email,
            AvatarUrl = AvatarUrl,
        });
    }

    private void ClearSession()
    {
        _accessToken = null;
        _refreshToken = null;
        _expiresAt = default;
        DisplayName = Email = AvatarUrl = null;
        try { _fs.DeleteFile(AuthFile); } catch { /* best effort */ }
    }

    private StoredAuth? LoadStored()
    {
        try
        {
            if (!_fs.FileExists(AuthFile)) return null;
            byte[] plain = ProtectedData.Unprotect(_fs.ReadAllBytes(AuthFile), null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<StoredAuth>(plain);
        }
        catch
        {
            return null;
        }
    }

    private void SaveStored(StoredAuth auth)
    {
        _fs.CreateDirectory(Path.GetDirectoryName(AuthFile)!);
        byte[] enc = ProtectedData.Protect(
            JsonSerializer.SerializeToUtf8Bytes(auth), null, DataProtectionScope.CurrentUser);

        // The token file can be momentarily locked (another instance, AV, indexer). A failed
        // write must never break sign-in: the session is already live in memory. Persisting is
        // a convenience for next launch. Retry briefly, then give up silently.
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                _fs.WriteAllBytes(AuthFile, enc);
                return;
            }
            catch (IOException) when (attempt < 3)
            {
                Thread.Sleep(150);
            }
            catch
            {
                return; // locked/denied. Stay signed in for this session, just don't persist
            }
        }
    }

    private static string CreateCodeVerifier()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(48);
        return Base64Url(bytes);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string ResultPage(bool ok, string? error) => $$"""
        <!doctype html>
        <html><head><meta charset="utf-8"><title>LuaTools</title>
        <style>
          body { background:#0b0b12; color:#e5e7eb; font-family:'Segoe UI',sans-serif;
                 display:flex; align-items:center; justify-content:center; height:100vh; margin:0; }
          .card { text-align:center; padding:2.5rem 3rem; background:#14141c;
                  border:1px solid rgba(255,255,255,.08); border-radius:14px; }
          h1 { font-size:1.3rem; margin:0 0 .5rem; color:{{(ok ? "#a78bfa" : "#f87171")}}; }
          p { color:#9ca3af; font-size:.95rem; margin:0; }
        </style></head>
        <body><div class="card">
          <h1>{{(ok ? "Signed in!" : "Sign-in failed")}}</h1>
          <p>{{(ok ? "You can close this tab and return to LuaTools." : WebUtility.HtmlEncode(error ?? "Please try again from the app."))}}</p>
        </div></body></html>
        """;
}


