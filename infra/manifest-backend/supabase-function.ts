// SEC-001: HTTPS front for the manifest backend (http://167.235.229.108),
// deployed as a Supabase Edge Function — the same Supabase project the app
// already uses for auth/downloads (AppConfig.SupabaseUrl = db.lua.tools), so
// no extra account is needed. Alternative to the Cloudflare Worker in
// worker.js — pick whichever dashboard you have open.
//
// Deploy (Supabase dashboard → Edge Functions → create `manifest-proxy`,
// paste this file, Deploy) or:
//   supabase functions deploy manifest-proxy --project-ref <ref>
//
// URL: https://<ref>.supabase.co/functions/v1/manifest-proxy
// (with the db.lua.tools custom domain: https://db.lua.tools/functions/v1/manifest-proxy)
// Then set AppConfig.ManifestBackendUrl to that URL.

const ORIGIN = "http://167.235.229.108";

// path → allowed methods. Keep in sync with the client's call sites:
//   LuaToolsApiClient.CheckSourcesAsync  → GET  /check_apis?appid=
//   DonateKeysService                    → POST /donatekeys/send
const ROUTES = {
  "/check_apis": ["GET"],
  "/donatekeys/send": ["POST"],
} as const;

Deno.serve(async (req) => {
  const url = new URL(req.url);
  const allowed = ROUTES[url.pathname as keyof typeof ROUTES];
  if (!allowed || !allowed.includes(req.method))
    return new Response("not found", { status: 404 });

  // Pass method, query, body and ALL headers through untouched — the backend
  // gates /check_apis on the client's fixed User-Agent, so stripping headers
  // would break it.
  const upstream = new Request(ORIGIN + url.pathname + url.search, req);
  const res = await fetch(upstream);

  const headers = new Headers(res.headers);
  headers.delete("server");
  headers.delete("x-powered-by");
  return new Response(res.body, { status: res.status, headers });
});
