# Self-host Wizionic

This guide runs the **host** (Blazor web app + APIs + SignalR) on your own machine or a VPS. It does not describe Wizionic's production server.

Chat, notes, gallery, and calendar still live on each client. The host stores accounts, Data Protection keys, and signaling. Provider API keys stay on each device.

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download) to run from source
- Or [Docker](https://docs.docker.com/get-docker/) to run the published image
- Optional: [Ollama](https://ollama.com) on the same machine or LAN

## Run from source

```bash
git clone https://github.com/Wizionic/wizionic.git
cd wizionic
dotnet restore App.sln
dotnet run --project App.csproj
```

The development server prints `http`/`https` URLs. `appsettings.Development.json` is a template: empty OAuth secrets, localhost OAuth redirect URIs, local SQLite at `data/homeserver.db`.

### Environment variables (production-style)

Secrets belong in the environment, not in git.

| Variable | Purpose |
|---|---|
| `BREVO_API_KEY` | Transactional email (magic links). Leave unset to skip email login. |
| `Email__SmtpUser` / `Email__SmtpPass` | Only if you switch back to SMTP |
| `Twilio__AccountSid` | Twilio Account SID (`AC…`). Required only for SMS 2FA. |
| `Twilio__ApiKeySid` | Twilio API Key SID (`SK…`). Prefer this over the account auth token. |
| `Twilio__ApiKeySecret` | Twilio API key secret. |
| `Twilio__VerifyServiceSid` | Twilio Verify Service SID (`VA…`). Create a service named Wizionic in the Twilio console. |
| `Turn__Cloudflare__TokenId` | Optional Cloudflare Realtime TURN token ID. Short-lived ICE credentials for sync across NATs. |
| `Turn__Cloudflare__ApiToken` | Cloudflare TURN API token. Server-side only; never put this in the desktop/WASM client. |
| `ZYPHRA_API_KEY` | Optional proxied Zyphra models |
| `LEMONADE_API_KEY` | Optional server-side key for proxied Lemonade models (`free-chat`, `wizionic-router`) |
| `ConnectionStrings__DefaultConnection` | Override SQLite path |

OAuth *app* Client IDs and secrets (Google, GitHub, Notion, Stripe) live in the host SQLite `OAuthProviders` table, not in `appsettings.json`. Seed them in the database (the production notes live in the private ops repo).

The broker sends `redirect_uri` for **this host**: `https://wizionic.com/api/oauth/{provider}/callback` on the public site, or `http://localhost:5150/api/oauth/{provider}/callback` on a wizard-installed Home Server. Register both (and `http://127.0.0.1:5150/…`) on each provider. A Home Server still needs its own `OAuthProviders` row (same client id/secret is fine; the stored `RedirectUri` can stay the public URL).

A wizard-installed Home Server listens on **all interfaces** (`http://*:5150`), not loopback only. The desktop app on that PC still uses `http://localhost:5150`. Other devices use `http://{computer-name}.local:5150` or `http://{lan-ip}:5150` (copy those from Settings → Home Server). Windows Firewall is opened for TCP 5150 on the **Private** profile.

The first account is created in the setup wizard (username + password, no email code). That API only accepts requests from loopback, and only while the Users table is empty. Later sign-in is password on that username. Email login codes still need a mailer (`BREVO_API_KEY` or SMTP), which a typical Home Server does not have.

The sample `free-chat` and `wizionic-router` proxied providers in `appsettings.json` point at Lemonade on `http://host.docker.internal:13305/v1/` and read `LEMONADE_API_KEY`. `free-chat` uses `Qwen3.5-4B-GGUF`; `wizionic-router` exposes the stable `wizionic/router` id and forwards to `Wizionic3.5-0.8B-router-Q5_K_M`. Both set `AllowOnHomeserver: true` so they are available on a local Home Server. The router is `IsRouterOnly` - it appears under Settings → Tool routing, not the chat model menu. Change the base URL, key, or upstream model in config; the app's saved routing id stays `wizionic/router`.

The production `deployWebsite.ps1` starts the container with `--add-host=host.docker.internal:host-gateway` so the container can reach Lemonade on the host. Lemonade must listen on `0.0.0.0:13305`. There are no array-indexed `AiProviders__Proxied__N__BaseUrl` environment overrides; the URL lives in `appsettings.json`.

`/api/proxy/*` requires a signed-in account and is rate limited. Change or remove the providers if you do not run Lemonade there.

SMS two-factor is optional. If the Twilio variables are unset, users can still enable 2FA and complete the second step with an email code. Do not put the Twilio auth token in config; use an API key.

## Docker

From the repo root:

```bash
docker build -t wizionic-host .
docker run --rm -p 8080:8080 \
  -e ASPNETCORE_ENVIRONMENT=Production \
  -e BREVO_API_KEY= \
  -v wizionic-data:/app/data \
  wizionic-host
```

Then open `http://localhost:8080`. Persist `/app/data` so the SQLite database and Data Protection keys survive container replacement.

The `Dockerfile` builds the host + WASM client only. It does not build the Windows/Linux desktop apps.

## Desktop clients

Desktop installers are built by GitHub Actions (see `.github/workflows/release.yml`) and published to [GitHub Releases](https://github.com/Wizionic/wizionic/releases/latest). Point a desktop client at your host by using that host as the account / sync server in the app.

Windows: install from the [Microsoft Store](https://apps.microsoft.com/detail/9MX9NNG2FN2B), then point Login server at this host.

Linux:

```bash
curl -fsSL https://github.com/Wizionic/wizionic/releases/latest/download/install.sh | bash
```

To publish a desktop build yourself:

```bash
# Windows (on Windows)
dotnet publish App.Maui/App.Maui.csproj -c Release -f net10.0-windows10.0.19041.0 -r win-x64 --self-contained

# Linux (on Linux)
dotnet publish App.Maui/App.Maui.csproj -c Release -f net10.0 -r linux-x64 --self-contained
```

Packaging into a Velopack Setup.exe / AppImage is handled by `scripts/pack-windows.ps1` and `scripts/pack-linux.sh`.

## What this host will not do

- It will not store WASM/MAUI chat history on the server. That is an architectural boundary.
- It will not include Wizionic production deploy scripts. Those live in a private ops repo.
