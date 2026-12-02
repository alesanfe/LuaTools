# manifest-backend — SEC-001 HTTPS front

The manifest backend (`/check_apis`, `/donatekeys/send`) lives on a bare-IP
VPS that only speaks HTTP. Two ready-to-deploy TLS fronts live here — pick
whichever account you already have open:

- **`supabase-function.ts`** — Supabase Edge Function on the SAME project the
  app already uses (`db.lua.tools`). Easiest path: no new account at all.
- **`worker.js` + `wrangler.toml`** — Cloudflare Worker on the lua.tools zone.

Both terminate TLS at the edge and forward exactly those two routes — the
client then talks HTTPS end to end and `AppConfig.ManifestBackendUrl` no
longer needs `http://`.

## Deploy via Supabase (recommended — account already exists)

1. Supabase dashboard → project → **Edge Functions** → New function
   `manifest-proxy` → paste `supabase-function.ts` → Deploy.
   (Or CLI: `supabase functions deploy manifest-proxy`.)
2. URL: `https://<project-ref>.supabase.co/functions/v1/manifest-proxy`
   — with the `db.lua.tools` custom domain it should also answer at
   `https://db.lua.tools/functions/v1/manifest-proxy` (verify with curl).
3. Flip `AppConfig.ManifestBackendUrl` to that URL — done.

## Deploy via Cloudflare Worker (alternative)

Requires the Cloudflare account that serves the `lua.tools` zone.

```bash
cd infra/manifest-backend
npx wrangler login
npx wrangler deploy
```

`wrangler deploy` prints the workers.dev URL, e.g.
`https://luatools-manifest-backend.<subdomain>.workers.dev`.

Optional: put it on a lua.tools subdomain instead of workers.dev — add a DNS
record in the zone, then uncomment the `[[routes]]` block in `wrangler.toml`
and redeploy.

## Bridge patch already in the client

`DonateKeysService` refuses to send while `ManifestBackendUrl` is non-HTTPS —
users' depot decryption keys can no longer leak over cleartext even before
the proxy deploys (the feature silently re-enables once the URL flips).
`check_apis` intentionally stays on HTTP until then: it only exposes which
appids were probed, not secrets, and gating it would break availability
checks for every user.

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
