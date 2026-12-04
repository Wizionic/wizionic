---
id: web-search
title: Web search
---

# Web search

Configure the built-in web search provider in **Settings → Web search**. The Tools page only turns the **Web search** and **Summarize URL** tools on or off.

## Providers

- **Automatic** — uses Custom when a URL is set, then Wizionic Search when the server has it, then DuckDuckGo.
- **Wizionic Search** — the SearXNG instance configured on the Wizionic server. No key is needed in the app.
- **DuckDuckGo** — free, no key.
- **Custom** — your own HTTPS JSON search endpoint with an optional API key.

Page reading (**Summarize URL**) always uses Jina Reader.

## Test a provider

Choose a provider and click **Test** next to the dropdown. The result names the provider that answered. Automatic tests the saved configuration and the full fallback chain; Custom tests the current URL/key even before you save.

## Custom search

- Use an HTTPS URL template, for example `https://api.example.com/search?q={query}`. Custom requests use `GET`.
- If `{query}` is omitted, `?q=` is appended.
- Localhost and private addresses are rejected.
- The optional API key is sent as `X-API-Key`.
- The response must be JSON with a `results` array. Each result should have `title`, `url`, and `content`, `snippet`, or `description`. `web.results` and `organic_results` arrays are also accepted.
- Click **Save custom search** to use it in chat. **Test** uses the current fields even before you save.
- The URL stays on this device; the API key is encrypted at rest and can sync with Tools settings.

## Wizionic Search

The server needs `SEARXNG_BASE_URL` (or `SearXNG:BaseUrl`) pointing at a private SearXNG instance, for example `http://searxng-core:8081`. SearXNG must enable `json` under `search.formats` in `settings.yml`. The app never receives the SearXNG URL or a key.

## What leaves the device

Search queries go to the selected provider. The host proxies the request and returns the results. Do not search for secrets you would not send to that provider.

## If search fails

Automatic falls back to the next provider and notes the fallback. A Custom **401/403** usually means the URL or API key is wrong. Wizionic Search **403** means JSON output is disabled or the limiter/access policy is blocking the host. DuckDuckGo failures usually mean it is rate-limiting.
