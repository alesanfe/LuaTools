# manifest-backend — SEC-001 HTTPS front

The manifest backend (`/check_apis`, `/donatekeys/send`) lives on a bare-IP
VPS that only speaks HTTP. This Cloudflare Worker terminates TLS at the edge
and forwards exactly those two routes — the client then talks HTTPS end to
end and `AppConfig.ManifestBackendUrl` no longer needs `http://`.

## Deploy (one time, ~5 min)

Requires a Cloudflare account with the `lua.tools` zone (the account that
already serves `api.lua.tools`, `git.lua.tools`, etc.).

```bash
cd infra/manifest-backend
npx wrangler login
npx wrangler deploy
```

`wrangler deploy` prints the workers.dev URL, e.g.
`https://luatools-manifest-backend.<subdomain>.workers.dev`.

## Activate in the client

One-line change in `src/LuaTools.Infrastructure/Configuration/AppConfig.cs`:

```csharp
public const string ManifestBackendUrl = "https://luatools-manifest-backend.<subdomain>.workers.dev";
```

`EndpointSecurity.RequireHttps` already rejects `http://`, so this switch is
the whole client-side migration — no other code path changes.

## Optional: custom domain

Instead of workers.dev, add a DNS record in the lua.tools zone (e.g.
`manifest-api.lua.tools`), then uncomment the `[[routes]]` block in
`wrangler.toml` and redeploy. Same Worker, prettier URL.

## Why a proxy and not TLS on the VPS

The VPS (`167.235.229.108`, netcup) has Traefik on :443 but no router exposes
the backend service — verified Nov 2026. Fixing it there needs SSH access we
don't have from the dev machine; the Worker needs only Cloudflare access,
which the lua.tools zone already implies. If VPS access is obtained later,
certbot + a Traefik router is the alternative (RUNBOOK §6) and this Worker
can be retired or kept as a second mirror.

## Notes

- Free tier: 100k requests/day — the client makes one `check_apis` call per
  availability probe and rare `donatekeys` posts; orders of magnitude below.
- The Worker forwards the client `User-Agent` untouched — the backend gates
  `/check_apis` on it (`ManifestBackendUserAgent` in AppConfig.cs).
- Origin stays HTTP internally: Worker→VPS traffic crosses Cloudflare's
  backbone, not the public internet path an on-path attacker could ride.
  Residual risk: a compromised VPS still serves bad data — mitigated the same
  way as before (SHA-256 on downloads; SEC-002 covers the update manifest).
