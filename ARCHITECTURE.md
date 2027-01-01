# Wizionic Architecture

**Purpose:** Developer / agent reference for this codebase (what exists today). 

**Stack:** .NET 10 · Blazor Web App (Auto: server shell + Interactive WebAssembly) · Blazor Hybrid (MAUI Windows/mobile) · Linux desktop (GirCore Adwaita + WebKit) · SQLite · SignalR · WebRTC · Microsoft.Extensions.AI · WebView2 (Windows browser) / WebKitGTK (Linux browser)

---

## Core Values

- **Local AI** — **AMD Lemonade Server** and **Ollama** can be installed with the setup wizard on the user's machine as first-class local AI providers (chat, multimodal, and Lemonade-specific modalities). 
- **Tools Available** — Native app tools (Notes, Gallery, Calendar, Browser, web search, weather), optional OAuth OpenAPI connectors, user-selected MCP servers, first class **Home Assistant** integration — all via `Microsoft.Extensions.AI` function calling and a rules / AI / hybrid tool router.  Tools can then be used in Skills, scheduled in Workflows, or run on another signed-in device from **Agents**.
- **Privacy-first** — Chat history, notes, gallery images, and calendar events live on the client (IndexedDB / SQLite), encrypted at rest. When the public server is used as the Home Server, it does not store conversation or personal content for WASM/MAUI client.
- **Local Device to Device sync** — WebRTC DataChannel carries encrypted chats, notes, gallery, calendar, and selected settings; SignalR from the Home Server is presence + signaling only.
- **Minimal Server Footprint**  The desktop app plus a **Home Server** on the installed PC covers login, magic-link/2FA APIs, SignalR presence, and WebRTC signaling. The hosting app uses **`http://localhost:5150`**; Kestrel binds `http://*:5150` so other devices use `{hostname}.local:5150` or the LAN IPv4 (Windows Firewall Private rule on 5150). Installing Home Server from the setup wizard downloads that package from **GitHub Releases** and retargets this app’s login server to localhost. Desktop *app* updates come from GitHub Releases (Velopack) or, for the Microsoft Store Windows install, from the Store. The hosted site (Wizionic.com) is only an optional public host (web client + the same APIs) for people who do not run their own Home Server.
- **Mobile Device Support** The WASM website from the Home Server can be installed as a Progressive Web App (PWA) on Android and IOS devices.  A logged-in mobile device can relay chat AI to other devices over WebRTC.
- **Easy UI** — Make setup of local AI, integrations, and the user's private data as easy as possible.

---

## Solution Layout

```
App/
├── ARCHITECTURE.md     # This file (repo root)
├── App.csproj          # Host (Server): ASP.NET Core, APIs, SignalR hub, SQLite, auth
├── App.Core/           # Business Logic & Contracts: Interfaces, DTOs, shared models
├── App.Shared/         # Shared UI & logic: Razor components, Layouts, Common services (used by both WASM & MAUI)
├── App.Client/         # WASM Implementation: Browser-specific implementations (IndexedDB, JS Crypto)
├── App.Maui/           # Desktop/mobile clients: MAUI (Win/iOS/Android) + Linux desktop (net10.0)
├── Components/         # Server shell for Blazor Web App (App.razor, Routes.razor)
├── Apis/               # Host API endpoints (WasmApiEndpoints, SyncHub, etc.)
├── Data/               # Server-side EF Core entities + AppDbContext
├── Services/           # Server-only services: email, key protection, AI proxy
├── Pages/              # Optional server-rendered pages (e.g. Roadmap)
└── wwwroot/            # Static assets; product roadmap markdown
```

### Project Sharing Model: WASM vs desktop clients

| Layer | Shared? | Role |
|-------|---------|------|
| **`App.Core`** | ✅ Yes | Defines the "what": Interfaces (`IConversationStore`, `ISyncService`) and DTOs. No platform-specific code. |
| **`App.Shared`** | ✅ Yes | Defines the "how it looks": Razor components (`ChatPage`, `NotesPage`), Layouts, and logic common to WASM & desktop. |
| **`App.Client`** | ❌ No | WASM-specific: Implements Core interfaces using browser APIs (IndexedDB, WebCrypto). |
| **`App.Maui`** | ❌ No | Native desktop/mobile: SQLite storage, SIPSorcery WebRTC, platform browser hosts. **Windows/mobile** = MAUI Blazor Hybrid + WebView2; **Linux** = GirCore Adwaita + WebKit (not full MAUI). |


---

## Authentication & Encryption

### Sign-in required
- App features (chat, notes, gallery, calendar, tools, settings, local AI, sync) are unavailable until the user has an account. The first successful **login code** for a new email creates the account (not on the request itself).
- User requests a login code → email via Brevo (SMTP fallback) → type the 10-character code in the app or site. `/magic-login` does **not** consume a token (wrong-app clicks and mail scanners). Password and optional 2FA are alternatives. Recovery codes are shown once when 2FA is enabled. A confirmed device is remembered for 30 days. Forgot password (`POST /api/auth/reset-password`) uses the same emailed login code to **clear** the password and turn 2FA off so the account page shows **Add a password** again; it does not bypass 2FA for ordinary code login.
- Persistent cookie (`AppAuth`, or `__Host-AppAuth` on public HTTPS) with a **server-side session** row (revocable). Sliding 10-year expiry; no idle logout. Password change, password reset, and “sign out other devices” revoke other sessions. Existing cookies are upgraded, not rejected.
- Per-user **encryption key** is generated once and never rotated on login, password change, password reset, or session revoke. WASM calls `/api/auth/me` and `/api/user/encryption-key` (cookie + `X-Wizionic-Device-Id`). A bound session used from a different device must sign in again before it can fetch the key or join sync; old clients that omit the header still work.
- Desktop and WASM keep a local sign-in snapshot (server URL, user id, email, encryption key, account flags) after a successful `/api/auth/me`. If the next start cannot reach that same server, the snapshot restores local notes and history (`UsingSavedSignIn`). A 401/403 or sign-out deletes it. A snapshot for a different login server is not restored. On Windows the snapshot is DPAPI-wrapped for the current user (`MauiAuthProfileCache`); WASM uses same-origin `localStorage` (`WasmAuthProfileCache`). The Blazor Server host does not keep a snapshot.
- Data namespace: `u-{userId}-`. Signed-out UI prefs may still use a historical `wasmchat-` prefix so they never land on authenticated keys.

### At-rest encryption
- Conversation, note, gallery image, calendar event, project record, and **memory** content blobs are AES-256-GCM encrypted before local write (`WasmCryptoService` + JS helpers on WASM; native crypto on MAUI).
- Metadata (titles, dates, album/calendar names, sync flags, memory record ids/revisions) is cleartext for fast listing. Memory text, source excerpts, and persisted vector caches are encrypted; derived memory vectors live in local-only `:index` records.
- User OAuth access tokens and MCP tokens live in `IKeyStore` (encrypted when signed in), not in the central server DB.

---

## Chat Flow

```
User types in ChatPage.razor
        │
        ▼
ChatCompletionService.CompleteAsync()  (Shared)
        │
        ├── Build history from IConversationStore (decrypted messages)
        ├── Prepend locked core system prompt (KeyStoreDefaults) + About you / custom instructions from IKeyStore
        │   + pinned and relevant memories recalled locally by MemoryService (project scope when in a project chat)
        ├── Trim history to context window (reserve room for reply); track stats
        ├── If model supports tools → CompositeRequestRouter (Rules / AI / Hybrid)
        │       ├── Native tools (search_web, summarize_url, get_time, …) via /api/tools/*
        │       ├── Notes / Gallery / Calendar tool modules (local stores)
        │       ├── OAuth OpenAPI connector tools (when installed)
        │       ├── MCP tools from McpToolSource
        │       └── Lemonade client tools (image/3D/audio/video/STT/TTS) when configured
        └── ChatModelCatalogService.GetChatClientForModel()
                ├── ollama/*     → direct to Ollama OpenAI-compat (default :11434/v1)
                ├── lemonade/*   → direct to Lemonade OpenAI-compat (default :13305/v1)
                │                 · image models → LemonadeImageService (not chat loop)
                │                 · Omni collections → server-side multimodal tools
                ├── proxied/*    → POST /api/proxy/chat (server-side key)
                └── user-keyed cloud/{provider}/* → OpenAI-compat client (base URL + key on device)
        │
        ▼
Streaming tokens → UI (TTFT / total / ctx used/limit); IConversationStore saves encrypted JSON
        │
        ├── If authenticated + auto-sync on → ISyncService queues WebRTC sync
        └── If automatic memory is on → MemoryExtractionService asks the active chat model for durable user facts
            and saves independent encrypted memory records with provenance
```

**Context compact:** Toolbar button summarizes older turns to free window space without clearing the chat.

**Runtime self-awareness:** the locked core identifies `{{assistant_name}}` as the assistant in Wizionic and points to Runtime facts. After routing/tool selection, `ChatCompletionService` appends a `# Runtime facts (this turn)` system block built by `RuntimeFactsPrompt` (`App.Core/Chat`): model label/id/provider, context window + tier + router/pin/recent-turn summary, route summary, attached and loadable tool groups, tool-calling/vision/Omni capability, and knowledge cutoff when known. This mirrors the meaningful Model/Context/Route/Tools/Loadable trace lines without replaying the raw trace or post-response timings (TTFT, tok/s, token counts). The block contains no credentials, URLs, or server launch/backend settings.

### Memories (`App.Core/Memory`, `App.Shared/Services/Memory`)

Memories are one record per entry, not a RAG database and not a settings blob.

| Piece | Detail |
|-------|--------|
| **Model** | `MemoryEntry` — `Id` (`mem:<32hex>`), scope (`global` or `proj:<id>`), kind (profile/preference/instruction/person/project/goal/event/fact/correction), text, status (active/superseded/archived), pinned, sensitive, origin (manual/auto/import), optional subject key, source conversation/excerpt, extractor model, confidence, valid-until, timestamps, and consolidation provenance (`ConsolidatedFromIds`, action, run id, reason, model, timestamp, supersedes/superseded-by links). `MemoryService` migrates legacy `IKeyStore` memories into independent records (pinned, manual) and clears the old key; `IKeyStore` additionally stores `MemorySettings` (auto-collect off by default, use-in-chat on, include-sensitive off, auto-consolidate off, last consolidation attempt time). |
| **Storage** | `MemoryStore` writes each entry through `ProjectStore` / `IDocumentStore` under its `mem:` id, so bytes are encrypted at rest in IndexedDB (WASM) or SQLite (MAUI) and the entries appear in the project-record index. Local-only `mem:<id>:index` cache records hold `MemoryVector` (model id, text hash, vector, timestamp); cache records are excluded from sync and backups, invalidated by tombstones, and rebuilt lazily. |
| **Sync and backup** | Memory entries travel as project-style `ProjectBlock` records with per-record revisions and tombstone versions (`Z...`). `WebRtcSyncCoordinator` filters outgoing/incoming memory records by `AutoSyncMemories` (other project records follow `AutoSyncChatHistory`), so deletions win and stale peers cannot resurrect entries. `ProjectsBackupSection` includes memory records as raw project blocks with project backups and labels them `memory` (backups are plaintext by default). Vectors never sync. |
| **Recall** | `MemoryService.BuildPromptBlockAsync` filters active, non-expired, sensitivity-allowed entries in scope. Project chats read `ProjectInfo.UseAccountMemory` (default true, legacy JSON compatible); when off, global/account entries are excluded while project-scoped entries remain. Pinned entries go into the core block (budget ~6k chars). Non-pinned entries are ranked locally with keyword overlap + cosine similarity when `Keys.HelpEmbedModelId` is set (otherwise keyword only), top 6 / ~3.2k chars, wrapped as user facts lower than the operating rules. The trace records pinned/recalled counts; the result also returns `MemoryPromptRef` (id, pinned flag, text hash — no copied text) for message chips. |
| **Automatic extraction** | After a successful non-draft reply, `ChatCompletionService` fires `MemoryExtractionService.ExtractAsync` (same chat model, extra request, 60 s timeout, serialized). The model returns JSON add/update/supersede operations; `MemoryExtractionParser` validates them, secrets are rejected, sensitive topics require the opt-in, duplicates/subject keys update existing entries, and project chats write project-scoped entries. Project override also limits existing/target candidates to in-scope entries. Failures never affect chat. |
| **Consolidation** | `MemoryConsolidationService` groups related active entries locally per scope (`MemoryConsolidationPlanner`), asks the active chat model for structured merge/supersede/flag ops (`MemoryConsolidationPrompt`), validates ids/scope/secrets/sensitivity (`MemoryConsolidationValidator`), and applies merge/supersede as a new active entry plus superseded source entries (`MemoryConsolidationApplier`). Source text and provenance remain stored; generated entries record `ConsolidatedFromIds`, action, run id, model, and reason. Manual **Consolidate now** uses the last selected chat model; opt-in automatic checks are throttled to 24 h and triggered after replies and on Settings load. **Undo last** restores the source entries and tombstones the generated entry for the newest run. |
| **Export / import** | `MemoryService.ExportMarkdownAsync` produces paste-compatible Markdown (`[yyyy-MM-dd] - text`, grouped by kind, optional About you/custom instructions section); `ExportJsonAsync` emits versioned `wizionic.memories` JSON; `ImportAsync` accepts Wizionic JSON, Markdown exports, `[date] - text` lines, and bullet/plain lists with text dedupe. Sensitive items are excluded unless explicitly selected. Pure formatters/parsers/ranking/consolidation rules live in `MemoryHelpers.cs`. |
| **UI** | Settings → You → **Memories**: auto-collect/use/sensitive/auto-consolidate toggles; **Consolidate now**, **Undo last**, feedback, and **Consolidation history**; add form (text, kind, global/project scope, always include, sensitive); searchable list with kind/origin/scope/status/consolidated badges, pin/edit/delete; delete all; copy-for-another-AI, Markdown/JSON export, clipboard/file import. **Stored details** exposes timestamps, source, and consolidation provenance. Local edits schedule project sync and reload via `MemoryService.Changed` / `OnProjectsChanged`. Assistant replies with used memories show a hover-labelled brain/count chip that expands on click to Pinned/Recalled chips resolved live from memory ids/hashes stored on `ChatMessage.UsedMemories`; missing entries show Deleted memory without resurrecting text. Project → **Instructions** includes **Use account memories in this project**. |

No memory text, sources, vectors, or extraction data are stored on wizionic.com. With a cloud chat model, automatic extraction sends the same exchange (plus a few existing memory lines) to that provider as a second request.

**Sidebar pins:** `LocalConvo.IsPinned` / `PinnedChangedTicks` drive a pinned group above unpinned chats. Pins sync through `ConvoSyncPayload` with LWW; sidebar `SortOrder` stays device-local. Pinned rows use click only (`appNotesReorder.start(..., canReorder=false)`), and reorder/drop filters pinned chats out of the unpinned list. SQLite uses `conversation_meta.is_pinned` / `pinned_changed_ticks`; WASM stores the same fields in `StoredMeta`.

**Chat search and batch delete:** The AI Chats sidebar header opens a compact search panel (`IChatSearchService` / `ChatSearchService`, `ChatSearchRules`). It scans visible, unlocked conversations on demand without a plaintext index or model call, reports progress with cancellation, returns one best hit per chat, and opens the match with `scrollToChatSearchHit`. A checklist header button enters selection mode (row checkboxes, Select all, one shared busy confirmation); `IConversationStore.DeleteConversationsAsync` tombstones all selected chats in one SQLite transaction (WASM loops IndexedDB) and returns timestamps for per-chat sync deletes before the sidebar and active chat refresh once. Regular sidebar chats only; project chats use project Search.

**Reply rendering:** `ChatPage.FormatMessage` runs Markdig and wraps fenced code blocks with a language chip (when the fence declares one) and a **Copy** button (`data-copy-code`, handled by a delegated listener in `chatInterop.js`). The bundled `vendor/highlightjs/highlight.min.js` highlights declared languages automatically through `appHighlightCodeBlocks`; there is no language picker. Assistant bubbles use `.chat-markdown`, styled through `--md-*` theme tokens for headings, bold, inline code, links, code blocks, and table headers, but **message/input surfaces always come from the app theme**. Six palettes are available (`data-md-theme` on `<html>`): Ocean/Parchment/Candy for light themes and OpenCode/Synthwave/Gruvbox for dark themes; Ocean and OpenCode are defaults. `ThemeService` stores light and dark choices separately and normalizes legacy palette ids; the Appearance sync blob carries both. A reply containing a table widens the message column through `:has()` (up to 1320 px); the composer keeps its own width. Markdown colors are scoped to `.chat-page`, so note Markdown is unaffected.

### Notes (local notebooks + AI tools)

| Piece | Detail |
|-------|--------|
| **UI** | `NotesPage.razor` (`/notes`) - notebooks, Quill HTML entries, floating add; click-to-edit; last notebook restored on this device; collapsible sidebar search panel opened from a header magnifier icon (Find in notes / Ask my notes). Editing is shared with the Projects preview via `NoteEntryEditor` (mount baseline, draft checkpoints, commit/sync) and `NoteEntryContent` (read-only rendering) |
| **Layout** | **One column** default; optional **Two columns** CSS grid in row-major order that uses the full available workspace width instead of the centered chat-width cap. The preference is stored per user in `localStorage` via `appNotesUi`, narrow viewports fall back to one column, and an edited entry stays in its column |
| **Store** | `INoteStore` — WASM IndexedDB / MAUI SQLite; bodies AES-GCM encrypted; titles cleartext |
| **Dictation** | Mic on the Quill toolbar; rolling ~25s STT windows via `ISpeechTranscriptionService`. Model is `UserProfileSettings.NotesSttModelId` (Settings → Voice), not the Chat profile STT slot |
| **Lecture audio** | MAUI only: `INoteAudioStore` encrypted opus/webm blobs in `note_audio_*` tables. Device-local (not WebRTC). WASM is dictation-only |
| **Theme** | Default paper and ink follow the app theme. Each entry may override them with validated `NoteBackgroundColor` / `NoteBackgroundChangedTicks`; `NotePaperStyle` produces readable CSS variables. Authored inline colors stay as written |
| **Clipboard** | Whole-entry and Quill-selection plain-text copy, right-click plain-text and formatted-text copying, and plain-text paste with a one-shot Ctrl+V fallback are implemented in `quillInterop.js` |
| **Chat handoff** | “Add to notes” from chat; Notes → Chat “Edit with AI” (`INotesChatHandoff`); optional images via `IConversationMediaBuffer` |
| **AI tools** | `NotesToolModule`: `search_notes`, `list_notebooks`, `list_note_entries`, `create_notebook`, `add_note_entry`, `append_to_note_entry`, `update_note_entry` |
| **Search** | `INotesSearchService` decrypt-on-search over unlocked notebooks (no plaintext FTS on disk) |
| **Deletion** | Entry/notebook/recording deletes no longer run automatic storage compaction (`VACUUM` stays an explicit Sync-page action on a worker thread). Delete confirmation stays open with the shared busy state. |
| **Routing** | Attached when `ContextualRequestRouter.MessageSuggestsNotesTools` (or AI router picks `Notes`) |
| **Protection** | Password-protected notebooks blocked for tools until unlocked in the UI |
| **Sync** | Auto-sync after a **dirty** local save via `INotesSyncBridge` (click-to-edit with no HTML change does not stamp `ModifiedAt` or enqueue). Entry merge is `NoteSyncMerger` (per-entry LWW). Background metadata is included in entry fingerprints and resolved independently from text conflicts. Notebook titles LWW via `TitleChangedTicks` (placeholder/id titles never overwrite a real name). Note items jump the WebRTC queue ahead of gallery images. Audio bytes do not sync |

### Creations (Gallery albums + AI tools)

| Piece | Detail |
|-------|--------|
| **UI** | `GalleryPage.razor` (`/gallery`, shown as **Creations**) — albums, grid, lightbox, video poster tiles, password-protect album, reorder, rename/delete media everywhere; **Videos / Audio / 3D Models** merge physical items with virtual chat attachments |
| **Store** | `IGalleryStore` — album meta + encrypted image/3D/audio/video bytes; thumbs for grid (including video posters); short-lived display URLs for lightbox (avoid multi-MB data URLs in Blazor); `RenameImageAsync` updates name metadata and sync fingerprint without rewriting bytes |
| **Chat handoff** | Lemonade/chat-generated images can be saved into albums; `IConversationMediaBuffer` + `IGalleryChatHandoff` |
| **AI tools** | `GalleryToolModule`: `list_gallery_albums`, `list_recent_chat_images`, `save_to_gallery` |
| **Routing** | Gallery intent heuristics, or image generate + “save to gallery” paths; often co-attached with Lemonade |
| **Sync** | `SyncItemKind.Album` (meta only) + `AlbumImage` (per-image); `GallerySyncMerger` / bridges |
| **Quota** | `IStorageQuotaService` + `SumStoredImageBytesAsync` (meta size sum) |

No server-side gallery storage.

### Calendar (local multi-calendar + AI tools)

| Piece | Detail |
|-------|--------|
| **UI** | `CalendarPage.razor` (`/calendar`) — Google Calendar–style Day / Week / Month / Year; mini-month sidebar; color + visibility layers |
| **Models** | RFC 5545–aligned `LocalCalendar` / `CalendarEvent`; `WorkflowId` (`X-WIZIONIC-WORKFLOW`) reserved for future workflow triggers |
| **Store** | `ICalendarStore` — meta cleartext for grid; full event JSON AES-GCM encrypted |
| **iCalendar** | `CalendarIcs` (Ical.Net) — export/import `.ics`, ICS URL **subscribe** (poll; WASM via `/api/calendar/ics-fetch`), RRULE presets, occurrence expansion. Subscribed event rows are device-local (not WebRTC), like Workflows. Sound alerts while the app is running. |
| **AI tools** | `CalendarToolModule`: `list_calendars`, `list_events`, `add_calendar_event`, `update_calendar_event`, `delete_calendar_event` |
| **Routing** | `MessageSuggestsCalendarTools` or AI router module `Calendar` |
| **Sync** | `SyncItemKind.Calendar` / `CalendarEvent`; `CalendarMetaSyncPayload` / `CalendarEventSyncPayload`. **Excluded:** Workflows system calendar (`IsWorkflowCalendar` / id `wizionic-workflows`) and any event with `WorkflowId` (device-local schedules only) |

No server-side calendar storage.

---

## Local AI: Ollama + AMD Lemonade Server

Wizionic treats **two local OpenAI-compatible servers** as first-class peers. Both are configured on **Local AI** (`LocalAiPage.razor`); settings stay on-device (`IKeyStore`).

| Backend | Default base URL | Model id prefix | Catalog / metadata |
|---------|------------------|-----------------|-------------------|
| **Ollama** | `http://localhost:11434` | `ollama/{name}` | `/api/tags` + `/api/show`; falls back to `/v1/models` when the URL is Lemonade-compatible |
| **Lemonade** | `http://localhost:8000` or `http://localhost:13305` (AMD installer) | `lemonade/{id}` | `/api/v1/models` or `/v1/models` (`max_context_window`, labels) |

### Dual config UI

- Separate base URL (and optional Lemonade API key) fields; **Refresh models** per section.
- A blank Lemonade base URL means **not configured** (`IKeyStore.IsLemonadeConfigured`). `LemonadeModelCatalogResolver.NormalizeOptionalBaseUrl` preserves blank instead of falling back to the default, services call `RequireBaseUrl` to fail clearly, the preview pane shows a placeholder, and settings sync never repopulates a cleared URL from a peer.
- Per-model: label, context size, chat, tools, vision (Ollama); Lemonade/cloud also store image/edit/TTS/STT and, for Omni collections, the concrete component targets.
- Pointing the **Ollama** base URL at Lemonade is supported: list + context use OpenAI-compatible endpoints when Ollama `/api/tags` / `/api/show` are missing.
- Browser HTTPS → local HTTP is **mixed content**; prefer MAUI, or set CORS origins (`OLLAMA_ORIGINS`, `LEMONADE_ALLOWED_ORIGINS`) and avoid mixed content on the public site.

### models.dev metadata

[models.dev](https://models.dev) is a public catalog of provider endpoints and model specs (context/output limits, modalities, tools/vision, pricing). Wizionic uses it as an **enrichment** source, never as authority over a running local server or a user override:

- Cloud provider templates and provider ids come from models.dev; native-SDK providers (OpenAI, Anthropic, Google, xAI, Groq, …) keep curated base URLs because models.dev omits `api` for them.
- Providers that are **not listed** on models.dev (e.g. CometAPI) still match individual model names against the canonical model index. The host also builds a reseller-alias map from provider model ids, and matching normalizes snapshot/date suffixes (`deepseek-v3-1-250821` → `deepseek-v3.1`). Unmatched rows stay `CTX 0` and are marked “not in models.dev”.
- `Refresh models` prefers vendor-reported fields, then models.dev, then name heuristics. `Sync metadata` re-applies catalog values to existing rows; user overrides and `IsAdded` win.
- Ollama/Lemonade only use models.dev when the local server does not report a context window or capability.
- Host routes `/api/model-catalog/providers`, `/provider/{id}`, `/models` and `/aliases` cache the upstream JSON for 24 h. Clients fall back to the public models.dev endpoints when the host cache is unavailable. Only public metadata is requested; no keys or chat content leave the device through this path.

**Key files:** `App.Core/ModelsDev/*`, `Apis/ModelCatalogEndpoints.cs`, `Services/ModelsDevCatalogService.cs`, `CloudProvidersPage.razor`, `CloudModelCatalogResolver.cs`, `OllamaCapabilitiesResolver.cs`, `LemonadeModelCatalogResolver.cs`

### Model routing in the chat picker

| Selection | Behavior |
|-----------|----------|
| `ollama/*` chat model | Streaming chat completion to Ollama |
| `lemonade/*` chat model | Streaming chat completion to Lemonade |
| `lemonade/*` **image** model (`IsImageGeneration`) | Send = image generate/edit (not the chat loop); param strip (steps, CFG, size, seed, upscale) |
| `lemonade/*` **Omni** collection (`IsOmniCollection`) | Chat completion with **client tools disabled** so Lemonade’s server-side planner owns image/edit/TTS. The collection also exposes image/edit/TTS/STT roles through its components. |
| `cloud/*` multi-modal model | Chat, plus image/edit/TTS/STT when the model has those roles |

Capability icons and toolbar actions follow the **selected model’s own capabilities**. A model profile overrides a role when its slot is set; an empty slot falls back to the chat model’s capability or the best installed local model.

### Model capabilities and profiles

Capabilities live on the model, independent of how a profile selects it:

- `SupportsChat` is explicit (nullable for legacy data). A model can be Chat + STT + TTS at the same time.
- `SupportsTools`, `SupportsVision`, `IsImage`, `IsEdit`, `IsTts`, `IsTranscription`, `IsAudioGeneration`, `Is3D`, `IsVideo`, `IsEmbeddings`, `IsReranking`.
- Lemonade Omni collections store `ImageTargetModel`, `EditTargetModel`, `TtsTargetModel`, and `SttTargetModel`. `LemonadeModelCatalogResolver.ResolveTargetModel` maps the Omni entry to the concrete endpoint model (`kokoro-v1`, `Whisper-Tiny`, the image component).
- Resolution order for palette/mic/Speak/Read aloud/3D/audio: **profile slot → selected chat model capability (image/edit) → best installed Lemonade model → off**.
- `ModelProfile.Model3DId`, `MusicModelId`, `SfxModelId`, and `VideoModelId` pin media models for the profile; the image/edit and video slots can select either Lemonade or cloud models. The native image and video tools resolve the profile slots first, so the composer, dialogs, and chat use the same model.
- Profiles remain useful for pinning a stack across providers; they are no longer the only place a modality can exist.
- **Selection integrity:** `IKeyStore.IsLoaded` gates model-list rebuilds. While a settings/key-store reload is in flight, the chat picker keeps its previous list instead of resolving against empty profiles. A selected profile that still exists is authoritative even when a partial catalog snapshot omits it; missing profile options are restored from `KeyStore.GetModelProfile`, and the `<select>` is recreated (`@key`) when the option list changes so the DOM matches `selectedModel`. A last-resort model is provisional (`ChatPage._autoSelectedModel`), is re-resolved when profiles/catalog return, and is never written to `LastSelectedModel`.

**Key files:** `LemonadeModelSettings.cs`, `CloudProviderConfig.cs`, `ChatModelInfo.cs`, `LemonadeModelCatalogResolver.cs`, `CloudModelCatalogResolver.cs`, `ChatModelCatalogService.cs`, `ChatPage.razor`, `SettingsPage.razor`, `ChatCompletionService.cs`

**Key files (legacy model list):** `LocalAiPage.razor`, `OllamaModelSettings` (Core), `OllamaCapabilitiesResolver.cs`, `WasmKeyStore` / `SqliteKeyStore`

---

## Lemonade modalities (image, 3D, audio, video, speech, Omni)

Beyond chat, Lemonade exposes modality-specific APIs used from `ChatPage` and optional client tools.

### Image generation & edit

| Capability | Service | API (typical) | UI |
|------------|---------|---------------|-----|
| **Generate** | `ILemonadeImageService` / `LemonadeImageService` | Lemonade images endpoint (OpenAI-style or Lemonade extensions) | Palette button / + menu when a Lemonade model is selected; advanced panel (model, steps, CFG, WxH, seed, upscale) |
| **Edit (img2img)** | Same; only models with **`edit`** label | Edit path with source image bytes | + menu / bot ⋮ “Edit image”; edit fails on generate-only models (e.g. some Z-Image) |
| **Upscale** | Optional post-step (e.g. RealESRGAN variants) | After generate/edit | Panel upscale selector |

Results are stored as **attachments** on assistant messages (PNG base64). Copy / download via JS interop (`chatInterop.js` / `App.razor`).

### 3D reconstruction ("Make it 3D")

| Capability | Service | API (typical) | UI |
|------------|---------|---------------|-----|
| **Image → mesh** | `ILemonade3DService` / `Lemonade3DService` | `POST /v1/3d/generations` with base64 `image`, `model`, optional `resolution`/`bg_removal`/`uv` (TRELLIS) or `octree_resolution`/`triangles` (TheNoise); returns GLB (STL/OBJ for TheNoise) | **Make 3D** on generated/uploaded chat images, the full-size preview, or a gallery tile’s ⋮ menu; model/advanced dialog; interactive GLB viewer; **Add to chat** |
| **Chat tool** | `Lemonade3DToolModule` (`lemonade_generate_3d`, module `Lemonade3D`) | Uses `IConversationMediaBuffer` to resolve the latest chat image (or an explicit `generation_id`); can generate a reference image from a prompt when none exists; optional `resolution`, `background`, `uv`, `seed` | Attached by the `3d` rules/AI intent; defaults match the dialog (TRELLIS 512, model-default background/UV, random seed); the trace records the source image id/name/size/age/hash and every option; result buffered as an artifact with the source image as thumbnail and listed in virtual Creations → 3D Models |
| **Viewer** | `Lemonade3DViewer.razor` | Blob URL from raw GLB (`modelViewerInterop.js`) | Vendored `model-viewer` (`wwwroot/vendor/model-viewer`) |

Lemonade models labeled `3d` are modality-only (`Is3D`), never chat-eligible. The resulting GLB is stored as an assistant **attachment** (`model/gltf-binary`) and encrypted with the conversation like images; the viewer only holds a short-lived blob URL. In chat the model is added to the transcript automatically and appears in the virtual **Creations → 3D Models** view (with the source image as its thumbnail) while that chat exists; **Save to album** there materializes a durable physical copy. A model generated from the standalone Creations 3D dialog is saved physically through `ILemonade3DCreationStore` (`GalleryImage` with `ContentType=model/gltf-binary`, source-image thumbnail, encrypted like an image); Gallery tiles show a 3D badge and their lightbox renders `Lemonade3DViewer` instead of an `<img>`. The 3D intent is checked before image generation so “make this image 3D” cannot be answered as a Cloud image request.

Chat and Projects behave the same: typed 3D requests are sent as normal chat turns, and when a source image exists in the conversation the model calls the native `lemonade_generate_3d` tool (the same tool used for compound prompts with a new-image/audio/video ask). The **Make it 3D** dialog opens only from explicit actions — the per-image **Make 3D** button, the image preview, or the composer's **stars → Make 3D…** — so typed or pasted chat text is never intercepted or cleared. The tool omits nothing the dialog sets — TRELLIS resolution defaults to 512 and background/UV stay at the model default — so a rerun from chat matches the dialog unless the model overrides a parameter.

When the dialog finishes it raises `OnCompleted` (`Lemonade3DRunInfo`) with the bytes, file name, elapsed time and a provenance trace. In an ordinary chat `ChatPage` adds the model to the transcript automatically (with the source image as its attachment thumbnail; `PersistToCreations=false`) and the trace appears under the message's **Model reasoning / tool calls** disclosure; its virtual Creations → 3D Models item stays until the chat is deleted. In a project chat the dialog ignores physical auto-save, `ChatPage` adds the message automatically, hides **Add to chat**, and `SaveProjectOutputs` materializes the GLB into the project's Creations album and creates one `m:` link. Because project chats keep generated images as Creations links, `ChatPage.HydrateProjectImageAsync` puts the newest linked image back into `IConversationMediaBuffer` before a turn (source `chat-image`, so it is not re-attached); both `lemonade_generate_3d` and `generate_video` also fall back to the newest buffered image when a `generation_id` from chat history no longer resolves.

### Audio generation (music & sound effects)

| Capability | Service | API (typical) | UI |
|------------|---------|---------------|-----|
| **Generate** | `ILemonadeAudioService` / `LemonadeAudioService` | `POST /v1/audio/generations` with `model`, `prompt`, optional `lyrics`/`vocal_language` (ACE-Step), `duration`, `steps`, `cfg` (ThinkSound), `seed`; returns WAV | `lemonade_generate_music` and `lemonade_generate_sound_effect`; inline audio player in chat; virtual Creations → Audio view |

Models labeled `audio-generation` (`ace-step`, `thinksound`, `openmoss` recipes) are modality-only and never chat-eligible. The tool module picks ACE-Step for music and ThinkSound/OpenMOSS for SFX when both are installed. WAV bytes are buffered as a media **artifact** (never sent back through the model) and attached to the chat turn; they appear in the virtual **Creations → Audio** view (derived from chat attachments) while that chat exists, and **Save to album** materializes a physical copy with the bytes' real MIME type (`.wav` for music/SFX, `.wav` or `.mp3` for speech). Audio generation is synchronous and GPU-heavy; music defaults to 30s (max 180), SFX to 5s (max 30). “Play music” / volume commands stay with Home Assistant.

### Video generation (text & image)

| Capability | Service | API (typical) | UI |
|------------|---------|---------------|-----|
| **Job start** | `ILemonadeVideoService` / `LemonadeVideoService` | `POST /v1/videos` with `model`, optional `prompt`, `image` (raw base64), `duration`/`video_frames`, `fps`, `width`/`height`, `steps`, `cfg_scale`, `seed`, `output_format`; returns `202` + job id | `generate_video`; text-to-video or image-to-video |
| **Poll** | Same service | `GET /v1/videos/{id}` (`queued`, `running`, `completed`, `failed`, `canceled`, `paused`) | Chat trace reports status changes; cancel uses `POST /v1/videos/{id}/cancel` |
| **Content** | Same service | `GET /v1/videos/{id}/content` → raw bytes + media type | `VideoBlobPlayer.razor` (blob URL); virtual Creations → Videos view (with poster backfill) |

Video models are modality-only (`IsVideo`) and never chat-eligible. Lemonade detection requires the `video` or `image-to-video` label; name heuristics are not used because custom chat GGUFs often contain names like Wan or Animate. Cloud video models are detected from models.dev `IsVideo` metadata or known hosted video names (and can be toggled manually); video-only cloud models stay out of the chat picker unless Chat is explicitly enabled. `IVideoModelCatalog` / `VideoModelCatalog` merges Lemonade and cloud video models (`lemonade/{model}` and `cloud/{provider}/{model}`) and resolves the profile Video slot first. `IVideoGenerationService` / `VideoGenerationService` owns the shared start → poll → poster → attachment/artifact flow for `generate_video`, the Chat **Generate video from image** dialog, and Gallery **Make Video**, routing to `ILemonadeVideoService` or `ICloudVideoService`. Cloud video jobs use a route-aware `CloudVideoRoutes` / `CloudVideoService`: the OpenAI-style `/v1/videos` multipart submit (`model`, `prompt`, integer `seconds`, `size` defaulting to `1280x720`, optional `input_reference`), status polling, and MP4 download from `/v1/videos/{id}/content` (falling back to `video_url`) cover Flux/Veo/MiniMax/Seedance/Wan/HappyWan. On CometAPI, Grok Imagine Video uses JSON `POST /grok/v1/videos/generations` (`model`, `prompt`, `duration`, `resolution`, image `data:` URI), polls `GET /grok/v1/videos/{request_id}`, and downloads `video.url`; Kling uses model routes (`POST /text-to-video/{model}` or `/image-to-video/{model}` with `contents` and `settings`; `/omni-video/{model}` for Omni), polls `GET /tasks?task_ids={id}` (falling back to `/kling/v1/videos/{image2video|text2video|omni-video}/{id}` when Comet cannot resolve the model-route task), and downloads the video from `data[0].outputs[]` or `task_result.videos[0].url`. Job polling uses the provider snapshot captured at submit time so a later provider lookup cannot lose a running job. The generic `kling_video` alias maps to `kling-4.0`, `kling_omni_video` maps to `kling-3.0-omni`, and unsupported task-specific Kling aliases return a clear error. Cancellation is best-effort (only routes with a cancel endpoint call it). Chat paths (`PersistToCreations=false`) keep the clip as an encrypted chat attachment and expose it through the virtual **Creations → Videos** view; the generator captures a poster thumbnail (stored on the attachment) and returns no physical Gallery copy. The standalone Gallery path (`PersistToCreations=true`) saves through `ILemonadeVideoCreationStore` into the physical Videos album with its thumbnail. Chat dialogs automatically add the clip to the transcript; Gallery **Make Video** refreshes the album index and reloads the Videos view. Image-to-video requires a Lemonade model with the `image-to-video` label; cloud models accept `input_reference` unless the id marks text-to-video only. Video defaults to a 4-second chat clip (max 20s) and can take minutes; “animate this image” uses the latest chat image when the request is image-to-video.

### Speech-to-text (STT)

- `ILemonadeSpeechService` — record mic (JS WAV interop) → Lemonade **transcription** model (e.g. Whisper).
- Mic button on the input toolbar when STT is available (not on pure image models).
- Transcript fills the chat textarea for send (push-to-talk dictation).
- Notes uses rolling capture (`appMicRollingStart`) and `ISpeechTranscriptionService` with `NotesSttModelId`.

### Text-to-speech (TTS) and voiceovers

- `ISpeechSynthesisService` / `SpeechSynthesisService` is the single speech selector/synthesizer. It resolves the active model profile's **Text-to-speech** slot and **Voice** (Lemonade/Kokoro or cloud provider), with the raw chat model as fallback. Chat Read aloud and `text_to_speech` both use it, so the profile voice is the source of truth and clips stay consistent across turns. The effective voice is always resolved (provider default, then known model fallback such as `alloy` for OpenAI speech models, `shimmer` for Kokoro) so the trace and file name never say “default voice.”
- `SpeechVoiceCatalog` (Core, pure) supplies the profile Voice picker: curated common Kokoro voices plus OpenAI-style aliases, curated OpenAI voices matched to `gpt-4o-mini-tts` vs. `tts-1`/`tts-1-hd`, and merging of provider-discovered voices (`/tts/voices`); unknown/OpenMOSS providers keep free text. `SettingsPage` shows a grouped dropdown with an explicit **Default — <voice>** option and **Custom voice…** fallback for unlisted IDs or style instructions.
- Cloud speech uses `ICloudSpeechService` when the profile's TTS slot is cloud; Lemonade uses `ILemonadeSpeechService` (`POST /v1/audio/speech`). The shared 4,000-character limit lives in `SpeechSynthesisLimits`.
- Toolbar: auto-speak replies toggle. Per-message **Speak**. Playback via JS (`appPlayAudioBase64` / `appPlayAudioBase64Wait`); Omni may already attach audio — prefer Omni audio over client TTS when present.
- **`SpeechToolModule`** (`text_to_speech`, module `Speech`, built-in toggle `audio.speech`) replaces the old Lemonade-only `lemonade_text_to_speech`. The tool has no voice argument: it uses the active profile's selected model and Voice. It requests WAV (providers that only return MP3 keep their actual MIME/extension), rejects overlong text instead of silently truncating, and never returns base64 to the model.
- Successful speech goes through `GeneratedAudioPublisher`: buffer a chat artifact with `IConversationMediaBuffer` (no physical Gallery copy) and return the real **file name** plus honest status — the internal `artifact_id` stays in the tool trace and is never presented as the file name. `ChatCompletionService` attaches the artifact to the assistant turn; `ChatPage` shows the existing audio player with Download, and the clip appears in the virtual Creations → Audio view until the chat is deleted (Save to album materializes a physical copy).

### Voice mode (wake word)

Soundwave control on Chat (needs both STT and TTS). Not the same as push-to-talk mic.

```
listen (mic open, echoCancellation)
  → energy VAD in chatInterop.js (`appVoiceListenStart`)
  → speech end = ~1.1s silence
  → STT that utterance
  → require wake word (`IKeyStore.AssistantName`) unless Settings → Voice “Keep listening after a command”
  → Send() the same chat path (HA routing, tools, fallbacks)
  → TTS the reply with mic muted
  → listen for the wake word again
```

Default: **every command needs the wake word** so AVR music / background noise is not transcribed. Optional `UserProfileSettings.VoiceFollowUpWithoutWake` allows ~30s of follow-ups. Utterances longer than 8s are ignored unless that follow-up window is open.

**Wake word storage:** `IKeyStore.AssistantName` on the **profile** (`UserProfileSettings.AssistantName`) plus a dedicated key `wasm-assistant-name`. `HomeAssistantAssistantName` is an alias for routing call sites. Do **not** stamp the old HA-blob default `"Home"` over a saved name; `KeyStoreDefaults.IsDefaultAssistantName` recognizes both the current `"Wiz-Ionic"` default and legacy `"Home"`. Syncs with settings category **Profile**. UI: Settings → Voice. Help: `settings-voice`.

### Omni collections

- Models labeled as **collections / Omni** plan multimodal steps **on the Lemonade server** (image, edit, speech).
- Wizionic runs a normal streaming completion but **disables client function-invocation** for that turn so client tools do not compete with the collection planner.
- Embedded data-URI images/audio in the reply are extracted by `OmniMediaExtractor` into `Attachment`s for the chat UI.

### Lemonade client tools (`LemonadeToolModule`, `Lemonade3DToolModule`, `LemonadeAudioToolModule`, `LemonadeVideoToolModule`)

When Lemonade is configured, optional ME.AI tools can expose image generate/edit, image-to-3D, music/SFX generation, voiceovers, and video generation to **tool-capable chat models** (subject to PureChat routing). Omni turns keep client tools off. 3D, audio, speech, and video live in separate `Lemonade3D` / `LemonadeAudio` / `Speech` / `LemonadeVideo` modules so each has its own Tools toggle and `allowed-tools` token; skills and workflows can therefore combine images, 3D, audio, speech, and video without enabling every modality.

Image edit tools (`lemonade_edit_image` and cloud `edit_image`) resolve their source through `ChatImageResolver`: optional explicit base64, then `generation_id` from the media buffer, then the latest chat image (uploads included) with a trace note when a missing id falls back. Models never need to handle image bytes. Uploaded images in Chat get a compact `ChatImageActions` icon strip (3D, Edit image, Generate video) in the message row; generated image cards reuse the same strip plus Download, Copy, and Save to Creations icons. **Edit image** reuses the image panel with an explicit `Attachment` source, and **Generate video** opens `ImageVideoDialog` for that image. The full-size preview keeps separate text buttons for every action (Download, Copy, Save to Creations, Make 3D, Edit image, Generate video, Close). **Composer hub:** The composer has one `ChatComposerHub` (pure state in `App.Core/Chat/ChatComposerHub.cs`) behind a stars button: its title and popover list the active profile's modalities, and its **Open dialog** actions cover image edit/generation, video, 3D, text-to-speech, music, and sound effects. Pending images switch the first three to image edit/image-to-video/Make 3D; the audio and voiceover actions depend only on their model/provider availability. `ImageVideoDialog` accepts an optional source (image-to-video vs. text-to-video), reusing `IVideoGenerationService` and listing Lemonade plus cloud models from `IVideoModelCatalog` in both modes; the **+** button uploads directly. `TextToSpeechDialog` uses `ISpeechSynthesisService` with the active profile selection shown and a 0.5–2.0 speed override. `AudioGenerationDialog` is one shared Lemonade audio dialog with a Music / Sound effect toggle; the menu's **Generate music…** and **Generate sound effect…** entries open it preselected to that mode. Direct audio dialogs emit `GeneratedAudioClip`; `ChatPage.AppendGeneratedAudioMessageAsync` adds the turn automatically (project chats materialize through `SaveProjectOutputs`, ordinary chats stay virtual in Creations → Audio). Project chats keep generated images as Creations media links: inline project-output chips reuse `ChatImageActions` and resolve bytes on demand via `ResolveProjectMediaAttachmentAsync`; `ArtifactPreview` exposes optional Edit image/Generate video callbacks backed by ChatPage wrappers (switching to the project Chat tab first). Gallery image tiles reuse `ImageVideoDialog` via a **Make Video** tile-menu item and refresh the Videos album on completion.

**Hybrid virtual media views:** `ChatMediaLibrary` virtual methods (`IChatMediaLibrary`) project chat video/audio/3D attachments into the dedicated **Videos / Audio / 3D Models** views with `ChatVirtualMedia` IDs, without copying bytes into Gallery storage. Those views merge virtual chat items with physical durable items (legacy items, standalone Gallery dialog output, or saved copies). Chat-generated audio/video/3D are no longer physically auto-saved: deleting a conversation removes its virtual items automatically. **Save to album** on a virtual item materializes a physical copy (with thumbnail) in a regular album; project media links materialize non-image generated attachments into the project’s album. Legacy auto-saved physical copies matched to chat attachments are migrated once into virtual items (their thumbnail is carried onto the attachment) and soft-deleted from the auto album. Video tiles missing a stored thumbnail extract a poster lazily; virtual posters are saved on the attachment and physical posters are persisted to the Gallery item. Delete/backfill/migration preserve message timestamps so old cached clips do not reorder as new.

**Media rename:** `MediaRenameService` resolves a Creations media id as a physical Gallery item (`IGalleryStore.RenameImageAsync`) or a virtual chat attachment (`IChatMediaLibrary.RenameMediaAsync` for both `chat|` image and `chat-media|` media ids), updates its sync metadata/fingerprint, then propagates the name to every project `:m:` link (`ProjectMediaLink.Title` + project document row name) and stored `ProjectSource` output chips in project chats. `GalleryPage` exposes **Rename…** in the tile menu and lightbox pencil; `ProjectsPage` linked-media rows use the same inline pencil/edit pattern as uploaded project files. `MediaRenameRules` trims, preserves the current extension when omitted, and caps names at 240 characters. Gallery image sync fingerprints include the name so renames propagate to other devices.

**Media delete:** `MediaDeleteService` deletes one canonical Creations item — a physical Gallery item (`SoftDeleteImageAsync` + album/image delete sync), a `chat-media|` virtual attachment, or a `chat|` My Media pointer — and schedules the matching album or chat sync. SQLite album image and album deletes do not run `VACUUM`; the content row and metadata update immediately, freed pages remain reusable on the database freelist, and explicit `CompactAsync` remains the path for shrinking the file. The service finds every project `:m:` link matching the item (physical links match album + image, chat-backed links match image id), tombstones those link records, schedules project sync, and removes matching `ProjectSource` output chips only from chats belonging to the affected projects (their `project-chat:` conversations and linked chats; saving and scheduling those chats) without touching message text or tool traces. `MediaDeleteRules` holds the pure link-matching, affected-project, project-count, and confirmation/result wording rules (`MediaDeleteRulesTests`). Creations tile menus and the lightbox trash button use the service; the lightbox stays open on the next item (or previous when the last was deleted). Project linked-media rows and the `ArtifactPreview` header (optional pencil/trash callbacks used only for project files and linked media) call the same service. Delete confirmations open immediately with wording that warns linked projects will be affected, and the shared `ConfirmDialog` remains visible with a disabled **Deleting…** button, spinner, and `aria-busy` until the operation and refresh finish. **Unlink** still removes only the current project's link.

`IConversationMediaBuffer` keeps a per-conversation ring of images, documents, and media **artifacts**. ChatCompletionService buffers the latest chat image (including uploads) before the tool loop, then turns buffered 3D/audio/video artifacts into chat attachments after it. Tool results stay short (ids only), so multi-MB base64 never enters the model context. Project chats store generated images only as Creations links, so `ChatPage` re-adds the newest linked image to the buffer before a turn.

**Key files:** `LemonadeImageService.cs`, `LemonadeSpeechService.cs`, `SpeechSynthesisService.cs`, `SpeechVoiceCatalog.cs`, `Lemonade3DService.cs`, `LemonadeAudioService.cs`, `LemonadeVideoService.cs`, `CloudVideoService.cs`, `CloudVideoRoutes.cs`, `VideoModelCatalog.cs`, `VideoGenerationService.cs`, `Lemonade3DCreationStore.cs`, `GeneratedAudioStore.cs`, `LemonadeVideoCreationStore.cs`, `OmniMediaExtractor.cs`, `AudioFileFormats.cs`, `LemonadeToolModule.cs`, `Lemonade3DToolModule.cs`, `LemonadeAudioToolModule.cs`, `SpeechToolModule.cs`, `GeneratedAudioPublisher.cs`, `LemonadeVideoToolModule.cs`, `TextToSpeechDialog.razor`, `AudioGenerationDialog.razor`, `ChatImageResolver.cs`, `ChatImageActions.razor`, `ChatComposerHub.cs`, `GeneratedAudioClip.cs`, `ImageVideoDialog.razor`, `ConversationMediaBuffer.cs`, `MediaRenameService.cs`, `MediaDeleteService.cs`, `AudioBlobPlayer.razor`, `VideoBlobPlayer.razor`, `ChatPage.razor`, `chatInterop.js`, `App.razor` (mic + audio helpers)

---

## Streaming, generation stats, and context management

### Streaming & stop

- Local Ollama and Lemonade chat use `GetStreamingResponseAsync` with progressive UI updates (`onPartialText`).
- **Stop** cancels the active `CancellationTokenSource` mid-stream.
- `MaxOutputTokens` (e.g. 4096) caps runaway generations.

### Stats line (per assistant message)

Collapsible “Model reasoning / tool calls / stats” includes a compact line from `ChatCompletionStats.FormatLine()`:

- **TTFT** — time to first token after the model HTTP call starts  
- **total** — wall time for the model call  
- **prep** — client setup before the request (if ≥ ~50 ms)  
- **in / out** tokens, **tok/s**, **stream** / **stopped**  
- **ctx used/limit (pct%)** — context window fill (server usage or estimate)  
- **trimmed N** — older history messages dropped for this request  

### Tool routing modes (Rules / AI / Hybrid)

Dumping every tool schema into a small local model inflates prefill and can degrade answer quality. Wizionic attaches the **modules needed for the turn**, plus a small set of pinned built-ins that ride every turn.

**Tier 0 pins (always attached).** `IKeyStore.PinnedBuiltinToolIds` holds built-in catalog ids the user set to **Always** in Tools. Defaults are `web.search`, `web.summarize`, `weather`, `time`, `calculator`, `skills.create` — cheap read-only capabilities where a missing tool fails the whole answer while an extra schema only costs a little context. `ChatCompletionService` passes `PinnedToolIds` into `IToolProvider.GetToolsForModules(..., pinnedToolIds:)`, so pins are attached even when the route is `PureChat` (a misroute then costs one extra tool call instead of an "I don't have that tool" reply). Pins are device-local (`wasm-builtin-tool-pins`, not part of tools sync) and are skipped when the model's context window is below `PinnedToolsMinContext` (16k). `CompositeToolProvider` resolves pins per descriptor: a module-level pin attaches the whole module, a function-level pin (Native) attaches only that function.

| Mode (`ToolRoutingMode` in `IKeyStore`) | Behavior |
|----------------------------------------|----------|
| **Rules** (default) | `ContextualRequestRouter` heuristics only — wake word / HA session stickiness / **device-intent keywords** (lights, play music, AVR, Denon, climate, covers, …), browser panel, Notes/Gallery/Calendar/PDF/image/utility. Zero router model cost. |
| **AI** | `AiRequestRouter` asks a configured **routing model** (`ToolRoutingModelId`) for JSON module names. No tools on the router call. For `lemonade/*` and `ollama/*`, classification uses `HelpEmbeddingClient.CompleteRouterAsync` (`enable_thinking: false`, short `max_tokens`) so Qwen thinking models do not return empty / non-JSON `ChatResponse.Text`. Cloud routing models still use ME.AI (`ChatResponseFormat.Json`). Falls back to the rules route only on timeout, empty reply, or unparseable JSON. A rules-detected wake word, device command, or open browser panel always wins over the router (`{mode}→Rules (device)`), because a deterministic route should not be discarded. The browser is not loadable through `load_tools` (it depends on panel state); Home Assistant *is* loadable, with a safety reminder in the manifest, so a missed device phrase can still recover. A successful JSON result otherwise stands as-is (no merge with rules); multi-intent cases the small router drops are recovered by `load_tools`, so a hard-constraint merge pass is not needed. A Home Assistant module in that JSON is kept only when the message is a device command or includes the wake word; otherwise it is dropped so ordinary questions (trading, coding, advice) stay PureChat. HA session stickiness is **off** so weather after lights still reclassifies. |
| **Hybrid** | Rules first; if the route is “strong” (HA wake word or device intent, browser panel, clear Lemonade image intent) keep it. Otherwise call the AI router. If only deterministic tools are enabled (Time, Calculator, Notes, Calendar, Gallery, PDF), Hybrid stays on rules and skips the router call. Without a routing model configured, Hybrid/AI degrade to Rules. **Router context (P3-lite):** `ChatCompletionService` passes the last two exchanges as compressed `"User: …" / "Assistant: …"` lines (`BuildRecentTurns`, 4 lines max, 160 chars each, 1,200-char cap) via `IRequestRouter.ClassifyRequestAsync(..., recentTurns)`. Rules ignore them. `RoutingSession.LastModules` is recorded per turn and rendered as a one-line hint (`"Recently used modules in this chat: …"`, 15-min TTL) — never unioned into a route, never enforced. |

**Tier 1 escalation (`load_tools`).** `ToolEscalationModule` adds one callable stub whose *description* is the index of enabled-but-unloaded groups (`HomeAssistant`, `Notes`, `Calendar`, `Gallery`, `Pdf`, `Lemonade*`, `Cloud`, `MCP`). Calling it appends that group's real `AIFunction`s to `ChatOptions.Tools` for the next iteration (`FunctionInvocationContext.Options` is the same options instance the invoking client reuses) and returns a one-line manifest instead of the schemas. That turns an under-provisioned turn into one extra tool call instead of a capability denial. Escalating `HomeAssistant` also inserts `BuildHomeAssistantPrompt` (device catalog, tool guidance, safety rules) into `FunctionInvocationContext.Messages`, so an escalated turn behaves like a routed one. The browser stays rule-gated: it depends on panel state. Guards: the stub is only added when the context window is at least 8k (`EscalationMinContext`), and one turn may load at most 12 functions (`MaxEscalatedFunctions`); `Skills` is not listed while `create_skill` is already attached.

**Tiering (P4).** `ToolExposureTierPolicy.ForContext(modelInfo.ContextSize)` yields `Roomy` at ≥32k and `Tight` below it (an unknown window resolves to the 8k default, so it lands on `Tight`; device RAM is not consulted). `ChatCompletionService` passes the tier through `IRequestRouter.ClassifyRequestAsync(..., tier)`. On `Roomy`, `CompositeRequestRouter` returns the rules route labelled `Roomy→Rules` — with HA session stickiness enabled, since there is no router to recover a follow-up — and never calls the routing model. Rationale: pins plus `load_tools` repair a misroute in one iteration, while the router costs a serial round trip inside the turn's `prep` and produced `not a device`, `not a photo`, `not a model`, and `follow-up needs history` in observed traces. Pins attach at ≥16k (`PinnedMinContext`), the `load_tools` stub at ≥8k (`EscalationMinContext`). Every turn records the decision: `🧭 Context: Roomy (1M) · router skipped · pins 5 · recent turns 2`, then `🧭 Route: Roomy→Rules → …`, and the tool list carries its approximate cost (`🔧 Tools (5, ~1.4k tok schema): …`). On `Tight` the same line reports the router time (`router Hybrid 812ms`), so the tier comparison is visible in a single screenshot. Selecting **AI router** explicitly on a Roomy model keeps the router on that tier — that is the A/B switch for deciding whether it still earns its round trip.

**Built-in tool toggles.** `Tools → Built-in` stores a three-state exposure per built-in id: `Off` (hard gate), `Auto` (attach when the turn needs it), `Always` (Tier 0 pin). `string id → ToolExposure` lives in `IKeyStore.GetBuiltinToolExposure` / `SetBuiltinToolExposureAsync`; `Off` ids persist as `DisabledBuiltinToolIds` (`wasm-builtin-tools`, synced under **Tools**) and `Always` ids as `PinnedBuiltinToolIds` (`wasm-builtin-tool-pins`, device-local). The first load seeds the Tier 0 defaults and persists them, so an empty pin list later means the user cleared it. The web search provider and Custom URL/key live on `Settings → Web search`; the Tools page only sets exposure. `BuiltinToolGate` is a hard gate: it removes disabled modules from `GetActiveModules()`, filters individual `AIFunction`s (Native is per-function), and keeps them out of the AI router prompt. `ChatCompletionService`, project turns, `SkillRunner`, and slash skills all resolve tools through the provider, so a disabled tool is never sent to the model. The desktop setup wizard asks about Home Assistant before the Lemonade/Ollama step; signed-out answers are written as the unprefixed device default and inherited by the first sign-in via the legacy-key fallback.

```mermaid
flowchart TD
  Msg["Last user message"] --> Comp["CompositeRequestRouter"]
  Comp --> Mode{"ToolRoutingMode"}

  Mode -->|Rules| Rules["ContextualRequestRouter<br/>keywords · wake word · panel state"]
  Mode -->|AI| AI["AiRequestRouter<br/>small routing model → JSON modules"]
  Mode -->|Hybrid| Strong{"Rules 'strong' match?<br/>HA wake · browser open · clear image intent"}

  Strong -->|yes| Rules
  Strong -->|no| AI
  AI -->|timeout / parse fail| Rules

  Rules --> Route["RequestRoute<br/>module list · optional skill id"]
  AI --> Route

  Route --> Skill{"Skill route?<br/>/skill-name or run skill …"}
  Skill -->|yes| Force["Force allowed-tools modules<br/>+ inject SKILL.md body"]
  Skill -->|no| Pick["Attach AITools for selected modules<br/>+ MCP/OAuth when open"]

  Force --> Chat["ChatCompletionService<br/>UseFunctionInvocation loop"]
  Pick --> Chat
  Chat --> Trace["Tool trace: 🧭 Route …"]
```

`CompositeRequestRouter` is the app-wide `IRequestRouter`. `ChatCompletionService` records the route in tool traces (`🧭 Route: …`) and appends module-specific system instructions when needed.

Known module names for the AI router: `Native`, `Cloud`, `Lemonade`, `Lemonade3D`, `LemonadeAudio`, `LemonadeVideo`, `Gallery`, `Calendar`, `Notes`, `Pdf`, `HomeAssistant`, `BrowserAgent` (plus MCP tools when utility/MCP path is open).

**Configure:** Settings / chat tool-routing UI → mode + catalog model id. Stored in `WasmKeyStore` / `SqliteKeyStore` and can sync under settings categories (e.g. local-ai / related prefs).

### Context window UI & compact

| Mechanism | Behavior |
|-----------|----------|
| **Auto-trim** | Before each completion, drop oldest non-system turns so estimated tokens fit under `contextLimit − reserveOutput` |
| **Tool-result budget** | Tool results accumulate *during* the function-invocation loop, after auto-trim. Each turn gets a character budget (`Clamp(contextLimit, 4k, 60k)`); results are truncated against the remaining budget, and once it is spent further tool calls return "budget reached — answer with what you have". Traced as `✂️ Tool results hit this turn's budget …`. |
| **Context button** | Toolbar pill `used/limit` (e.g. `1.2k/32.8k`); **orange ≥80%**, **red ≥90%**; click runs **compact** |
| **Compact** | Isolated summarize call over older turns → one summary assistant message; keeps last ~6 messages; frees window without full clear |

**Key files:** `IChatCompletionService.cs` / `ChatCompletionStats`, `ChatCompletionService.cs` (`TrimHistoryToContext`, streaming), `ChatPage.razor` (ctx button, compact), `app.css` (`.ctx-btn`)

---

## Hosted AI provider proxy (server-side keys)

`AiProviders:Proxied` in `appsettings.json` / environment defines server-side OpenAI-compatible providers. The WASM/MAUI client fetches `GET /api/proxy/providers` and calls `POST /api/proxy/chat`; `AiProviderProxyService` resolves the provider, adds `Authorization: Bearer <key>` (and an optional secret header), and forwards to `{BaseUrl}/chat/completions`. Keys stay on the host.

- `free-chat` and `wizionic-router` both use Lemonade at `http://host.docker.internal:13305/v1/` with `LEMONADE_API_KEY`. The production deploy adds `--add-host=host.docker.internal:host-gateway`; Lemonade listens on `0.0.0.0:13305`.
- `wizionic-router` exposes the stable public id `wizionic/router`; `UpstreamModelId` forwards to the actual served GGUF (`Wizionic3.5-0.8B-router-Q5_K_M.gguf`). Updating the model only changes server config.
- `IsRouterOnly` hides a model from the chat picker while keeping it in Settings → Tool routing.
- `AllowOnHomeserver` opts a provider in on a local Home Server; the default is off.
- `ServerProxyChatClient` forwards `temperature`, `max_tokens`, `response_format`, `enable_thinking`, and `chat_template_kwargs`; the proxy retries without optional fields if the upstream rejects them.
- `/api/proxy` requires authorization and uses the `ai-proxy` rate-limit policy.

**Key files:** `Apis/AiProxyEndpoints.cs`, `Services/AiProviderProxyService.cs`, `Services/AiProviderProxyOptions.cs`, `App.Shared/Services/ServerProxyChatClient.cs`, `ChatModelCatalogService.cs`.

## Opt-in data collection (feedback + tool-calling traces)

The separate collection service (`data.wizionic.com`, FastAPI + PostgreSQL/pgvector) lives in its own repository; the Wizionic host database never stores feedback or chat content. Clients reach it through authenticated host proxy endpoints so the ingest token stays server-side and WASM needs no CORS.

- **Host proxy** (`Apis/DataCollectionEndpoints.cs`, registered in `Program.cs`): `/api/data-collection/status` (GET `{available}`), `/api/data-collection/reports` (POST → `v1/reports`), `/api/data-collection/training/examples` (POST → `v1/training/examples`), `/api/data-collection/submissions/{id:guid}` (DELETE with `X-Receipt-Token`), and `/api/data-collection/submissions/{id:guid}/attachments` (POST raw bytes with `X-Receipt-Token`, `Content-Type`, `?filename=`; 6 MB proxy cap). All use `RequireAuthorization()`. Options come from `DataCollection` config (`DataCollection__BaseUrl`, default `https://data.wizionic.com`; `DataCollection__IngestToken`), mapped to `App.Core.Configuration.DataCollectionOptions`. JSON routes cap client bodies at 1 MB; upstream responses are capped at 256 KB. Adds `Authorization: Bearer <IngestToken>`, maps upstream 401/403 to 503 misconfiguration, preserves 404/413/422/429, and returns 502 for connectivity/other failures. With no ingest token, `/status` reports `available:false` and submissions return 503 (Home Servers without the env var stay disabled).
- **Client service** (`App.Core/DataCollection/IDataCollectionService.cs`; `App.Shared/Services/DataCollectionService.cs`; `NullDataCollectionService` for host/SSR): WASM and MAUI register the real singleton, the host registers the no-op for `ChatCompletionService`. Consent settings and local receipts live per user in `ISyncPreferencesStore` (`app-data-collection-settings-v1`, `app-data-collection-receipts-v1`) — device-local, not synced. Active training consent requires enabled + timestamp + the current `DataCollectionDefaults.ConsentPolicyVersion`.
- **Payloads** (`App.Core/DataCollection/DataCollectionPayloads.cs`, `DataCollectionModels.cs`): snake_case builders/parsers with validation and fixed truncation caps. Reports send kind (`bug`, `feature`, or `content`), title, body, optional contact email/locale/metadata, app version, platform, consent policy/timestamp, and raw install id (server hashes it). Training traces send `schema_version: "v1"`, model, provider (derived from model id when omitted: `lemonade`, `ollama`, or cloud provider id), app version, messages (user request + final reply), tools (name, description, schema), tool calls (name, arguments JSON, result, status), outcome, tags (`source`, `platform:<label>`), consent fields, and install id. Receipts keep id, token, kind, title, timestamp newest-first (cap 20). Chat context helpers build opt-in transcript and tool-trace text attachments (cap 200k/100k chars) from visible `ChatMessage` data; no system prompt or HTTP inspector dump is included.
- **Attachments and chat reporting**: `FeedbackDialog.razor` accepts pasted/dropped/file-picked screenshots (up to 4, client-side resize/compress via `chatInterop.js`, 5 MB server cap, 6 MB host proxy cap) and optional chat transcript/tool-trace checkboxes when opened from the assistant ⋮ **Report / feedback…** menu (`ChatPage.BuildFeedbackChatContext`). The dialog’s Type dropdown includes Bug report, Feature request, and Report inappropriate content (server `kind=content`; migration `0002_content_report_kind`). Reports are created first, then attachments upload one by one using the receipt token; per-file failures come back as warnings while the report stays sent. Duplicate reports cannot receive attachments. Server files live under `ATTACHMENTS_DIR` (`./data/attachments`, bind-mounted in compose); deleting a report via receipt or admin removes its files, and SQLAdmin exposes an auth-protected attachment download route. `ReportContentDialog`/`ContentReportService` remain for compatibility but the chat/Settings chat-report entry now uses the collection flow.
- **UI**: Settings category **Privacy** (`SettingsPage.razor`) has Report a bug / Request a feature (disabled unless the host reports available), the **Share tool-calling traces** toggle (off by default; enabling records consent time, disabling clears it), and **Your reports** with confirmed Delete using the stored receipt. `FeedbackDialog.razor` requires explicit consent and handles unavailable/validation/duplicate/error states. Help lives in `privacy-data.md` (`{#feedback}`, `{#training-traces}`) and `settings.md` (`{#privacy}`).
- **Training capture** (`ChatCompletionService.cs`): checks `IsTrainingConsentActiveAsync()` at turn start; records tool calls only when active, in both the main `FunctionInvoker` and the Ollama raw-JSON fallback (`InvokeToolAsync`), skipping the `load_tools` meta-tool. On a non-drafting, non-cancelled turn with at least one tool call and non-empty user/assistant text it calls `SubmitTrainingAsync` fire-and-forget (never delays or fails chat; service catches all exceptions). Source tag comes from `SkillExecutionContext.Current?.Source` or `chat`.
- **Consent/deletion**: turning trace sharing off stops future submissions; already-sent traces remain (client has no per-trace receipt; admins can delete in the collection admin UI). Report Delete removes the report via its receipt; the collection server cascades to training rows linked by `source_submission_id` (the client does not set that link today).

## Vision Proxy (image routing for non-vision models)

Many useful local or cloud models are **text-only** but users still want to attach images or PDFs. Vision proxy is a **routing layer** that sends attachments to a designated vision-capable model first, then injects the description as text into the conversation for the model the user actually selected.

### How it works

```
User attaches image/PDF and chats with a text-only model
        │
        ▼
Is selected model vision-capable?
        ├── Yes → image bytes sent directly to that model (normal multimodal path)
        └── No  → is a vision proxy configured?
                    ├── No  → attachment ignored for LLM context
                    └── Yes → vision proxy model describes the attachment(s)
                              → text prefix injected into user message
                              → text-only model receives description, not raw bytes
```

1. The user picks a vision-capable model as the **vision proxy** on a model profile (Settings → Model profiles).
2. On send, `WasmChatCompletionService.ApplyVisionProxyAsync` finds the latest user message with image/PDF attachments.
3. Each attachment is sent to the proxy model with a describe/summarize prompt.
4. Descriptions are prepended as `[Image context — described by vision proxy model '…']` and **attachments are stripped** from the payload to the target model.
5. A tool-trace line (`👁️ Vision proxy …`) appears in chat so the user sees routing happened.

### Configuration surfaces

| Surface | Where | Purpose |
|---------|-------|---------|
| **Model profiles** (`SettingsPage.razor`) | Profile → **Vision** | The only user-facing vision-proxy slot. `ModelProfile.VisionProxyModelId` is resolved by `ModelProfileId.ResolveVisionProxyModelId`. |
| **Server proxied providers** (`appsettings` + `AiProviderProxyOptions`) | `IsVisionProxy` on a model entry | Same pattern for CORS-restricted cloud models routed via `POST /api/proxy/chat`. Handled in `AiProviderProxyService.ApplyVisionProxyAsync`. |
| **Chat UI** (`Chat.razor`) | Eye icon on input bar | Shows when the current model relies on a proxy; tooltip names the proxy model. |

Per-model local vision-proxy checkboxes (`OllamaModelSettings.IsVisionProxy`, `LemonadeModelSettings.IsVisionProxy`) were removed; model capabilities are separate from the profile’s vision-proxy slot.

### Code paths

| Path | Handler | When |
|------|---------|------|
| **Local Ollama** | `WasmChatCompletionService` → `DescribeAttachmentViaVisionProxyAsync` | `ollama/*` models without `SupportsVision`; proxy from `WasmKeyStore.GetVisionProxyModelName()` |
| **Proxied cloud** | `AiProviderProxyService.ApplyVisionProxyAsync` | Models via `/api/proxy/chat` where target lacks vision but provider has `VisionProxyModelId` |

### Design notes & future direction

- **Single proxy per profile** — each model profile has at most one vision proxy (`ModelProfile.VisionProxyModelId`). Server provider config keeps its own `IsVisionProxy` entry.
- **Last user turn only** — proxy runs on the most recent user message with attachments (not the full history), keeping token cost bounded.
- **PDF support** — PDFs are treated like images through the same describe/summarize prompt path.
- **Expansion candidate** — this routing slot could grow into richer orchestration (e.g. route by attachment type, pick cheapest vision model, or a custom trained routing model) without changing the chat UI contract.

**Key files:** `SettingsPage.razor`, `ModelProfile.cs`, `ChatPage.razor`, `ChatCompletionService.cs`, `AiProviderProxyService.cs`, `AiProviderProxyOptions.cs`

---

## Tool Use

Tools are composed by `CompositeToolProvider` from injectable **`IToolModule`** implementations plus cached MCP / OpenAPI connector tools. Each module exposes `ModuleName`, `IsAvailable`, and a list of `AITool` functions via `Microsoft.Extensions.AI`.

| Module | Tools | Where it runs | Availability |
|--------|-------|---------------|--------------|
| **Native** (`NativeToolModule`) | `search_web`, `summarize_url`, `get_time`, `calculate`, `get_current_weather` | Host via `POST /api/tools/*` (Wizionic Search, DuckDuckGo, or Custom; Jina Reader for pages) | When utility intent / AI router attaches `Native` |
| **Notes** (`NotesToolModule`) | `list_notebooks`, `list_note_entries`, `create_notebook`, `add_note_entry`, `append_to_note_entry` | Client → `INoteStore` | Always registered; attached on notes intent |
| **Gallery** (`GalleryToolModule`) | `list_gallery_albums`, `list_recent_chat_images`, `save_to_gallery` | Client → `IGalleryStore` | Always registered; attached on gallery/image-save intent |
| **Calendar** (`CalendarToolModule`) | `list_calendars`, `list_events`, `add_calendar_event`, `update_calendar_event`, `delete_calendar_event` | Client → `ICalendarStore` | Always registered; attached on calendar intent |
| **Lemonade** (`LemonadeToolModule`) | Image generate/edit | Client → Lemonade base URL | When Lemonade image models are configured; off for Omni turns |
| **Lemonade3D** (`Lemonade3DToolModule`) | `lemonade_generate_3d` | Client → Lemonade `/v1/3d/generations`; saves through Gallery | When a Lemonade model has the `3d` label; separate Tools toggle; off for Omni turns |
| **LemonadeAudio** (`LemonadeAudioToolModule`) | `lemonade_generate_music`, `lemonade_generate_sound_effect` | Client → Lemonade `/v1/audio/generations`; saves through Gallery | When a Lemonade model has the `audio-generation` label; separate Tools toggle; off for Omni turns |
| **Speech** (`SpeechToolModule`) | `text_to_speech` | Client → active profile's TTS provider (Lemonade or cloud); saves through Gallery | When a TTS provider/model is available; separate **Text to speech** toggle; off for Omni turns |
| **LemonadeVideo** (`LemonadeVideoToolModule`) | `generate_video` | Client → Lemonade or cloud `/v1/videos` start/poll/content; chat attachment or Creations → Videos | When a Lemonade or cloud video model is configured; separate **Video generation** toggle; off for Omni turns |
| **OpenAPI OAuth connectors** (`OpenApiConnectorToolSource`) | Curated tools per installed connector (Gmail, GitHub, …) | Client → host `/api/connectors/*` proxy with user tokens | When user has connected OAuth connectors |
| **MCP servers** (`McpToolSource`) | User-enabled remote MCP tools | Client → MCP HTTP/SSE remote URL | When servers installed + enabled (+ token if required) |
| **HomeAssistant** (`HomeAssistantToolModule`) | `ListEntities`, `ListLights`, `ControlLight`, … | MAUI → direct LAN HTTP to HA | MAUI only, when HA configured |
| **BrowserAgent** (`BrowserAgentToolModule`) | `navigate_to`, `get_page_content`, `click_element`, `fill_field` | MAUI → native WebView JS eval | MAUI only, when browser panel open |

**Web search providers:** `NativeToolModule` sends the selected provider and optional Custom URL/key to `POST /api/tools/web-search`. `AppTools` resolves **Automatic** as Custom when a URL is set, then Wizionic Search when `SEARXNG_BASE_URL` (or `SearXNG:BaseUrl`) is configured, then DuckDuckGo (JSON + HTML scrape). Wizionic Search is a private server-side SearXNG backend (`http://searxng-core:8081` on a shared Docker network); the client never receives its URL or a key. Custom is HTTPS-only and sends its optional key as `X-API-Key`; the host uses it only for the proxied request and does not persist or log it. Page reading always uses Jina Reader. The provider and Custom values live in `IKeyStore` and sync under **Tools**. The provider card is on **Settings → Web search**; the Tools page only toggles the built-in tools.

**Routing:** Before each completion, `CompositeRequestRouter` (Rules / AI / Hybrid — see [Tool routing modes](#tool-routing-modes-rules--ai--hybrid)) classifies the last user message and narrows the tool set. HA and Browser force module tools when their panel/wake-word routes apply, and HA can also be pulled in on demand through `load_tools`.

On WASM, `HomeAssistantToolModule` and `BrowserAgentToolModule` are not registered; null services satisfy Core interfaces but expose no agentic tools.

Tool execution traces are shown in the chat UI (`ToolExecutionTrace`). Models that support function calling get an automatic multi-turn tool loop via `UseFunctionInvocation`.

---

## Agent Skills (SKILL.md)

Reusable procedural knowledge for the chat agent, stored **locally** as portable [Agent Skills](https://agentskills.io/specification) documents (`SKILL.md`).

| Piece | Detail |
|-------|--------|
| **Format** | Official frontmatter: `name`, `description`, optional `license`, `compatibility`, `metadata`, `allowed-tools` + freeform markdown body |
| **Extensions** | `author` / `version` / `tags` / `trigger-phrases` / `input-schema` live under `metadata` (portable) |
| **Store** | `ISkillStore` → preferences-backed JSON (WASM/MAUI); **not** on the central server DB |
| **UI** | Tools page → **Skills** tab (`SkillsPanel.razor`): list, create (form), raw editor, upload `.md`, export, run modal, import examples. The shared `WorkflowRunPanel` shows live step/tool progress and **Cancel**; it collapses when finished and offers **Save result** for project runs. |
| **Run** | `ISkillRunner` forces modules from `allowed-tools` via `SkillToolResolver`, injects skill body as system instructions, reuses `ChatCompletionService` + function invocation |
| **Chat** | Type `/skill-name` or `run skill skill-name` — `ContextualRequestRouter` attaches skill tools + body. Also **trigger phrases**: `SkillTriggerMatcher` (App.Core) matches the message against every enabled skill's `trigger-phrases` and hyphenated name written as words; a unique match of at least two whole words (and no mention of "skill") attaches the skill the same way. Ambiguous matches attach nothing. |
| **Drafts from chat** | Three paths, all landing in Tools → Skills → Drafts for review. (a) The model calls `create_skill` when asked. (b) **Save as skill** on any reply that used tools: `SkillSaveFromChatService` sends the turn's request, answer, and tool trace to the chat model with `SkillSaveFromChatPrompts` (JSON contract: name, description, body, allowed tools, trigger phrases, reason), then `SkillDraftService.ProposeAsync` validates and stores it. (c) **Improve a skill…** in the reply's ⋮ menu: same path with the existing SKILL.md included and `SkillDraftRequest.Updates` set; `SkillDraft` carries `UpdatesSkill`, and `ApproveAsync` applies it through `SkillVersionService.SaveManualAsync` (new live version, policy preserved) instead of creating a second skill. Drafts of an existing name keep its version so approval bumps it. Nothing is enabled without an explicit approval. |
| **Run log** | `ISkillRunLogStore` — source (`manual` / `chat` / `workflow` / `project` / `a2a`), model id, tool trace, result, `WorkflowRunId` grouping, and the original `UserMessage` for rerun. Recent runs are grouped by run id. |
| **Sync** | Settings category `skills` (WebRTC) |
| **Examples** | Image, HA lights, stock, GitHub, calendar planning, research URL |

### Workflows (trigger layer above skills)

Thin custom YAML **`wizionic.workflow/v1`** (not a full CNCF Open Workflow engine): cron/manual triggers, preferred/fallback model, `execute_skill`, projection onto the **Workflows** calendar (`IsWorkflowCalendar` + `WorkflowId`).

| Piece | Detail |
|-------|--------|
| **Store** | `IWorkflowStore` (local preferences) |
| **Runtime** | `IWorkflowOrchestrator` → model resolve → `ISkillRunner` with `Source=workflow` |
| **UI** | Tools → **Workflows** tab (form editor + raw YAML); live run panel; **Recent workflow runs** grouped by run id; Calendar sidebar + schedule dialog |
| **Due runs** | Best-effort while the process is running: `WorkflowDueHost` (MAUI, all TFMs + Linux) ticks every ~1 min (`ProjectCalendarsAsync` + `ProcessDueAsync`); WASM uses `WorkflowDueBootstrap`. Also on Calendar open / Workflows refresh |
| **Calendar edit** | Workflow occurrences open a **schedule** dialog (start + repeat only), not the full event form |
| **Sync** | **Device-local only** — workflow definitions are **not** a WebRTC settings category; the Workflows calendar (`IsWorkflowCalendar`) and events with `WorkflowId` are **excluded** from calendar sync so the same schedule does not fire on every device |

### Orchestration: Workflows → Skills → Tools

```mermaid
flowchart TB
  subgraph triggers["Triggers (this device only)"]
    Cron["Cron / once schedule"]
    Manual["Run now · Workflows UI"]
    Tick["WorkflowDueHost (MAUI) / WorkflowDueBootstrap (WASM)<br/>~1 min while process running"]
    ChatSkill["Chat /skill-name"]
    RunDlg["Skills Run dialog"]
  end

  subgraph defs["Local definitions"]
    WF["IWorkflowStore<br/>wizionic.workflow/v1 YAML"]
    SK["ISkillStore<br/>SKILL.md"]
  end

  subgraph runtime["Runtime"]
    Orch["WorkflowOrchestrator<br/>preferred → fallback model"]
    Runner["ISkillRunner"]
    CCS["ChatCompletionService"]
    Router["CompositeRequestRouter<br/>Rules / AI / Hybrid"]
    Modules["IToolModule tools<br/>Native · Notes · Gallery · Calendar · …"]
    MCP["MCP + OAuth connectors"]
  end

  subgraph side["Side effects"]
    Cal["Workflows calendar projection<br/>IsWorkflowCalendar · WorkflowId"]
    Log["ISkillRunLogStore<br/>grouped by WorkflowRunId"]
  end

  Cron --> Tick
  Tick --> Orch
  Manual --> Orch
  WF --> Orch
  Orch -->|"execute_skill + model"| Runner
  ChatSkill --> Runner
  RunDlg --> Runner
  SK --> Runner
  Runner -->|"force modules from allowed-tools"| Modules
  Runner --> CCS
  CCS --> Router
  Router --> Modules
  Router --> MCP
  Orch --> Cal
  Runner --> Log
```

**Hierarchy (product UI):** Tools (built-in + installed) → Skills (procedures over tools) → Workflows (schedules that call one skill on **this** device) and Agents (one device runs a skill on **another** device). Skills **do** sync across devices; workflows **do not**. Agent receipts and the orchestrator checkbox do not sync either.

**Key files:** `App.Core/Skills/*`, `App.Core/Workflows/*`, `App.Shared/Services/Skills/*`, `App.Shared/Services/Workflows/*`, `SkillsPanel.razor`, `WorkflowsPanel.razor`, `WorkflowDueBootstrap.razor`, `App.Maui/Services/WorkflowDueHost.cs`

### Agents (orchestrator and workers)

One signed-in install can ask another install of the **same account** to run a skill. This is not note sync, not the AI-server data channel, and not the workflow scheduler. The worker owns the run: its model, browser, Home Assistant, MCP tokens, and the canonical log stay on that machine. The orchestrator stores a read-only receipt.

| Piece | Detail |
|-------|--------|
| **Roles** | Every online install can be a worker. At most one online device holds the orchestrator lease. `DevicePresenceService.UpdateAgentCard` refuses a second claim and clears the flag when a holder has no connections. The checkbox preference is `app-fleet-orchestrator` (`"1"` / `"0"`). A denied claim writes `"0"` so the device does not keep trying to take the lease. |
| **Card** | Presence on `SyncDeviceInfo`: enabled skills as `AgentSkillCard` `{id, name, description}` only (cap 40; name 80; description 180; id 64). No skill body, tokens, or tool secrets. `AgentProtocol` is `1.0`. |
| **Hub** | `SyncHub.UpdateAgentCard(deviceId, skillsJson, claimOrchestrator, releaseOrchestrator)` returns whether the claim was accepted, then broadcasts `DevicesUpdated`. The hub does not decrypt or interpret task bodies. An older hub without this method surfaces as **Could not publish this device.** |
| **Wire** | [A2A](https://a2a-protocol.org/latest/specification/) objects, not a second vocabulary. Frames are SignalR `SendToDevice` with type `a2a` (`A2AChannel`). Envelope `{ taskId, seq, method, cipher }`. `cipher` is AES-256-GCM with the per-user key (the same key as local content). Methods: `send`, `step`, `status`, `feedback`, `feedback-saved`, `cancel`. Missing key → do not send plaintext. |
| **Run** | Orchestrator `StartSkillAsync` refuses self. Worker runs `ISkillRunner` with `SkillRunSource.A2A` (`"a2a"`). States: `submitted` → `working` → `completed` / `failed` / `canceled`. One step update per trace step, then a final result. |
| **Delivery** | No per-event ack (that would stall the skill on every tool). SignalR send is the delivery boundary. Worker heartbeat about every 20s. No `submitted` within ~15s → receipt `failed` (“did not accept”). Silence of ~45s while `working` sets `Behind` and does **not** fail the task. The worker log remains the record. |
| **Receipts** | Local preference `app-agent-receipts-v1`, cap 40. Not EF, not WebRTC, not `ISkillRunLogStore`. **Remove receipt** does not delete the worker log. |
| **Feedback** | **Worked** / **Failed** (+ note) is a later frame on the same task. The worker stores it on the step (`SetFeedbackAsync`). The next run of that skill, including chat `/skill-name`, gets a capped **Prior outcomes** block (`SkillPriorOutcomes`: 8 notes, 2 per tool). `SKILL.md` is not rewritten. |
| **UI** | Tools → **Agents** (`?tab=fleet`, `FleetPanel.razor`). `FleetBootstrap` in `AppLayout` calls `AgentFleetService.Attach` and returns immediately for `NullSyncService` (the host does not join the fleet). Help topic `agents`. |
| **Not in this cut** | `GET /.well-known/agent-card.json`, inbound `POST /a2a`, a workflow that starts a remote task, waking an orchestrator that has quit, and non-Wizionic agents. |

```mermaid
flowchart LR
  subgraph orch["Orchestrator device"]
    UI["Tools → Agents"]
    Receipt["Receipts<br/>app-agent-receipts-v1"]
  end

  subgraph hub["Home Server"]
    Presence["UpdateAgentCard<br/>skill names + lease"]
    Route["SendToDevice type a2a<br/>routes cipher, does not store it"]
  end

  subgraph worker["Worker device"]
    Run["SkillRunner source a2a"]
    Log["Skill run log + step feedback"]
    Tools["That device's tools<br/>HA · browser · local models"]
  end

  UI -->|"claim lease + card"| Presence
  UI -->|"send / cancel / feedback"| Route
  Route --> Run
  Run --> Tools
  Run --> Log
  Run -->|"step + status"| Route
  Route --> Receipt
  Log -->|"prior outcomes on the next run"| Run
```

**Key files:** `App.Core/Agents/A2AMessages.cs`, `App.Core/Sync/AgentSkillCard.cs`, `App.Shared/Services/Agents/AgentFleetService.cs`, `FleetPanel.razor`, `FleetBootstrap.razor`, `SkillStepList.razor`, `SkillPriorOutcomes.cs`, `Apis/SyncHub.cs` (`UpdateAgentCard`), `Services/DevicePresenceService.cs`, `WasmSyncService.cs`, `MauiSyncService.cs`

### Windows desktop agent (tray)

On Windows MAUI, **closing the window is not process exit** when close-to-tray is on (default). `AppWindow.Closing` is cancelled, the window is hidden, and a `Shell_NotifyIcon` tray icon remains. The process keeps DI, BlazorWebView, SignalR, SIPSorcery WebRTC, and `WorkflowDueHost`.

| Gesture | Result |
|---------|--------|
| Taskbar X / Alt+F4 (close-to-tray on) | Last window hides to tray; extra windows close only. Sync + workflows keep running |
| Second Start-menu launch | One process: restore if tray-hidden, otherwise **new window** (notes vs browser side by side). Tray show and second launch also run the desktop update check (same prompt as startup). |
| Tray **New window** / Settings | Extra MAUI window in this process (not a second `Wizionic.exe`) |
| Tray **Quit** / Settings **Quit Wizionic** | `PrepareForProcessExit` (NIM_DELETE, stop due host) then process exit — sync and workflows stop |
| Close-to-tray off | X on the last window exits the process |

The **Home Server** Windows Service is a separate process. It can stay up after Quit (auth, SignalR signaling, AI proxy) but it does **not** run workflows, hold encrypted chat/note bodies, or accept WebRTC DataChannel payloads. Other devices can sync with this PC only while the MAUI process is alive (including tray-resident).

Workflows stay **device-local** (not moved to the homeserver, not synced). Due ticks: `WorkflowDueHost` on MAUI (all TFMs + Linux GirCore); `WorkflowDueBootstrap` on WASM. Sleep is best-effort: `PowerModeChanged` / `OnResume` fire an immediate `ProcessDueAsync`, but cron `IsDue` still matches the **current** minute only (`once` triggers still catch up).

Optional **Start with Windows** writes HKCU Run to the Velopack root stub. `--start-minimized` is only on that Run command. Single-instance mutex prevents two SQLite writers; extra views are extra **windows**, not extra processes. Velopack restart while hidden writes `tray-restore.flag` so the new process returns to the tray.

**Key files:** `App.Maui/Platforms/Windows/WindowsDesktopHost.cs`, `WindowsTrayIcon.cs`, `WindowsSingleInstance.cs`, `WindowsStartupRegistration.cs`, `App.Maui/Services/WorkflowDueHost.cs`, `TrayRestoreFlag.cs`

### Windows packaging (Velopack vs Store)

Two Windows outputs from `App.Maui` (`net10.0-windows10.0.19041.0`, `win-x64`):

| Output | How | Updates | Data |
|--------|-----|---------|------|
| Unpackaged + Velopack `Wizionic-win-Setup.exe` | `scripts/pack-windows.ps1` (`WindowsPackageType=None`) | GitHub Releases via Velopack | `%LocalAppData%\Wizionic\userdata` (stable; not PublisherDisplayName / Identity Name) |
| Store MSIX | `scripts/pack-windows-msix.ps1` (`STORE_BUILD=true` → `WindowsPackageType=MSIX`) | Microsoft Store only | packaged LocalState (`FileSystem.AppDataDirectory`) |

Store identity (must match Partner Center): Name `Wizionic.Wizionic`, Publisher `CN=B7638B36-393C-411D-91A5-DCF5DAB35944`, PFN `Wizionic.Wizionic_zh0qtcvkbjsn2`. Unsigned; Store re-signs. CI job `build-windows-msix` uploads artifact `wizionic-store-msix` and must not attach to the GitHub Release. `STORE_BUILD` skips `VelopackApp` hooks; `IUpdateService.UpdatesManagedByStore` also treats a packaged `Package.Current` install as Store-managed.

Home Server / Lemonade / Ollama still install **outside** the package (ProgramData / their own installers) and talk to localhost.

**Key files:** `App.Maui/Platforms/Windows/Package.appxmanifest`, `WindowsPackageInfo.cs`, `scripts/pack-windows-msix.ps1`, `.github/workflows/release.yml`

### Linux desktop agent (tray)

On Linux GirCore (Adwaita + WebKit), close-to-tray matches Windows when a **StatusNotifier** watcher is on the session bus (`org.kde.StatusNotifierWatcher`). KDE Plasma and Linux Mint Cinnamon (`xapp-sn-watcher`) provide that. HeaderBar / WM close is cancelled (`OnCloseRequest` returns true), the window is `SetVisible(false)`, and `Gio.Application.Hold()` keeps the process alive so DI, WebKit, SignalR, SIPSorcery, and `WorkflowDueHost` continue.

| Gesture | Result |
|---------|--------|
| HeaderBar close (close-to-tray on **and** watcher present) | Last window hides; extra windows close only. Tray Show / Quit; sync + workflows keep running |
| Second launcher activate | One process: restore if tray-hidden, otherwise **new window** (Blazor-only extras; native WebKit overlays stay on the first window). Tray show and second launch also run the desktop update check (same prompt as startup). |
| Tray **Quit** / Settings **Quit Wizionic** | `Release()`, unexport SNI, stop due host, `Application.Quit()` |
| No StatusNotifier watcher (stock GNOME without AppIndicator) | Close still quits; log `[Tray] no StatusNotifier watcher` |
| Second launcher click | Same Gio app (`com.wizionic.app`); existing window is presented (never a second DI graph) |

Optional **Start with session** writes `~/.config/autostart/com.wizionic.app.desktop` (not `wizionic-homeserver.desktop`). `--start-minimized` is only on that Exec line. AppImage autostart uses `$APPIMAGE`, never the fuse mount. Velopack restart while hidden uses the same `tray-restore.flag`.

**Key files:** `App.Maui/Platforms/Linux/LinuxDesktopHost.cs`, `LinuxTrayIcon.cs`, `LinuxAutostartRegistration.cs`, `App.Maui/Platforms/Linux/Program.cs`

---

## Tools page, MCP registry & OAuth connectors

**UI:** `ToolsPage.razor` (`/tools`) — tabs **Tools → Skills → Workflows → Agents** (hierarchy). Agents is the orchestrator panel above; it does not install tools.

1. **Built-in** — compact chips for always-on app tools (web search, notes, gallery, calendar, …); no install/toggle UI yet.
2. **Installed** — OAuth connectors with tokens + enabled MCP (and custom MCP URLs).
3. **Discover** — two-column cards: uninstalled OAuth catalog rows + remote-capable MCP from the official registry. Search is **server-side** (not a client filter of 20 rows). Card body opens details; only **Install** / **Connect** performs the action.

### Official MCP registry (discovery only)

| Piece | Detail |
|-------|--------|
| Upstream | `https://registry.modelcontextprotocol.io` (`/v0.1/servers`, fallback `/v0`) |
| Host proxy | `GET /api/tools/mcp-registry?q=&limit=` in `WasmApiEndpoints` (CORS-safe for WASM) |
| Default browse | ~20 **remote-capable** servers (`streamable-http` / `sse` / `http` only — no stdio packages for browser/WASM) |
| Search | Upstream `search=` across the full registry; still filtered to remotes |
| Card fields | Title, description, publisher (namespace / GitHub), icon URL (registry `icons[]`, GitHub avatar, or favicon) |
| Persistence | **None** for browse/search. On install: enable flag + optional token + **URL snapshot** in KeyStore (custom-connector path) so tools work offline from the top-20 list |

### OAuth OpenAPI connectors (host broker)

| Piece | Detail |
|-------|--------|
| **Catalog** | SQLite `Connectors` table → `GET /api/connectors/catalog` (DB-only; empty table ⇒ no OAuth tiles) |
| **App credentials** | SQLite `OAuthProviders` (`ClientId` / protected secret) or env fallbacks |
| **Flow** | Host OAuth broker (`OAuthEndpoints`) + PKCE/session handoff; user tokens land in **client KeyStore** only |
| **MAUI** | Authenticated, no-redirect start handoff through `MauiOAuthInterceptor` → provider URL in the in-app browser / URI launcher; `IAppNavigation` returns to Tools after connect |
| **Proxy** | `ConnectorProxyEndpoints` + `OpenApiConnectorToolSource` — curated OpenAPI tools executed with the stored access token |
| **Sync** | Installed connector config + tokens travel in settings category **Tools** (encrypted local storage → WebRTC) |

**Key files:** `ToolsPage.razor`, `WasmApiEndpoints` (mcp-registry), `Apis/OAuthEndpoints.cs`, `ConnectorCatalogEndpoints.cs`, `ConnectorProxyEndpoints.cs`, `OpenApiConnectorToolSource`, `McpToolSource`, `Data/Connector.cs`, `Data/OAuthProvider.cs`

---

## Home Assistant (MAUI)

Wizionic can agentically control a local Home Assistant instance from the **Windows/Linux desktop app**. Configuration lives at `/home-assistant` (`HomeAssistantPage.razor`). Chat and Voice mode drive devices once a long-lived access token and base URL are saved. WASM uses `NullSmartHomeService` (no LAN control); the website does not host this page.

The HA page is a **companion** (status + area-grouped device toggles + embed), not a long form. How-to lives in Help (`desktop-browser-ha.md`; glyphs `home-assistant`, `home-assistant-token`, `home-assistant-devices`).

### Configuration & storage

| Setting | Stored in | Purpose |
|---------|-----------|---------|
| Base URL | `IKeyStore.HomeAssistantBaseUrl` | e.g. `http://192.168.4.23:8123` |
| Long-lived token | `IKeyStore.HomeAssistantToken` | Bearer token from HA Profile → Security (Help `?` on the field) |
| Device summary cache | `IKeyStore.HomeAssistantDeviceSummary` | Cleartext catalog (domains + **areas**) refreshed on save/test/tool success and while the HA page is open |
| Assistant name (wake word) | `IKeyStore.AssistantName` / `UserProfileSettings.AssistantName` + key `wasm-assistant-name` | Settings → Voice. Default display `Wiz-Ionic` (legacy `Home` is still treated as a default). `HomeAssistantAssistantName` is an alias. **Not** owned by the HA blob. |

Credentials are normalized by `HomeAssistantCredentials` (Core) and persisted in `HomeAssistantConfig` (SQLite / localStorage). Do not migrate HA’s old default `"Home"` (or the current `"Wiz-Ionic"` default) over a saved wake word. Profile sync carries the name; HA sync carries URL/token only.

The page calls `TestConnectionAsync`, `GetInstanceInfoAsync` (`GET /api/config` — location name, version), `GetDeviceRowsAsync` (entities + areas), and `BuildDeviceCatalogAsync`. Lights/switches/covers/locks can be toggled on the page via `CallService`. **Disconnect** clears URL/token on this device.

### Core contracts

| Interface / type | Location | Role |
|------------------|----------|------|
| `ISmartHomeService` | `App.Core/SmartHome/` | Test, CallService, GetEntityState, ListEntities, BuildDeviceCatalog, ListServices, ProcessConversation, ListLights, **GetInstanceInfo**, **GetDeviceRows** |
| `HaInstanceInfo` / `HaDeviceRow` / `HaAreaInfo` | `App.Core/SmartHome/HaModels.cs` | Status strip + area-grouped UI rows |
| `HomeAssistantCredentials` | `App.Core/SmartHome/` | URL/token normalization |
| `HomeAssistantConfig` | `App.Core/Storage/` | URL/token (+ legacy `AssistantName` field, not source of truth) |

### MAUI implementation

`HomeAssistantService` (MAUI) is a direct LAN `HttpClient` — calls never go through the Wizionic server or browser DevTools. `Authorization: Bearer {token}`. Proxy is disabled (`UseProxy = false`) to avoid LAN hangs.

| Endpoint | Use |
|----------|-----|
| `GET /api/` | Connection test |
| `GET /api/config` | Location name, version, time zone (status strip) |
| `GET /api/states` | Entity discovery + catalog |
| `GET /api/states/{entity_id}` | Single entity state |
| `GET /api/services` | List services (optional domain filter) |
| `POST /api/services/{domain}/{service}` | Control any device |
| `POST /api/template` | Areas via Jinja `areas()` / `area_name()` / `area_entities()` (degrade if templates off) |
| `POST /api/conversation/process` | Secondary Assist natural-language path |

**Home Assistant transport: REST for writes, WebSocket for state.** `HomeAssistantWebSocket` keeps one `ClientWebSocket` open per base URL + token: `auth_required` → `auth` → `auth_ok`, then `subscribe_events` on `state_changed` and `get_states` to seed a cache. After auth it also reads the four registries — `config/area_registry/list`, `config/floor_registry/list`, `config/device_registry/list`, `config/entity_registry/list` — and keeps a `HaRegistrySnapshot` (areas, floors, area→floor, devices, entities with aliases). `HomeAssistantService.ApplyRegistryInfo` overlays that on the REST entity list: authoritative area (entity area, else device area), registry display name, aliases, device name, and floor name folded into search text; `BuildDeviceCatalogAsync` lists floors with `floor_id` and marks entities on multi-entity devices with `device_id` so `CallService` can target a room, floor, or whole device. Older HA versions without a floor registry simply skip that call. `HomeAssistantService.FetchStatesJsonAsync` reads the state cache (`GetStatesJsonAsync`) and falls back to `GET /api/states` whenever the socket is down, seeding the cache from the REST body. A service call invalidates the cache and waits for the entity's next `state_changed` (`WaitForStateAsync`) before falling back to polling. The socket reconnects after 5 s and is recreated if the token or URL changes; `HomeAssistantService` disposes it. No work happened in MAUI code before this — the platform service was already the only place with HTTP. The socket is warmed on chat open (`ChatPage.OnInitializedAsync`, background, only when configured and `homeassistant` is not disabled; WASM gets `NullSmartHomeService` and a no-op) and on the Home Assistant page, so the first command after launch does not race the handshake.

**Control strategy:** Wizionic’s selected model is the agent. REST tools (`ListEntities` → convenience tools / `CallService`) are the primary path. Area names are folded into entity search text so “kitchen lights” resolves without websocket.

**Intent matching is data-driven.** `ContextualRequestRouter` matches device intent against the household's own cached catalog (`IKeyStore.HomeAssistantDeviceSummary`): a control verb plus a friendly-name token or area name is enough. "Turn on the espresso machine" routes because the home has an Espresso Machine, not because the word is in a list. The hardcoded vocabulary remains as a fallback for houses without a cached catalog, and editing language (clip, timeline, mute, volume) still wins when it appears.

**When the model skips tools** (common with small VL models):

1. First completion with HA tools available
2. Tool-required retry **only if the model produced no text** (a reply that exists is never replaced)
3. **Structured REST fallback** (`HomeAssistantFallback`) — volume/media/light **and** climate setpoints / cover open-close, using catalog match + session entities (`LastMediaPlayerEntity` / `LastLightEntity` / `LastClimateEntity` / `LastCoverEntity`), also only when there is no text
4. **Clean Assist fallback** — `POST /api/conversation/process` (friendly names only), only when there is no text
5. One neutral sentence (`"I couldn't complete that request…"`) if the reply is still empty — never an HA-specific blame message, and never in place of an answer

**A model answer is never overwritten by this path.** A misrouted turn (for example a video-editing question that matched the word "mute") can still answer correctly, and losing that answer is worse than an action that did not happen. The trace records `ℹ️ Home Assistant tools were not used — keeping the model's answer` instead.

After a successful HA tool call, the device catalog is refreshed in the background.

### How chat triggers Home Assistant

```
User message (typed or Voice mode)
        │
        ▼
CompositeRequestRouter (Rules / AI / Hybrid)
        ├── HomeAssistant module available (IsConfigured and enabled in Tools)?
        ├── Wake word (IKeyStore.AssistantName)?
        │       OR Rules-mode 15 min HA session?
        │       OR targeted follow-up with an active HA session ("turn it off", "make it brighter")?
        │       OR MessageSuggestsHomeAssistant (lights, play music, AVR, Denon, climate, covers, …)?
        └── Yes → TargetModule = HomeAssistant
        │
        ▼
ChatCompletionService
        ├── Tools = HomeAssistant + Native (+ MCP when the route includes them)
        ├── System prompt: locked core + BuildHomeAssistantPrompt() (catalog + session; high-risk actions ask/refuse)
        ├── Model function-invocation
        └── On success → IRoutingSessionStore + catalog refresh
```

**Wake word:** `ContextualRequestRouter.ContainsWakeWord` — whole word for single-token names; substring for multi-word (`Hey Bro`).

**Chat follow-ups:** After a successful HA tool call, *"make it blue"* works for **15 minutes** in that conversation (`RoutingSession.SessionTtl`). AI/Hybrid also get a session line in the router prompt, and `MessageLooksLikeSmartHomeFollowUp` gives Rules/Hybrid a narrow deterministic follow-up route. Voice mode is separate: by default it still requires the wake word every spoken command.

**Confirmation:** `HomeAssistantService` formats changed states with domain attributes (`brightness`, `rgb_color`, `color_mode`, `volume`, `temperature`, `position`, `supported_color_modes`) and uses `last_updated` for attribute freshness. `ControlLight` sends `brightness_pct` (0–100), `brightness_step_pct` for relative "dim"/"brighten", vivid colors as `rgb_color`, white tones as `color_temp_kelvin` (RGB white lands on a warm white on bulbs such as LIFX), or `color_name` for known HA names. After a light change, `ConfirmLightChangeAsync` waits up to **4 s** for pushed `state_changed` events (the request must match in state, brightness within a small tolerance, and the requested RGB) — bulbs may report brightness and colour in separate events — then reads the state once, and only then retries once with `transition: 0` (up to 3 s more). The trace says which transport confirmed it (`[ws] confirmation via state_changed push` / `[rest] …`). A relative step (`brightness_step_pct`) is confirmed only by a pushed change or a fresh read whose state differs from the pre-command text. The socket is started on first state use (waiting for an event starts a background connect if idle). If HA returns no changed states, `CallServiceAsync` fetches/awaits the entity state once and appends `Confirmed state:`. `GetEntityState` returns that compact state, not raw JSON, and includes select options and number min/max/step. `ChatCompletionService` also injects recent persisted tool activity into the system context so follow-ups can use prior facts without replaying raw tool-call protocol messages.

**Disabled tools:** `BuiltinToolGate` removes a disabled HA module from the active set. The chat system prompt also names user-disabled tools so the model says “turned off in Tools → Built-in” instead of guessing that access is broken.

**Enforcement:** If the model claims it changed a device without tools, the reply is kept. Retry, structured control, and Assist recovery run only when the model produced no text, so an answer is never replaced.

### Agent tools (function names exposed to the model)

| Tool | Purpose | Example user intent |
|------|---------|---------------------|
| `ListEntities` | Discover by domain and/or search (includes **area** names); hides unavailable unless `includeUnavailable` | “what media players do you see?” / kitchen |
| `ControlLight` | On/off, **brightness_pct 0–100**, **stepPct** (relative `brightness_step_pct`), color name/hex, or `colorTempKelvin` for white tones | "turn off the kitchen light" / "dim it a bit" |
| `ControlMediaPlayer` | play/pause/stop/on/off/volume 0–100%/select_source | “play music on the Denon” |
| `ControlClimate` | set_temperature / set_hvac_mode / on / off | “set the thermostat to 70” |
| `ControlCover` | open / close / stop / set_position | “close the garage” |
| `ActivateScene` | `scene.turn_on` | “activate movie time” |
| `RunScript` | `script.turn_on` | “run good night” |
| `GetEntityState` | Read any entity, with domain attributes (brightness/color modes, media sources, climate modes, `select` options, `number` min/max/step) | “is the garage open?” / “what theme options does the ceiling have?” |
| `ListServices` | Services a domain exposes; with a domain, each service's field names in parentheses (`select_option(option)`) | "what can the fan do?" — then `CallService` |
| `CallService` | Generic `domain.service` + JSON `service_data` object (or JSON string); `area_id`/`floor_id`/`device_id` targeting; `returnResponse` for data services; refuses maintenance domains (`homeassistant.*`, `shell_command`, `hassio`, `recorder`, `backup`) | Anything without a convenience tool |
| `ProcessConversation` | HA Assist NLU — secondary + auto-fallback | Area phrases |

**Controllable domains** are derived from `GET /api/services` (any domain exposing at least one service), unioned with a fallback list, so new integrations (`automation`, `counter`, `timer`, `select`, `todo`, …) appear without a code change. The set is cached for ten minutes.

**Safety gates:** `HomeAssistantSafety` (App.Core) gates the genuinely destructive or hard-to-undo actions at the tool layer, not just in the prompt. `RiskFor` classifies `lock.lock/unlock/open`, `alarm_control_panel.alarm_*`/`trigger`, and `cover` open/close/toggle/set_position **only when the cover is a garage** (entity id contains "garage" or cached `device_class == garage`); `IsExtremeClimate` flags `climate.set_temperature` outside 5–35 °C or 41–95 °F (unknown unit is never gated). `UserAuthorized` allows the call only when the user's own message asked for it — lock/unlock/secure words, alarm/arm/disarm words, "garage", a temperature word or the exact requested number — or is a short affirmative after the model offered. `ControlCover`, `ControlClimate`, and `CallService` return `GateMessage` otherwise ("needs the user's explicit request… ask them to confirm"); the restart-button gate above is the same pattern. Deliberately narrow: ordinary commands (lights, media, blinds, thermostats at normal levels) never reach the gate.

**Offline devices:** `GET /api/states` marks disconnected devices `unavailable`. `ListEntities` hides those by default and sorts them last when included, so a household with a dead duplicate (`media_player.denon_avr_x1700h_2`) does not get the wrong entity. `CallService` appends an explicit note when the confirmed state is `unavailable`.

**Out of scope (later):** HA websocket live bus, camera snapshots → Gallery, history/logbook, notify.

**Key files:** `HomeAssistantPage.razor`, `HomeAssistantService.cs`, `HomeAssistantToolModule.cs`, `HomeAssistantFallback.cs`, `HaModels.cs`, `ContextualRequestRouter.cs`, `AiRequestRouter.cs`, `ChatCompletionService.cs` (`BuildHomeAssistantPrompt`, `RecordHomeAssistantSessionIfNeeded`), Settings → Voice, `docs/user/desktop-browser-ha.md`

---

## Embedded Browser (desktop)

The chat page can show a split view: chat on the left, embedded browser on the right. Toggle via the globe icon in `AppTopBar.razor` (`IBrowserPanelState`). When open, the model can navigate, read page text, click elements, and fill form fields agentically. Available on **Windows MAUI** and **Linux desktop**; WASM uses null browser services.

Only the active tab is loaded in the WebView. Background tabs are lightweight `BrowserTabSession` placeholders holding URL, title, favicon, per-tab history/scroll state, and page metadata until activated again; this suspends background playback and limits WebView memory use.

### WebView architecture (hybrid shell + native overlay)

Wizionic uses a **two-layer** pattern on every desktop host:

1. **Blazor shell** — renders all Razor UI (chat, toolbar, browser chrome).
2. **Native WebView overlays** — two platform WebViews sit on top of placeholder `<div>` hosts in the Blazor DOM, positioned from JS bounds.

| Platform | Blazor host | Overlay WebViews | Engine |
|----------|-------------|------------------|--------|
| **Windows** | MAUI `BlazorWebView` in `MainPage.xaml` | MAUI `WebView` → **WebView2** | Chromium/Edge |
| **Linux** | `WebKit.BlazorWebView.GirCore` in Adwaita window | GirCore `WebKit.WebView` in `Gtk.Overlay` | **WebKitGTK 6** |

On **Windows**, `BrowserWebViewPlatformService` configures `CoreWebView2` for new-window behavior, download prompts, and clear-on-exit. On **Linux**, see [Linux Desktop](#linux-desktop-maui-project-net100). This is **not** an in-DOM `<iframe>` — native views are overlaid at pixel coordinates reported from JavaScript.

```
MainPage.xaml (AbsoluteLayout)
├── BlazorWebView          ← chat + EmbeddedBrowser.razor chrome (HTML/CSS)
├── browserWebView         ← native WebView2, main browsing area
└── browserSideWebView     ← native WebView2, side-panel apps / bookmarks web view

EmbeddedBrowser.razor
├── #browser-content-host      ← empty div; bounds sent to MAUI
└── #browser-side-content-host ← empty div for side panel web content

browserInterop.js (ResizeObserver)
        │ getBoundingClientRect()
        ▼
BrowserOverlayService.ReportMainBounds / ReportSideBounds
        │ AbsoluteLayout.SetLayoutBounds(native WebView)
        ▼
Native WebView visible at correct position under Blazor toolbar
```

`BrowserOverlayService` implements `IBrowserOverlaySync`: it shows/hides overlays and caches bounds when dialogs (bookmark modal, PWA install) cover the web content area.

### Core contracts

| Interface | Location | Role |
|-----------|----------|------|
| `IBrowserAgentService` | `App.Core/Browser/` | Navigation, history, `EvaluateScriptAsync`, page text/HTML |
| `IBrowserContext` | `App.Core/Browser/` | Agent tool bridge (`NavigateAsync`, `GetPageContentAsync`, `ClickElementAsync`, `FillFieldAsync`) |
| `IBrowserStore` | `App.Core/Browser/` | Bookmarks, history, settings (SQLite on MAUI) |
| `IBrowserSidebarStore` | `App.Core/Browser/` | Pinned apps / vertical toolbar entries |
| `IBrowserPanelState` | `App.Core/UI/` | Browser panel open/closed, chat column width |
| `IBrowserSidePanelState` | `App.Core/UI/` | Side panel content (bookmarks, settings, web app) |
| `IBrowserOverlaySync` | `App.Core/Browser/` | Native overlay bounds + visibility |
| `IBrowserSideAgentService` | `App.Core/Browser/` | Side-panel WebView navigation |
| `IPwaDetector` | `App.Core/Browser/` | PWA manifest detection for install/pin |

### Platform implementations

| Service | Windows MAUI | Linux desktop | Role |
|---------|--------------|---------------|------|
| Main browser agent | `MauiBrowserAgentService` | `LinuxBrowserAgentService` | Navigation, history, `EvaluateScriptAsync` |
| Side browser agent | `MauiSideBrowserService` | `LinuxSideBrowserService` | Side-panel WebView |
| Overlay positioning | `BrowserOverlayService` | `LinuxBrowserOverlayService` | Bounds + visibility for native views |
| Host / layout | `MainPage.xaml` AbsoluteLayout | `LinuxBrowserHost` (`Gtk.Overlay`) | Places Blazor + two WebViews |
| Platform hooks | `BrowserWebViewPlatformService` (WebView2) | (WebKit settings in host) | Engine-specific config |
| Context / tools | `MauiBrowserContext`, `BrowserAgentToolModule` | same (shared) | Agent tool bridge |
| Persistence | `SqliteBrowserStore` / `SqliteBrowserSidebarStore` | same | Bookmarks, history, pinned PWAs |
| PWA detect | `MauiPwaDetector` | same (uses agent JS eval) | Manifest discovery |

**Windows wiring** (`MainPage.xaml.cs`): `agent.AttachWebView(browserWebView)`, `overlay.Initialize(...)`, `platform.Attach(browserWebView)`.

**Linux wiring** (`Platforms/Linux/Program.cs` + `LinuxBrowserHost`): Adwaita window content is `LinuxBrowserHost.BuildRoot(blazorWebView)`; main/side `WebKit.WebView`s attach to `LinuxBrowserAgentService` / `LinuxSideBrowserService`.

### JS interop (`browserInterop.js`)

JS is used for **layout and drag UX**, not for loading web pages:

| JS function | Called from | Purpose |
|-------------|-------------|---------|
| `appBrowser.startBoundsObserver` | `EmbeddedBrowser.razor` | `ResizeObserver` → `[JSInvokable] OnBrowserMainOverlayBounds` / `OnBrowserSideOverlayBounds` |
| `appBrowser.reportBoundsNow` | Overlay refresh | Force bounds recalc after dialogs close |
| `appBrowser.startSplitterDrag` | Chat/browser split | Resize chat column |
| `appBrowser.startSidePanelSplitterDrag` | Side panel split | Resize bookmarks/web side column |
| `appBrowser.startBookmarkBarDrag` / `startSidebarDrag` / `startVtoolbarDrag` | Bookmark & PWA toolbar | Reorder via drag-drop |
| `appBrowser.getWrapperWidth` / `getPanelAnchor` | Layout helpers | Split width, context menu positioning |

Agentic page interaction uses native JS eval in C#: Windows `WebView.EvaluateJavaScriptAsync` (`MauiBrowserAgentService`); Linux `WebView.EvaluateJavascriptAsync` (`LinuxBrowserAgentService`).

### How chat triggers browser control

Unlike Home Assistant, **no wake word** is required. When `IBrowserPanelState.IsOpen` and `BrowserAgentToolModule.IsAvailable`:

1. `ContextualRequestRouter` routes to `TargetModule = "BrowserAgent"`.
2. `ChatCompletionService` appends `BuildBrowserPrompt()` with current URL and page title.
3. Tool set = BrowserAgent tools + Native tools.
4. Chat placeholder changes to *"Ask about this page, or say 'navigate to…'"*.

### Agent tools (what users can ask)

| Tool | What it does | Example user requests |
|------|--------------|----------------------|
| `navigate_to` | Open a URL in the main embedded browser | "Go to wikipedia.org", "navigate to github.com" |
| `get_page_content` | Return visible text of the current page (scripts/styles stripped) | "Summarize this page", "What's on this page?", "Extract the prices" |
| `click_element` | `document.querySelector(selector).click()` | "Click the Sign in button", "Press #submit" |
| `fill_field` | Set input value + dispatch input/change events | "Fill the search box with 'cats'", "Enter my email in #email" |

The model chooses CSS selectors; complex multi-step flows combine `get_page_content` → `click_element` / `fill_field` → `navigate_to`. Native tools (`search_web`, `summarize_url`) remain available alongside browser tools.

### Browser UI features (non-agentic)

`EmbeddedBrowser.razor` provides a full mini-browser chrome:

- Toolbar: back/forward/refresh, URL bar with history suggestions, bookmarks menu, external open, settings
- Bookmarks bar + folders (stored in `IBrowserStore`)
- Side panel: bookmark manager, browser settings (search engine, homepage, clear data on exit)
- **Vertical toolbar (PWA bar):** pinned sites and installed PWAs (`IBrowserSidebarStore`)

### PWA vertical toolbar

The right-hand `browser-vtoolbar` lists pinned apps from `SidebarStore`. `MauiPwaDetector` watches navigation and detects `<link rel="manifest">` via in-page JS + HTML parse + HTTP guesses. When a manifest is found, the **+** button offers **Install app** (PWA metadata: name, icons, `start_url`, `display`, theme colors) or **Pin page only**. PWAs open in the side panel or main browser per `OpenTarget` (configurable via context menu). Drag-reorder uses `appBrowser.startVtoolbarDrag`.

**URL resolution:** Manifest members (`start_url`, icon `src`) resolve via `PwaManifestHelper.ResolveUrl`. On Linux/.NET, root-relative paths like `"/"` must **not** be passed to `Uri.TryCreate(..., UriKind.Absolute)` alone — that yields `file:///` and the browser normalizer turns them into a Brave search. Resolution always uses the manifest/page base URL; non-http(s) start URLs are refused at pin/open time. Broken pins from earlier builds are healed on load when a valid icon origin exists (`HealPinnedApp`).

**Key files:** `EmbeddedBrowser.razor`, `ChatPage.razor`, `browserInterop.js`, `MainPage.xaml` (Windows), `LinuxBrowserHost.cs` (Linux), `MauiBrowserAgentService.cs` / `LinuxBrowserAgentService.cs`, `BrowserAgentToolModule.cs`, `MauiPwaDetector.cs`, `PwaManifestHelper.cs`, `ContextualRequestRouter.cs`

---

## Linux Desktop (`App.Maui` / `net10.0`)

Linux is a **first-class desktop target** in the same `App.Maui` project, but it does **not** use the MAUI window stack (`UseMaui` is off for `net10.0`). The shell is a native **GTK4 / libadwaita** app hosting Blazor and browser overlays via **GirCore** bindings and **WebKitGTK**.

### Why not full MAUI on Linux?

| Constraint | Consequence |
|------------|-------------|
| .NET MAUI workload does not ship a supported Linux desktop TFM the way Windows/iOS/Android do | Target framework is plain **`net10.0`** with `#define LINUX_DESKTOP` |
| `UseMaui` / SingleProject / `MainPage.xaml` are disabled for that TFM | No MAUI `Application` / `BlazorWebView` (Maui package) |
| Embedded browser still needs a real WebView | Host **WebKitGTK 6** directly; Blazor UI via `WebKit.BlazorWebView.GirCore` |

Shared UI (`App.Shared`), Core contracts, SQLite stores, SIPSorcery sync, Home Assistant, and BrowserAgent tools are the same as Windows; only the **window host** and **WebView implementation** differ.

### Target frameworks (host OS)

Defined in `App.Maui.csproj` as one default desktop `TargetFramework` per host OS so plain `dotnet run` works without `--framework`:

| Host OS | Default TFM (plain `dotnet run`) | Other targets |
|---------|----------------------------------|---------------|
| **Linux** | `net10.0` (GirCore desktop) | choose with `-f` when the workload is installed (for example `-f net10.0-android`) |
| **Windows** | `net10.0-windows10.0.19041.0` | choose with `-f` (`net10.0-android`, `net10.0-ios`, …) |
| **macOS** | `net10.0-maccatalyst` | choose with `-f` (`net10.0-ios`, …) |

The pack scripts still pin the desktop TFM through `-p:WizionicPackTarget=windows|linux`.

Linux-only sources: `Platforms/Linux/**`, `Services/Linux/**`. Windows/mobile platforms and `MainPage`/`App` XAML are **removed from compile** when `TargetFramework == net10.0`.

### NuGet packages (Linux TFM)

| Package | Version (as of writing) | Role |
|---------|-------------------------|------|
| **`WebKit.BlazorWebView.GirCore`** | `10.0.0-rc.1` | Blazor Hybrid host on WebKitGTK — `BlazorWebView`, DI registration, GLib dispatcher |
| **`GirCore.WebKit-6.0`** | `0.7.0-preview.2` | C# bindings for WebKitGTK 6 (`WebKit.WebView`, JS eval, load events) |
| **`GirCore.Adw-1`** | `0.7.0-preview.2` | libadwaita (`Adw.Application`, `ApplicationWindow`, `HeaderBar`, `ToolbarView`) |
| **`GirCore.Gtk-4.0`** | `0.7.0-preview.2` | GTK4 widgets (`Gtk.Overlay`, layout, window chrome) |
| **`Microsoft.AspNetCore.Components.WebView`** | `10.0.0` | Shared Blazor WebView abstractions (not the MAUI package) |
| **`Microsoft.Maui.Controls`** | `$(MauiVersion)` e.g. 10.0.80 | Still referenced for shared types / assets; **not** the window host |
| **`Microsoft.Data.Sqlite`**, SignalR client, **SIPSorcery**, **Velopack**, config/logging packages | various | Same as other Maui TFMs |

**Not used on Linux:** `Microsoft.AspNetCore.Components.WebView.Maui` (Windows/mobile only).

**Native system deps (distro packages):** GTK 4, libadwaita-1, WebKitGTK 6 (`libwebkitgtk-6.0`), and transitive GLib/GObject stack. GirCore is P/Invoke over those shared libraries — they must be installed on the machine.

### Process / UI tree

```
Platforms/Linux/Program.cs  (Main)
        │
        ├── Adw.Module / Gtk.Module / WebKit.Module.Initialize()
        ├── Adw.Application.New("com.wizionic.app")
        │       └── RunWithSynchronizationContext(args)   ← GLib main loop + SyncContext
        │
        └── OnActivate
                ├── Adw.ApplicationWindow (title "Wizionic", min/max/close)
                │     └── Adw.ToolbarView
                │           ├── Adw.HeaderBar  (decoration layout :minimize,maximize,close)
                │           └── LinuxBrowserHost.BuildRoot(BlazorWebView)
                │                 └── Gtk.Overlay
                │                       ├── BlazorWebView (WebKit)  ← Shared Routes / chat UI
                │                       ├── WebKit.WebView          ← main embedded browser
                │                       └── WebKit.WebView          ← side-panel browser
                ├── MauiProgram.CreateLinuxServiceProvider()
                └── LinuxDesktopIcon.Apply(window)  ← dock icon + .desktop entry
```

**Important:** `RunWithSynchronizationContext` is required so Blazor/`IDispatcher` and GirCore callbacks share the GLib main loop. Objects that outlive the activate handler are **GC-pinned** (`GCHandle` + `LifetimeRoots`) to avoid AsyncReadyCallback / GObject lifetime crashes.

### DI (`MauiProgram.CreateLinuxServiceProvider`)

Registers the same Wizionic services as Windows (SQLite stores, sync, HA, tools, themes), then:

1. `services.AddBlazorWebView(new BlazorWebViewOptions { RootComponent = typeof(Routes), HostPath = "wwwroot/index.html" })`
2. Linux browser stack: `LinuxBrowserHost`, `LinuxBrowserAgentService`, `LinuxSideBrowserService`, `LinuxBrowserOverlayService` as the `IBrowser*` implementations

`wwwroot/**` is copied to the output directory (GirCore serves the host page from disk next to the executable).

### Browser overlays (Linux-specific layout)

`LinuxBrowserHost` places the two WebKit views in a `Gtk.Overlay` over the Blazor surface. Bounds come from the same `browserInterop.js` observers as Windows (`IBrowserOverlaySync` → `LinuxBrowserOverlayService`). Layout uses **clamp + margins** so the side WebView stays in the bookmarks/app column and does not cover the chat sidebar.

`IBrowserAgentService.IsAvailable` is true only when the browser panel is open **and** a WebView is attached — same gate as Windows for BrowserAgent tools.

### Desktop integration (dock / launch bar)

`MauiIcon` does not apply without the MAUI window stack. `LinuxDesktopIcon` on startup:

1. Copies the full-res mascot (`app-appicon.png` from `Resources/AppIcon/app.png`) into `~/.local/share/icons/hicolor/*/apps/com.wizionic.app.png`
2. Writes `~/.local/share/applications/com.wizionic.app.desktop` (`Name=Wizionic`, `Icon=com.wizionic.app`, `Exec=` apphost path)
3. Sets `Gtk.Window.SetDefaultIconName` / `SetIconName` and optionally `Gdk.Toplevel.SetIconList`

GApplication id: **`com.wizionic.app`** (D-Bus / GTK require reverse-DNS). Velopack **packId** is **`Wizionic`** so artifacts are `Wizionic.AppImage` / `Wizionic-*.nupkg` (display name **Wizionic**). Local data: typically `~/.local/share/Wizionic/`.

### Build & run

```bash
# From the repo root (Linux or Windows; defaults to the host OS desktop TFM)
dotnet run --project App.Maui

# Or from inside App.Maui/
dotnet run

# Or run the Linux apphost after building:
./App.Maui/bin/Debug/net10.0/Wizionic
```

### Key Linux files

| Path | Role |
|------|------|
| `Platforms/Linux/Program.cs` | Entry point, Adwaita window, BlazorWebView, GC pins |
| `MauiProgram.cs` (`CreateLinuxServiceProvider`, `LINUX_DESKTOP` branches) | DI |
| `Services/Linux/LinuxBrowserHost.cs` | Gtk.Overlay + main/side WebKit views |
| `Services/Linux/LinuxBrowserAgentService.cs` | Main browser agent (LoadUri, EvaluateJavascript, history) |
| `Services/Linux/LinuxSideBrowserService.cs` | Side-panel WebView |
| `Services/Linux/LinuxBrowserOverlayService.cs` | Bounds / visibility from Blazor JS |
| `Services/Linux/LinuxDesktopIcon.cs` | Icon theme + .desktop + window icon |
| `App.Maui.csproj` | Default desktop TFM per OS, GirCore packages, Linux compile filters |

---

## Themes & MAUI UI customization

Color themes are shared across WASM and MAUI via `ThemeService` + `ThemeBootstrap.razor`:

| Piece | Location | Role |
|-------|----------|------|
| `ThemeService` | `App.Shared/Services/ThemeService.cs` | Theme catalog, including Light, Dark, and Slate |
| `ThemeInterop` | `ThemeInterop.cs` → `themeInterop.js` | `localStorage` persistence, `data-theme` on `<html>`, OS scheme listener |
| Settings UI | `SettingsPage.razor` | Theme dropdown |

**Settings layout:** `SettingsPage.razor` is a two-column layout with a left category rail (Appearance, Voice, You, Chat & AI, Device, Advanced, and About; Device and About are desktop-only). Only the selected category is visible; the rail becomes a horizontal strip below 720px. The content stays centered at 860px. Chat & AI shows Model profiles first, then Reply length, Tool routing, Web search, Help answers, and Custom instructions.

**MAUI-only:** Settings also exposes **navigation bar position** (`INavLayoutState` / `NavLayoutService`) — top bar vs left vertical icon rail.

**Auto-hide nav** (all shells): `autoHide` nav pref (right-click the nav bar, or Settings → Appearance). `navLayoutInterop.js` slides the bar off-screen, reclaims its space via `--app-nav-height`/`--app-nav-width`, and reveals it as an overlay on edge hover, keyboard focus, or a touch handle pill.

**Sidebar chrome** (all shells): `sidebarInterop.js` owns a drag-resizable sidebar width (`--sidebar-width`, persisted per user, 180–420px, double-click resets), and hides the workspace sidebar once the content beside it would drop below ~520px (sidebar width + 520; ~770px with the default sidebar). The automatic hide is transient and never replaces the saved expanded/collapsed choice; widening restores that choice. On desktop (`AppEnvironment.IsMauiDesktop`), navigating to Chat, Notes, or Projects never overrides the saved sidebar state; mobile keeps panel-driven open/close behavior. `scrollbarInterop.js` marks active scrollers so the thin trackless scrollbars reveal on hover or during touch scrolls.

**Desktop asset cache:** MAUI Windows persists WebView2 under `%LOCALAPPDATA%\Wizionic\userdata\WebView2`, so unversioned shared JS/CSS can survive an in-place update. `MauiShell` deletes the WebView2 HTTP/code cache once per app version/build **before any WebView starts** (cookies, local storage, and IndexedDB stay intact), so the first navigation loads the new sidebar/theme scripts without a reload.

**Project content width:** `ProjectsPage.razor.css` centers the Chat toolbar and every project tab section at 840px (`--project-content-max`) so Files, Skills, Workflows, Search, and Instructions do not stretch across an ultra-wide window. `ProjectStore` remains device/sync-agnostic for sidebar order, which is stored in per-user `localStorage`; Creations album order uses `IGalleryStore.ReorderAlbumsAsync`.

CSS variables live in `App.Shared/wwwroot/css/app.css` (theme blocks keyed by `data-theme`).
Chat, Notes, and Projects share sidebar styles and opt into a continuous workspace canvas in Light, Dark, and Slate.

---

## Cross-Device Sync (SignalR + WebRTC)

Sync requires **email login** on both devices. The server **never** stores or relays chat/note/gallery/calendar payloads—only auth, presence, and small WebRTC signaling messages.

### How SignalR and WebRTC work together

Two planes, one product story:

| Plane | Transport | Role |
|-------|-----------|------|
| **Control / presence** | SignalR hub `/sync-hub` | Who is online, rename, AI-server pick, **WebRTC offer / answer / ICE only** |
| **Data** | WebRTC DataChannel (P2P) | Encrypted item payloads (chat, notes, gallery, calendar, settings, …) |

```mermaid
flowchart TB
  subgraph deviceA["1 — Device A"]
    direction TB
    AUI["Sync UI / stores"] --> ASvc["WasmSyncService / MauiSyncService"]
    ASvc --> ACoord["WebRtcSyncCoordinator"]
  end

  subgraph server["2 — Wizionic Home Server"]
    direction TB
    Hub["SignalR SyncHub — /sync-hub"]
    Pres["DevicePresenceService — in-memory"]
    Hub --- Pres
  end

  subgraph deviceB["3 — Device B"]
    direction TB
    BCoord["WebRtcSyncCoordinator"] --> BSvc["WasmSyncService / MauiSyncService"]
    BSvc --> BStore["IndexedDB / SQLite — encrypted at rest"]
  end

  %% Vertical stack order (presence + signaling via hub)
  ACoord -->|"presence · RegisterDevice"| Hub
  Hub -->|"DevicesUpdated"| BCoord
  ACoord <-->|"SDP offer / answer / ICE only"| Hub
  Hub <-->|"forward signaling"| BCoord

  %% P2P data path — skips the server entirely
  ACoord ==>|"DataChannel P2P: encrypted JSON<br/>never touches SyncHub"| BCoord

  style Hub fill:#334155,stroke:#94a3b8,color:#f8fafc
  style Pres fill:#334155,stroke:#94a3b8,color:#f8fafc
```

**Rule of thumb:** if it is SDP, ICE, or “device X is online,” it may touch SignalR. If it is a notebook body, chat message, image, or calendar event, it must stay on the **DataChannel** between the two clients.

A Windows MAUI process in the **system tray** stays a live WebRTC peer. Full **Quit** drops presence; the Home Server cannot stand in for DataChannel sync. See [Windows desktop agent (tray)](#windows-desktop-agent-tray).

### Sequence: connect peers, then sync one item

Example uses a **note**; chats, gallery images, calendar events, and settings blobs use the same pattern with different message types (`sync-data`, `note-sync-data`, `calendar-event-sync-data`, `settings-sync-data`, …).

```mermaid
sequenceDiagram
    autonumber
    participant A as Device A sender
    participant H as SignalR SyncHub
    participant B as Device B receiver

    Note over A,B: Both logged in and registered on /sync-hub

    rect rgb(40, 50, 65)
        Note over A,H,B: Signaling only (server may see these)
        A->>H: WebRTC offer
        H->>B: Forward offer
        B->>H: WebRTC answer
        H->>A: Forward answer
        A->>H: ICE candidates
        H->>B: Forward ICE
        B->>H: ICE candidates
        H->>A: Forward ICE
    end

    Note over A,B: Peer connection + DataChannel open (P2P)

    rect rgb(35, 55, 45)
        Note over A,B: Data never goes through SyncHub
        A->>B: manifest offer fingerprints
        B->>A: manifest response needed item ids
        A->>B: note-sync-data encrypted payload
        B->>B: Decrypt merge save local store
        B->>A: note-sync-ack
    end
```

### Phase 1 — Presence (SignalR)
1. Authenticated client connects to `/sync-hub` (`SyncHub`, `[Authorize]`).
2. Client calls `RegisterDevice(deviceId, deviceName)`; server tracks connections in `DevicePresenceService` (in-memory).
3. Hub broadcasts `DevicesUpdated` to the user's group `user:{userId}`. Each device may include an agent card (enabled skill id, name, and description) and whether it holds the orchestrator lease. See [Agents](#agents-orchestrator-and-workers).
4. **`SyncPresencePage.razor`** (`/sync`) — online devices, rename, AI-server selection, per-kind auto-sync toggles (chats, notes, gallery, calendar, settings, …).

### Phase 2 — Data sync (WebRTC DataChannel)
1. Initiator (`WasmSyncService` / `MauiSyncService` + `WebRtcSyncCoordinator`) opens a WebRTC peer connection; **offer/answer/ICE** via SignalR. Only the lexicographically smaller device id creates the offer (the other answers or sends `webrtc-need-offer`).
2. WASM: JS `RTCPeerConnection` helpers; MAUI: SIPSorcery WebRTC. Incoming DataChannels are often already open before `onopen` is wired — both WASM (`readyState === 'open'`) and MAUI (`IsOpened`) treat that as open and send any pending outbound item. The first inbound DataChannel message also starts a waiting outbound send so the answerer does not sit on `active: manifest` for 90s.
3. **Manifest exchange** first: both sides send fingerprints (`SyncFingerprint`); only changed items transfer. Matching fingerprints are enough — `LastUpdated` clock skew does not re-send gallery images. Peer-online auto-sync includes chats, notes, gallery, **calendar**, and bookmarks/apps when those toggles are on. Calendar event LWW is `ModifiedUtc`/`DeletedAt`, not `StartUtc`.
4. Encrypted content never touches the central server—JSON over the DataChannel (chunked for large blobs).
5. Receiver decrypts with the shared per-user key and writes to local stores; UI refreshes via store change events marshaled onto the UI thread (MAUI DataChannel callbacks are thread-pool). Handshake (ICE) and ack timers are separate; the ack window starts after the payload is sent. A live channel is not closed on handshake timeout.

### Sync item kinds (`SyncItemKind`)

| Kind | Payload | Notes |
|------|---------|--------|
| `Conversation` | Encrypted chat | Password-protect flag syncs; bodies remain client-encrypted |
| `Note` | Notebook + entries | Entry-level merge (`NoteSyncMerger`) |
| `Album` | Gallery album meta | Title, protection, image id set — **no** image bytes |
| `AlbumImage` | Single gallery image | Create/update/delete; size-sensitive |
| `Calendar` | Calendar meta | Name, color, visibility |
| `CalendarEvent` | Single event | Create/update/delete |
| `Settings` | Settings category blob | See categories below; login server URL is **never** synced |
| `Bookmark` / `BookmarkFolder` / `SidebarApp` | Browser chrome (MAUI) | Desktop browser store |

### Settings sync categories (`SettingsSyncCategory`)

Exported/applied by `SettingsSyncStore` over WebRTC (`SyncItemKind.Settings`):

| Category id | Contents |
|-------------|----------|
| `local-ai` | Ollama URL, models, tool-routing mode/model |
| `lemonade` | Lemonade URL, key, model capabilities (incl. Omni components) |
| `cloud-providers` | User API keys (encrypted at rest on each device) |
| `model-profiles` | Named chat/image/speech stacks |
| `home-assistant` | HA URL + token (desktop). Wake word is **not** in this blob. |
| `profile` | About-you fields **and** assistant name / voice follow-up flag |
| `tools` | Enabled MCP, MCP tokens, custom MCP URLs, OAuth connector installs/tokens (auto-sync toggle on Sync page) |
| `skills` | User SKILL.md library (markdown + enabled flags); auto-sync toggle on Sync page |
| `system-prompt` | Additive custom instructions (locked core is not synced) |
| `memories` | Legacy migration only. User memory entries now sync as `mem:` project records under the **Memories** toggle; new auto/manual memories are never placed in the settings blob. |
| `appearance` | Theme + nav layout preferences |

After local saves, `SettingsSyncHooks.AfterLocalSaveAsync` touches category timestamps so peers pick up deltas.

**Destructive-apply guards:** `SettingsSyncStore` never lets a peer erase real local state. Equal-timestamp/different-data keeps the local blob unless the local category is still a default. Lemonade/Ollama URL, API key, model catalogs, and media defaults are **server-scoped**: applied only when the effective server URL matches (non-localhost) or the URL is adopted; localhost is device-local. Empty incoming key/model/default lists never clear local values; model lists merge by name (an adopted different server replaces the old catalog). Model profiles merge by id, preserving local-only profiles and local slots when the incoming slot is blank. Export/apply use `IKeyStore.EnsureLoadedAsync` so a settings exchange does not reset the key store or flash open pages.

### Note conflict handling
Notes are notebooks of entries (`ItemId`, `ModifiedAt`, HTML body). Incoming note payloads are **not** whole-notebook overwrites:

1. `NoteSyncMerger` unions local + remote entries by `ItemId`.
2. When the same entry exists on both sides, **last-write-wins** uses the newer of `ModifiedAt` / `DeletedAt` / `Timestamp`.
3. Local-only and remote-only entries are both kept; local display order comes from `NotePosition` (stripped from sync) via `OrderForDisplay` when loading and after merging, and remote-only entries are appended.
4. If the merge still differs from what the peer sent, auto-sync **pushes the merged notebook back** so peers converge.
5. Open editors fold the draft into memory and re-merge on `OnNotesChanged` so unsaved typing is not wiped by a remote apply.

Same-entry concurrent HTML edits can still lose one body (LWW by time). Per-entry paper metadata uses `NoteBackgroundChangedTicks` for deterministic last-write-wins resolution: a color-only change updates the revision without creating a text conflict, and `null` means the app theme. Gallery/calendar use their own accept/merge helpers (`GallerySyncMerger`, `CalendarSyncMerger`).

### AI relay (WebRTC)
A phone/tablet without Ollama can designate another online device as **AI server**. Chat completions for that client are sent over a dedicated DataChannel (`app-ai-proxy`) to the peer running local models (same P2P idea as item sync; still not stored on the hub).

### What syncs vs what stays local

| Syncs over WebRTC (settings or item kinds) | Stays device-local |
|--------------------------------------------|--------------------|
| Chats, notes, gallery, normal calendars | **Workflow** definitions (`IWorkflowStore`) |
| Settings: tools, skills, local-ai, … | **Workflows** calendar + events with `WorkflowId` |
| Browser bookmarks/apps (MAUI) | Login server URL (never a settings category) |
| — | **Agent receipts** and the orchestrator checkbox (local preferences). Skill **names** are presence, not a sync item. Run bodies are encrypted SignalR frames, not WebRTC. |
| — | **Backups**: a folder the user picks; never synced, never on the server. |

---

## Backup & Restore (desktop)

Device-local, open-format backup to a user-chosen folder. It never touches the central
server, the Home Server database, or the WebRTC sync hub. The encrypted local DB is
**not** copied: restore would be impossible after losing the per-user key, and the file
would not be readable by clicking it.

| Piece | Detail |
|-------|--------|
| **Contracts** | `App.Core/Backup/*` — `IBackupService`, `IBackupFileSystem`, `IBackupSectionHandler`, manifest/settings/status DTOs. `UnsupportedBackupService` satisfies browser/host DI. |
| **Sections** | `NotesBackupSection`, `CalendarBackupSection`, `ChatsBackupSection`, `CreationsBackupSection`, `ProjectsBackupSection`, `SkillsBackupSection`, `WorkflowsBackupSection`, `SettingsBackupSection` (safe, non-secret categories), `BrowserBackupSection` (folders, bookmarks, pinned sidebar apps). Handlers write only inside their section folder. |
| **Format** | Dated run folder with `README.html`, `FORMAT.md`, `manifest.json` (SHA-256 list), and per-section folders (`notes/`, `calendar/`, `chats/`, `creations/`, `projects/`, `skills/`, `workflows/`, `settings/`, `browser/`). Human layer is HTML; restore reads the section JSON/YAML. Images, audio, chat attachments, album media, and project records are separate files. |
| **Reuse** | Media blocks are content-hashed. On the same drive, an identical file from the newest previous run is hardlinked (or copied as a fallback) into the new run, so large Creations albums do not multiply per snapshot. Runs remain independently restorable. |
| **Safety** | Write to `.partial-*`, then rename; stale partial folders are cleaned up on the next run. Restore verifies file hashes. **Verify** re-hashes every manifest file. Retention deletes only folders with a valid Wizionic manifest. `IBackupFileSystem` rejects paths that escape the selected root. |
| **Schedule** | `BackupScheduler` is ticked by `WorkflowDueHost` (MAUI/Linux) and runs at most once per check. Missed daily/weekly runs catch up after launch. Runs are deterministic and do not call a model. |
| **Tool** | `BackupToolModule` (`Backup`): `backup_now`, `list_backups`, `backup_status`. Writes only to the configured root; restore/delete are never agent tools. Skills list `Backup` / `backup_now` in `allowed-tools`. |
| **Restore** | Merge (add missing, undelete), Replace (overwrite matching), or restore-as-copy. Notes use `INoteStore.RestoreNotebookAsync`; chats use `IConversationStore.RestoreConversationAsync`; both clear tombstones and stamp `LastUpdated` to now so sync propagates. Calendar and Creations use their normal upsert APIs. Projects replay raw `ProjectBlock` records; skills/workflows upsert their text definitions; settings apply the safe category blobs. Handlers support selected item ids for both export and restore. |
| **Archive** | Recent runs can be packaged into a portable `.zip`, or a password-encrypted `.wzb` using PBKDF2-SHA256 + chunked AES-GCM. Restore can open either; encrypted archives are extracted to a temporary folder and cleaned up afterward. |
| **UI** | Settings → **Backup** category (`BackupPage.razor`, `BackupRestoreDialog.razor`, `BackupItemPickerDialog.razor`, `BackupArchiveDialog.razor`), also reachable at `/backup` and from the empty Notes sidebar. Notes/Creations menus offer quick backups. Desktop only; the browser route explains that backup needs the native app. Recent runs show per-section sizes and offer Open / Restore / Verify / Archive / Delete. |
| **Security** | Plaintext by design. Password-protected notebooks and Creations albums are included by default with a visible warning. No account key, session, login-server URL, OAuth token, or provider key is written. |
| **Not in this cut** | OS-level scheduling, incremental file-level archives, WASM/mobile writes. |

**Key files:** `App.Core/Backup/*`, `App.Core/Storage/TransactionalNoteStore.cs` (`RestoreNotebookAsync`), `App.Shared/Services/Backup/*`, `App.Shared/Services/Tools/BackupToolModule.cs`, `App.Shared/Components/BackupPage.razor`, `App.Shared/Components/BackupRestoreDialog.razor`, `App.Maui/Services/Backup/MauiBackupFileSystem.cs`

---

## Setup wizard (MAUI onboarding)

Optional first-run (and re-run from Settings) wizard on **desktop MAUI** (`SetupWizard.razor`, `ISetupWizardHost`):

| Step | Install service | Default port / role |
|------|-----------------|---------------------|
| **Home Server** | `IHomeserverInstallService` | Login website + auth host on this PC. Windows runs it as the **WizionicHomeServer** Windows Service (Linux: systemd); there is no per-user fallback. This desktop app uses **`http://localhost:5150`**; the host listens on all interfaces (`http://*:5150`) so other devices use `{hostname}.local:5150` or the LAN IP. Separate SQLite DB. Install/start/update delete and recreate the service definition when it points at another root, wait for port 5150, then probe `/api/auth/setup-status` before reporting success; the setup wizard and Settings show Retry + log path instead of skipping the first account. The host logs startup/migration failures to `<root>/data/logs/host.log`. Settings can start/stop/uninstall (uninstall removes the service and login data). Stop/uninstall are blocked while signed in through this host. Dev `dotnet run` of the host project often uses **`http://localhost:5136`** (`launchSettings`) — point the app’s Login server URL at whichever is actually listening. |
| **Lemonade** | `ILemonadeInstallService` | Local multimodal AI (default **13305**) |
| **Ollama** | `IOllamaInstallService` | Local model runner (**11434**) |

Installs prefer OS services (Windows Service / systemd) when supported. Admin account creation is separate from the wizard. After install, Local AI / Login server settings are updated so the desktop client talks to localhost backends. On Windows, if Lemonade’s auto llama.cpp backend is CUDA and that package is not already installed, the wizard installs `llamacpp:vulkan` and sets `llamacpp.backend` to vulkan. ROCm, CPU-only, an already-installed CUDA package, and an explicit backend choice are left alone.

**Key files:** `SetupWizard.razor`, `App.Core/Homeserver/*`, `App.Core/Lemonade/ILemonadeInstallService`, `App.Core/Ollama/IOllamaInstallService`, platform install implementations under `App.Maui`.

---

## Server Database (SQLite)

| Table / entity | Purpose |
|----------------|---------|
| `Users` | Email, magic-link token, `LocalEncryptionKey` (protected) |
| `UserProviderKeys` | Leftover table; the app no longer saves provider API keys on the host |
| `DataProtectionKeys` | ASP.NET key ring for encrypting secrets at rest |
| `OAuthProviders` | App-level OAuth ClientId/secret (github, google, …) for the host broker |
| `Connectors` | Marketplace catalog for OAuth/OpenAPI tiles (name, icon, scopes, featured) |

**Not stored on the central server:** WASM/MAUI conversation history, note bodies, gallery bytes, calendar events, memory entries/vectors, user provider API keys, user OAuth access tokens, or WebRTC sync payloads. Those stay on devices (KeyStore / IndexedDB / SQLite).

A **Home Server** install uses its own DB path (not overwritten by desktop app updates).

---

## UI copy (keep the chrome short)

Settings and setup pages stay **clean and short**: labels, one-line leads, and `?` glyphs. How-to, caveats, and step lists belong in in-app Help (`docs/user/` + `App.Shared/wwwroot/help/`), not as paragraphs under every field.

When adding or changing a page:

- Prefer a `HelpGlyph` on the heading (and on any field that needs a procedure, e.g. Home Assistant’s long-lived token).
- Put the procedure in the matching article with an `{#anchor}` and a catalog topic (`toc: false` for subsections).
- Edit **both** `docs/user/` and `wwwroot/help/` (or copy the folder).
- Do not re-paste the help article into the Razor page. If the UI feels wordy, move the text to Help.

Interaction conventions (see also **UI** in `AGENTS.md`):

- Reuse the theme tokens and shared component classes in `App.Shared/wwwroot/css/app.css` (`project-*`, `cf-*`, `workflow-run-*`); avoid one-off styles.
- Hover actions use three-dot/icon buttons revealed for precise pointers, but stay visible and tappable on touch (`@media (hover: hover) and (pointer: fine)` + `@media (any-pointer: coarse)`). Never make an action hover-only.
- Do not use `position: sticky/fixed` for run or progress panels. Cap them (`max-height: min(45vh, 32rem)`), scroll their detail body, and keep tab/page content `flex: 1; min-height: 0; overflow: auto`.
- Use progressive disclosure (`<details>`, expand/collapse) for long run output.
- Icon buttons need `title` + `aria-label`; toggles need `aria-expanded`; progress/status needs `role="status"` or `aria-live`.
- Keep tap targets ≥ ~2rem, wrap toolbars, and check narrow widths and safe areas.

## Projects

`/projects` and the legacy `/documents` route host `ProjectsPage`. A project embeds the same `ChatPage` as ordinary chat. Project chat IDs encode membership (`project-chat:{projectGuid}:{chatGuid}`); source and output links in chat messages identify stable project files. Unfiled legacy documents stay in their existing store until moved. The page reopens the last project and chat from per-user `localStorage` (`app-projects-active`); when that key is missing or stale, it falls back to the most recently updated chat that belongs to a project.

| Surface | Behavior |
|---------|----------|
| **Chat** | Embedded `ChatPage`; project files, instructions, linked notes, and linked skills are retrieved as evidence. |
| **Files** | `ProjectStore` files (PDF, Markdown, text, HTML, Word, images, video, audio, GLB; 32 MB each) with preview, rename, attach, delete, media filters, and linked notes/Creations media. Each row shows when it was added or linked (`CreatedTicks`, with the document meta time as the legacy fallback). Generated media is linked from Creations automatically instead of copied; the project chat shows a chip for each `m:` link, and image chips carry the same `ChatImageActions` creation icons as chat images (resolved lazily from Creations when clicked), and selecting the chip opens the item in the resizeable right-side `ArtifactPreview` pane — icon-only Copy, Make 3D, Edit image, Generate video, Download, and Close controls with hover titles for images (the filename keeps its space), plus pencil/trash for the open project file or linked media, the orbit viewer for GLBs, players for audio/video. Linked-media rows also carry a trash button beside Unlink; both delete the item everywhere through `MediaDeleteService` after confirmation, while Unlink removes only this project's link. `ArtifactPreview` plays video/audio and renders GLB beside documents and images. A linked note opens in the side preview: every visible entry is editable there through the shared `NoteEntryEditor` (basic formatting only), and the preview divider drags to resize; width persists per user in `projectPreviewInterop.js`. Notes still open in `/notes` for AI editing, dictation, and version history. |
| **Skills** | Link skills with `ProjectSkillLink` (`project:s:`); `IProjectSkillRunService` runs one with project context. The run list contains linked skills only; cards show the last run and **Run** / **Unlink**. **Recent runs** can rerun with the stored message. |
| **Search** | `ProjectSearchService` + `ProjectRetrieval.SearchAsync` return file page hits, linked-note hits, and chat-message hits with snippets. |
| **Workflows** | Link device workflows (`project:w:`); run them from the project with the referenced skill and model. |
| **Instructions** | Project-level text included in every project turn. |

`ProjectStore` uses the authenticated IndexedDB/SQLite document backend. Project headers, workflow definitions, note links, Creations media links, chat links, skill links, file headers and 256 KiB binary parts have independently versioned `proj:` keys (`f`, `w`, `n`, `c`, `s`, `m`). Display names, sizes and revisions are metadata; bodies, files and derived indexes are encrypted. Removing an item replaces its value with a tombstone. Changing a filename updates the header, not the binary parts.

Project records use the WebRTC queue, peer acknowledgements and retry path alongside chat-history sync. The queue loads one binary part when it is ready to send. A receiving client persists each part before acknowledging it. Workflow definitions travel with the project; receiving a definition never installs a schedule. Chat rows use the same conversation pin/rename state as the main chat list, so pin order and titles sync with chat history; a chat's ⋮ menu also offers **Remove from project** for linked chats and **Delete chat**. Successful linked workflow and skill runs write a project chat transcript; text stays in the chat and only attachments/tool outputs become files automatically. **Save result** writes a Markdown summary on demand.

PDF.js 5.4.624 and its workers, fonts and character maps live in `App.Shared/wwwroot/vendor/pdfjs/` (upstream license included). `projects.js` renders pages and extracts text locally. `ProjectRetrieval` builds an encrypted, device-only passage index, using keyword retrieval and optional local embeddings. Only the selected project's retrieved excerpts and file inventory accompany a model request. Search indexes never enter the sync queue.

**Vendored UI assets.** Bootstrap Icons 1.11.3, Quill 2.0.3 and `quill-resize-image` 1.0.11 live in `App.Shared/wwwroot/vendor/` and are loaded locally by the host, standalone WASM, and desktop shells (no CDN). Do not add a cache-busting query string (`?v=`, `?hash`) to an asset URL: the Linux desktop shell serves files through a custom `app://` scheme, and its handler passes the query into the file lookup, which 404s. The HTTP shells strip it, so the break only shows on the desktop app — that is what hid every icon after the local Bootstrap Icons copy was added.

**Run panel:** `WorkflowRunPanel` is shared by Projects and Workflows. It is non-sticky, capped (`max-height: min(45vh, 32rem)`), scrolls its detail body, expands while running, and collapses when terminal. `WorkflowRunStateStore` holds live progress; `ISkillRunLogStore` is the persistent history, grouped by `WorkflowRunId` in **Recent workflow runs**.

## In-app Help and optional RAG

Help is **browse-first**. Articles ship inside the app (no model required to read them). Optional **Ask** retrieves a few chunks from those articles and answers with a user-chosen chat model. Chat history, notes, and `ARCHITECTURE.md` are never indexed.

### What ships

| Piece | Location |
|-------|----------|
| Source markdown | `docs/user/*.md` + `docs/user/catalog.json` |
| Runtime copy | `App.Shared/wwwroot/help/*` (embedded as `help.{file}` resources) |
| Catalog | `IHelpCatalog` / `HelpCatalogService` — no `NavigationManager` (safe as a host singleton) |

`ARCHITECTURE.md` is **not** a user help article. Edit both `docs/user` and `wwwroot/help` (or copy the folder) when articles change.

### UI

- **Full page** `/help` and `/help/{topicId}` (`HelpPage` + `HelpView`).
- **Modal** from `?` glyphs (`HelpGlyph` → `IHelpOverlay` → `HelpPanel`). WASM `AppLayout` is static SSR, so the modal is hosted in the page island (`HelpOverlayHost`); MAUI hosts `HelpPanel` in the layout.
- Contextual `?` topics can be subsection ids (`settings-system-prompt`) with `anchor` + `toc: false` in the catalog. After render, `appHelp.scrollToId` jumps to the heading.
- Native desktop WebViews (browser / HA) are suppressed while the modal is open (`IUrlEmbedOverlay.SetSuppressed`); layout bounds are not changed.

### Ask pipeline

```
question
  → IHelpCatalog keyword Search (always)
  → if embed index ready: vector top-k (desktop SQLite / WASM memory)
  → merge + dedupe, k ≈ 6 chunks
  → complete with a fixed help system prompt (no user prompt, no tools, no memories)
  → render markdown + citation chips that open the article + anchor
```

Browse and topic filter work with **no model**. Ask is hidden until **Help answer model** is set.

### Two models (do not mix)

| Setting (`IKeyStore`) | Role | Default |
|-----------------------|------|---------|
| `HelpAnswerModelId` | Chat-eligible catalog model that writes the answer | Off (browse only) |
| `HelpEmbedModelId` | Optional local Ollama/Lemonade **embeddings** model for the vector index | None (keyword retrieval still feeds Ask) |

Device-local only — **not** a settings-sync category (available models differ per machine). Changing the answer model does **not** rebuild the index. Changing the embed model or shipping new articles does.

UI: Help sidebar dropdown + **Settings → Help answers** (save + **Rebuild help index**).

### Index store

The index is a **cache**. Deleting it must never touch chats, notes, or auth.

| Target | Store |
|--------|--------|
| MAUI / Linux desktop | `{AppData}/help_rag.db` (`SqliteHelpIndex`) — chunk text + embedding blobs; cosine in process. Optionally `LoadExtension(vec0)` if `vec0.dll` / `vec0.so` sits next to the app. |
| WASM | `MemoryHelpIndex` (in-process; keyword-only if no embed model) |

Schema (desktop): `help_meta` (catalog hash, embed model, dimensions, built_at) + `help_chunks` (id, topic_id, title, anchor, text, embedding BLOB).

**Reindex** (`HelpAskService` + `HelpChunker`):

- Split articles on `h2`/`h3` (same `{#anchors}` as `?` jump).
- Stale when catalog hash, embed model id, or dimensions differ.
- Runs in the background after Help opens if stale **and** an embed model is set; Settings **Rebuild** is always explicit.
- Embed failures keep the previous index; browse is unaffected.

### Completions (why not ME.AI for Lemonade)

The OpenAI SDK used by `GetChatClientForModel` sends `max_completion_tokens` (Lemonade wants `max_tokens`) and **drops** `reasoning` / `reasoning_content` on deserialize. Qwen3.x thinking models then look empty.

For `ollama/*` and `lemonade/*`, Help Ask POSTs `/v1/chat/completions` itself (`HelpEmbeddingClient.CompleteAsync`): `max_tokens` 4096, `enable_thinking: false`, then parses `content`, `reasoning_content`, and `<think>` blocks. Cloud answer models still use `ChatModelCatalogService.GetChatClientForModel`.

A cloud answer model **does** send the question plus a few shipped excerpts to that provider. Local Lemonade/Ollama stay on-device.

`finish_reason: length` means the reply hit the token cap — raise `max_tokens` or pick a non-thinking / larger-context model. Poor answers on “what is a workflow” are usually **article coverage**, not retrieval (fix `docs/user/skills-workflows.md` later).

**Key files:** `App.Core/Help/*`, `App.Shared/Services/Help/*`, `App.Maui/Services/SqliteHelpIndex.cs`, `HelpView.razor`, `HelpPanel.razor`, `HelpOverlayHost.razor`, `SettingsPage.razor` (Help answers), `docs/user/` + `App.Shared/wwwroot/help/`

---

## Key Files Reference
 
 ### Host — startup & shell
 
 | File | Description |
 |------|-------------|
 | `Program.cs` | App builder: Blazor modes, SQLite, cookie auth, SignalR hub, forwarded headers, magic-link routes |
 | `Components/App.razor` | HTML shell for WASM; hosts global JS (IDB, crypto, WebRTC) |
 | `Components/Routes.razor` | Router + `AdditionalAssemblies` to find shared components |
 
 ### Authentication & APIs
 
 | File | Description |
 |------|-------------|
 | `Apis/WasmApiEndpoints.cs` | `/api/auth/*`, `/api/user/encryption-key`, `/api/keys`, `/api/tools/*` (incl. mcp-registry) |
 | `Apis/AiProxyEndpoints.cs` | `/api/proxy/providers`, `/api/proxy/chat` for CORS-restricted models |
 | `Apis/DataCollectionEndpoints.cs` | Authenticated `/api/data-collection/*` proxy to the separate feedback/trace collection service, including raw attachment uploads (host-held ingest token) |
 | `Apis/OAuthEndpoints.cs` | Host OAuth broker start/callback/session handoff |
 | `Apis/ConnectorCatalogEndpoints.cs` | Public connector marketplace catalog from SQLite |
 | `Apis/ConnectorProxyEndpoints.cs` | Authenticated OpenAPI tool proxy using user tokens |
 | `Services/MagicLinkService.cs` | Create/validate magic-link tokens |
 | `Data/AppDbContext.cs` | EF Core context for server DB |
 | `Data/OAuthProvider.cs` / `Data/Connector.cs` | OAuth app credentials + catalog rows |
 
 ### Sync & presence
 
 | File | Description |
 |------|-------------|
 | `Apis/SyncHub.cs` | SignalR hub: device registration, WebRTC signaling relay |
 | `Services/DevicePresenceService.cs` | In-memory online device registry per user |
 | `App.Core/Sync/WebRtcSyncCoordinator.cs` | Manifest/delta sync for chats, notes, gallery, calendar, settings |
 | `App.Shared/Services/SettingsSyncStore.cs` | Export/apply settings categories over WebRTC |
 
 ### Shared UI (`App.Shared`)
 
 | File | Route (approx) | Description |
 |------|---------------|-------------|
 | `Components/LoginPage.razor` | `/` | Landing, magic-link / password / 2FA sign-in (required), login server URL |
 | `Components/ChatPage.razor` | `/chat` | Main chat UI, sidebar, attachments, streaming, Lemonade image/STT/TTS, **Voice mode** (wake word), context compact, password-protect chats |
 | `Components/NotesPage.razor` | `/notes` | Notebooks, Quill entries, floating add button |
 | `Components/GalleryPage.razor` | `/gallery` | Creations: albums, grid, lightbox, video posters, password-protect, save-from-chat |
 | `Components/CalendarPage.razor` | `/calendar` | Multi-calendar Day/Week/Month/Year, ICS import/export |
 | `Components/SyncPresencePage.razor` | `/sync` | Device list, sync targets (incl. gallery/calendar/settings), AI server pick |
 | `Components/LocalAiPage.razor` | `/local-ai` | Ollama + Lemonade URLs, model discovery, shared model edit card, tool routing model |
 | `Components/CloudProvidersPage.razor` | `/cloud-providers` | Add OpenAI-compatible cloud providers (name, base URL, key); refresh models |
 | `Components/SettingsPage.razor` | `/settings` | Voice (wake word), profile, memories (auto-collect/use/sensitive toggles, add/pin/edit/delete, export/import), custom instructions (additive), help answer/embed models, preferences, setup wizard entry |
 | `Components/HelpPage.razor` | `/help` | Full-page help (browse + optional Ask) |
 | `Components/HelpView.razor` | (in `/help` + modal) | TOC, articles, Ask box, citations |
 | `Components/HelpPanel.razor` | (overlay) | Centered resizable help modal |
 | `Components/HelpOverlayHost.razor` | (WASM pages) | Hosts `HelpPanel` in the interactive page island |
 | `Components/ToolsPage.razor` | `/tools` | Tabs: Skills (SKILL.md) + Tools (OAuth catalog + MCP registry) |
 | `Components/SkillsPanel.razor` | (in `/tools`) | Create/upload/edit/run Agent Skills |
 | `Components/SetupWizard.razor` | (overlay) | MAUI: optional Home Server / Lemonade / Ollama install |
 | `Components/HomeAssistantPage.razor` | `/home-assistant` | HA URL, token (`?` → help), area-grouped devices (MAUI). Wake word lives in Settings → Voice. |
 | `Components/EmbeddedBrowser.razor` | (in `/chat` split) | Embedded browser chrome, PWA toolbar (MAUI) |
 | `Components/ThemeBootstrap.razor` | (layout) | Applies saved theme on load |
 | `Layout/AppLayout.razor` | - | Main cohesive layout for both WASM & MAUI |
 | `Layout/AppTopBar.razor` | - | Browser toggle, HA nav link (MAUI) |
 
 ### Shared Logic (`App.Shared`)
 
 | File | Description |
 |------|-------------|
 | `Services/ChatCompletionService.cs` | Core completion loop, streaming, tool routing, context trim, vision proxy |
 | `Services/ChatModelCatalogService.cs` | Manage available AI models (Ollama, Lemonade, proxied, user-keyed `cloud/{provider}/*`) |
 | `Services/Cloud/CloudImageService.cs` | OpenAI-compatible image generate / edit for user-keyed providers, plus CometAPI-native routes for FLUX 3.x (`/flux/v1/{model}` async submit + `/flux/v1/get_result` polling) and Gemini/Nano Banana (`/v1beta/models/{model}:generateContent`) via `CloudImageRoutes.cs` |
 | `Services/Cloud/CloudSpeechService.cs` | OpenAI audio + xAI `/tts` `/stt` adapters |
 | `Services/Lemonade/LemonadeImageService.cs` | Lemonade image generate / edit / upscale |
 | `Services/Speech/SpeechSynthesisService.cs` | Shared profile TTS resolver/synthesizer (Lemonade + cloud; Read aloud + tool) |
 | `Services/Speech/GeneratedAudioStore.cs` | Legacy/standalone physical save of generated audio to Creations → Audio with its real MIME type |
 | `Services/Lemonade/LemonadeSpeechService.cs` | Lemonade STT + TTS |
 | `Services/Lemonade/OmniMediaExtractor.cs` | Extract data-URI media from Omni replies |
 | `Services/Mcp/McpToolSource.cs` | Discover and cache MCP tools from enabled servers |
 | `Services/Connectors/OpenApiConnectorToolSource.cs` | Curated OpenAPI tools for installed OAuth connectors |
 | `Services/Tools/NativeToolModule.cs` | Host-proxied built-in tools (`search_web`, weather, etc.) |
 | `Services/Tools/NotesToolModule.cs` | Notebook AI tools |
 | `Services/Tools/GalleryToolModule.cs` | Gallery AI tools |
 | `Services/Tools/CalendarToolModule.cs` | Calendar AI tools |
 | `Services/Tools/LemonadeToolModule.cs` | Client-side Lemonade modality tools for ME.AI |
 | `Services/Tools/Lemonade3DToolModule.cs` | Native `lemonade_generate_3d` (latest chat image → GLB) |
 | `Services/Tools/LemonadeAudioToolModule.cs` | Native `lemonade_generate_music` / `lemonade_generate_sound_effect` (WAV) |
 | `Services/Tools/SpeechToolModule.cs` | Native `text_to_speech` voiceover tool (profile model + voice) |
 | `Services/Tools/GeneratedAudioPublisher.cs` | Shared chat artifact delivery for generated audio (virtual Creations → Audio; no physical auto-save) |
 | `Services/Tools/LemonadeVideoToolModule.cs` | Native `generate_video` (async Lemonade/cloud text/image → video; legacy `lemonade_generate_video` skill alias) |
 | `Services/Tools/CompositeToolProvider.cs` | Composes `IToolModule` + MCP + connectors |
 | `Services/Tools/CompositeRequestRouter.cs` | Rules / AI / Hybrid entry point |
 | `Services/Tools/ContextualRequestRouter.cs` | Keyword / wake-word / panel heuristics |
 | `Services/Tools/AiRequestRouter.cs` | Small-model module classifier (local: `CompleteRouterAsync` with thinking off) |
 | `Services/Tools/HomeAssistantFallback.cs` | Structured REST recovery when the chat model skips HA tools |
 | `Services/SettingsSyncStore.cs` | Settings category export/import for WebRTC |
 | `Services/Memory/MemoryStore.cs` | Encrypted independent `mem:` records + local-only vector caches via `ProjectStore` |
 | `Services/Memory/MemoryService.cs` | Memory CRUD, legacy migration, project scope options, local recall, export/import |
 | `Services/Memory/MemoryExtractionService.cs` | Opt-in post-reply JSON extraction with validation and dedupe (project override aware) |
 | `Services/Memory/MemoryConsolidationService.cs` | LLM duplicate/stale consolidation, opt-in automatic run, history-derived undo |
 | `Services/Memory/MemoryProjectPolicy.cs` | Reads `ProjectInfo.UseAccountMemory` for project scope decisions |
 | `Services/Memory/NullMemoryService.cs` | Host/SSR no-op `IMemoryService` / consolidation |
 | `Services/Help/HelpCatalogService.cs` | Embedded help catalog + markdown |
 | `Services/Help/HelpAskService.cs` | Keyword/vector retrieve + help completion |
 | `Services/Help/HelpChunker.cs` | Split articles on headings; catalog hash |
 | `Services/Help/HelpEmbeddingClient.cs` | Local embeddings + raw Lemonade/Ollama chat |
 | `Services/Help/MemoryHelpIndex.cs` | In-memory help index (WASM) |
 
 ### Business Contracts (`App.Core`)
 
 | File | Description |
 |------|-------------|
 | `Storage/IConversationStore.cs` | Chat history persistence + optional password-protect flag |
 | `Storage/INoteStore.cs` | Notes persistence + password-protect flag |
 | `Storage/IGalleryStore.cs` | Albums, thumbs, encrypted images, display URLs |
 | `Storage/ICalendarStore.cs` | Calendars + events |
 | `Storage/ICryptoService.cs` | Interface for AES-GCM encryption/decryption |
 | `Storage/IKeyStore.cs` | Settings, Ollama/Lemonade, API keys, MCP, OAuth installs, tool routing, help models, memory settings (legacy memory list for migration only) |
 | `Memory/MemoryModels.cs` | Memory entry/vector/settings, prompt refs, export/import/extraction/consolidation DTOs, `IMemoryStore`, `IMemoryService`, `IMemoryConsolidationService` |
 | `Memory/MemoryHelpers.cs` | Pure memory rules (secret/sensitive detection), ranking, prompt/export formatting, import/extraction/consolidation parsing and validation |
 | `Help/IHelpCatalog.cs` | Shipped help topics + markdown |
 | `Help/IHelpOverlay.cs` | In-app help modal open/close |
 | `Help/IHelpAskService.cs` | Optional Ask (retrieve + complete) |
 | `Help/IHelpIndex.cs` | Disposable local chunk/vector index |
 | `Chat/IChatCompletionService.cs` | Completion contract + `ChatCompletionStats` |
 | `Chat/ChatModelInfo.cs` | Catalog entry (tools, vision, context, Omni, image flags) |
 | `Tools/ToolRoutingMode.cs` | Rules / Ai / Hybrid |
 | `Lemonade/LemonadeModelCatalogResolver.cs` | Lemonade `/v1/models` → settings |
 | `Ollama/OllamaCapabilitiesResolver.cs` | Ollama show + OpenAI-compat fallback |
 | `Sync/ISyncService.cs` | Interface for cross-device synchronization |
 | `Sync/SyncItemKind.cs` | Conversation, Note, Album, Calendar, Settings, … |
 | `Sync/SettingsSyncCategory.cs` | Stable settings blob ids |
 | `Homeserver/IHomeserverInstallService.cs` | Desktop Home Server install |
 | `SmartHome/ISmartHomeService.cs` | Home Assistant REST client contract (incl. instance info + device rows) |
 | `SmartHome/HaModels.cs` | `HaInstanceInfo`, `HaDeviceRow`, `HaAreaInfo` |
 | `Browser/IBrowserAgentService.cs` | Embedded WebView navigation & script eval |
 | `Browser/IBrowserContext.cs` | Agent tool bridge for browser control |
 | `Tools/IRoutingSessionStore.cs` | Per-conversation HA follow-up session (15 min TTL) |
 | `UI/IAppNavigation.cs` | Cross-page navigation (e.g. OAuth return → Tools) |
 
 ### Client Implementations (WASM vs MAUI)
 
 | Feature | WASM Implementation (`App.Client`) | MAUI Implementation (`App.Maui`) |
 |---------|-------------------------------------------|------------------------------------------|
 | **Conversations** | `Services/WasmConversationStore.cs` (IndexedDB) | `Services/SqliteConversationStore.cs` (SQLite) |
 | **Notes** | `Services/WasmNoteStore.cs` (IndexedDB) | `Services/SqliteNoteStore.cs` (SQLite) |
 | **Gallery** | WASM gallery store (IndexedDB + JS encrypt/thumbs) | SQLite gallery store |
 | **Calendar** | WASM calendar store (IndexedDB) | SQLite calendar store |
 | **Encryption** | `Services/WasmCryptoService.cs` (WebCrypto JS) | `Services/MauiCryptoService.cs` (Native .NET) |
 | **Sync** | `Services/WasmSyncService.cs` | `Services/MauiSyncService.cs` (SIPSorcery) |
 | **Keys/Settings** | `Services/WasmKeyStore.cs` (localStorage) | `Services/SqliteKeyStore.cs` (SQLite) |
 | **Help index** | `MemoryHelpIndex` (in-process) | `SqliteHelpIndex` (`help_rag.db`, optional vec0) |
 | **Home Assistant** | `NullSmartHomeService` (no-op) | `Services/HomeAssistantService.cs` |
 | **OAuth / URI** | Browser navigation | `MauiUriLauncher`, `MauiOAuthInterceptor` |
 | **Embedded browser** | Null browser services (`NullBrowserAgentService`, etc.) | **Windows:** `MauiBrowserAgentService`, `BrowserOverlayService`, WebView2. **Linux:** `LinuxBrowserAgentService`, `LinuxBrowserHost`, WebKitGTK. Shared: `SqliteBrowserStore`, `MauiPwaDetector`. |


---

## Typical Agent Onboarding
 
 1. Read this doc and skim `wwwroot/ROADMAP.md` for direction (not current state).
 2. For **chat/AI** changes → `ChatPage.razor`, `ChatCompletionService` (Shared), `ChatModelCatalogService`.
 3. For **tool routing (Rules / AI / Hybrid)** → `CompositeRequestRouter`, `AiRequestRouter`, `ContextualRequestRouter`, `IKeyStore.ToolRoutingMode` / `ToolRoutingModelId`.
 4. For **Lemonade / speech (image / 3D / audio / video / STT / TTS / Omni)** → `LocalAiPage.razor`, `LemonadeImageService`, `Lemonade3DService`, `Lemonade3DCreationStore`, `LemonadeAudioService`, `GeneratedAudioStore`, `SpeechSynthesisService`, `LemonadeVideoService`, `LemonadeVideoCreationStore`, `LemonadeSpeechService`, `OmniMediaExtractor`, `AudioFileFormats`, `LemonadeToolModule`, `Lemonade3DToolModule`, `LemonadeAudioToolModule`, `SpeechToolModule`, `GeneratedAudioPublisher`, `LemonadeVideoToolModule`, `LemonadeModelCatalogResolver`.
 5. For **streaming / stats / context compact** → `ChatCompletionService`, `ChatCompletionStats`, `ChatPage.razor` context button.
 6. For **Notes** → `NotesPage.razor`, `INoteStore`, `NotesToolModule`, `NoteSyncMerger` / `INotesSyncBridge`.
 7. For **Gallery** → `GalleryPage.razor`, `IGalleryStore`, `GalleryToolModule`, `IConversationMediaBuffer`, gallery sync kinds.
 8. For **Calendar** → `CalendarPage.razor`, `ICalendarStore`, `CalendarToolModule`, `CalendarIcs`, calendar sync kinds.
 9. For **storage/privacy** → Core store interfaces + `App.Client` / `App.Maui` implementations (encryption + password-protect flags).
 10. For **vision proxy / model routing** → `SettingsPage.razor`, `ModelProfile.cs`, `ChatCompletionService`, `ChatPage.razor`.
 11. For **sync (content + settings)** → `ISyncService`, `WebRtcSyncCoordinator`, `SettingsSyncStore`, `SyncPresencePage.razor`, platform sync services.
 12. For **new API endpoints** → `WasmApiEndpoints.cs`, `AiProxyEndpoints.cs`, OAuth/connector APIs; register in host `Program.cs`.
 12b. For **opt-in feedback / tool-calling traces** → `App.Core/DataCollection/*`, `DataCollectionService.cs`, `FeedbackDialog.razor`, Settings → Privacy in `SettingsPage.razor`, host proxy `Apis/DataCollectionEndpoints.cs` + `DataCollectionOptions` (`DataCollection__IngestToken`), capture in `ChatCompletionService.cs`, Help `privacy-data.md` (`{#feedback}`).
 13. For **tools / MCP / OAuth connectors** → `ToolsPage.razor`, `McpToolSource`, `OpenApiConnectorToolSource`, `CompositeToolProvider`, OAuth broker endpoints, SQLite `Connectors` / `OAuthProviders`.
 13b. For **Agent Skills (SKILL.md)** → `App.Core/Skills/*`, `SkillRunner`, `SkillsPanel.razor`, `ISkillStore`, settings sync category `skills`.
 13c. For **Agents (orchestrator / worker)** → `AgentFleetService`, `A2AMessages`, `FleetPanel.razor`, `SyncHub.UpdateAgentCard`, `DevicePresenceService`, Help `docs/user/skills-workflows.md` (`{#agents}`). Not WebRTC note sync.
 14. For **setup wizard / Home Server / local installers** → `SetupWizard.razor`, `IHomeserverInstallService`, Lemonade/Ollama install services (MAUI).
 15. For **Home Assistant** → `ISmartHomeService`, `HaModels`, `HomeAssistantPage.razor`, `HomeAssistantToolModule`, `HomeAssistantFallback`, routers, `ChatCompletionService`, Settings → Voice (`IKeyStore.AssistantName`), Help `desktop-browser-ha.md`.
 15b. For **Voice mode** → `ChatPage.razor`, `chatInterop.js` (`appVoiceListenStart`), `UserProfileSettings.VoiceFollowUpWithoutWake`.
 16. For **embedded browser (Windows)** → `MainPage.xaml`, `MauiBrowserAgentService`, `BrowserOverlayService`, `BrowserAgentToolModule`, `EmbeddedBrowser.razor`, `browserInterop.js`.
 17. For **embedded browser / shell (Linux)** → `Platforms/Linux/Program.cs`, `Services/Linux/*`, `WebKit.BlazorWebView.GirCore`, `MauiProgram.CreateLinuxServiceProvider`, section [Linux Desktop](#linux-desktop-maui-project-net100).
 18. For **themes / MAUI chrome** → `ThemeService`, `themeInterop.js`, `SettingsPage.razor`, `NavLayoutService`.


---

*Last updated: November 2026 — ARCHITECTURE.md at repo root (not public wwwroot). Projects workspace: linked skills, project-scoped search, shared run panel, grouped run history. Agents: one orchestrator runs a skill on another device over encrypted A2A frames (SignalR), worker-owned logs and step feedback. HA companion page + areas + convenience tools; wake word on Profile/Voice (not HA blob); Voice mode; AI router thinking-off path; UI copy in Help.*
