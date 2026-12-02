// SEC-001: HTTPS front for the manifest backend (http://167.235.229.108).
// The origin VPS only speaks plain HTTP; this Worker terminates TLS and forwards
// the two routes the client actually uses. Everything else 404s — the origin's
// other endpoints stay unreachable through this path.
//
// Deploy:  npx wrangler deploy        (from this directory)
// URL:     https://<name>.<subdomain>.workers.dev  — set AppConfig.ManifestBackendUrl to it.

const ORIGIN = "http://167.235.229.108";

// path → allowed methods. Keep in sync with the client's call sites:
//   LuaToolsApiClient.CheckSourcesAsync  → GET  /check_apis?appid=
//   DonateKeysService                    → POST /donatekeys/send
const ROUTES = {
  "/check_apis": ["GET"],
  "/donatekeys/send": ["POST"],
};

export default {
  async fetch(request) {
    const url = new URL(request.url);
    const allowed = ROUTES[url.pathname];
    if (!allowed || !allowed.includes(request.method))
      return new Response("not found", { status: 404 });

    // Pass method, query, body and ALL headers through untouched — the backend
    // gates /check_apis on the client's fixed User-Agent, so stripping headers
    // would break it. Hop-by-hop headers are handled by the runtime.
    const upstream = new Request(ORIGIN + url.pathname + url.search, request);
    const res = await fetch(upstream);

    // Re-wrap so the runtime doesn't try to pass through any origin headers
    // that would confuse the edge (e.g. its own Server/X-Powered-By).
    const headers = new Headers(res.headers);
    headers.delete("server");
    headers.delete("x-powered-by");
    return new Response(res.body, { status: res.status, headers });
  },
};
