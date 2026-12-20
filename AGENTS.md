# AGENTS.md — Wizionic

Single agent-instruction file for this repo. Architecture details live in [`ARCHITECTURE.md`](ARCHITECTURE.md).

## Commands

```bash
dotnet run --project App.csproj          # Run host (Blazor Server/WASM)
dotnet build App.sln                     # Build solution
dotnet test tests/Wizionic.Tests         # Unit tests for pure helpers (routing, colour, budgets)
dotnet ef migrations add <Name>                  # Add EF Core migration
dotnet ef database update                        # Apply pending migrations
dotnet publish App.Maui/ -f net10.0-windows10.0.19041.0 -r win-x64 --self-contained   # MAUI build
```

## Architecture (key facts)

Full write-up: [`ARCHITECTURE.md`](ARCHITECTURE.md) (repo root; not a public site page).

- **Three targets from one codebase**: Host (`App.csproj`), WASM (`App.Client/`), MAUI (`App.Maui/`)
- **Shared layers**: `App.Core/` (interfaces/DTOs, no platform code), `App.Shared/` (Razor components + shared services)
- **Local-first**: Chat history and note bodies are AES-256-GCM encrypted on the client. Only auth metadata/signaling touches the server. Never add server-side chat storage for WASM/MAUI targets.
- **Storage isolation**: Authenticated data uses `u-{userId}-` in IndexedDB/SQLite. Sign-in is required; there is no guest workspace.
- **AI routing**: Ollama → direct to localhost; hosted cloud models → proxied via `/api/proxy/chat` with server-side keys; user-keyed OpenAI-compatible providers (`cloud/{provider}/*`) called directly from the client.
- **Sync**: SignalR hub (`/sync-hub`) for presence + WebRTC signaling only (never data payloads). WebRTC DataChannel carries encrypted JSON. MAUI uses SIPSorcery; WASM uses native `RTCPeerConnection` via JS interop.
- **Workflows**: Device-local schedules (not synced); **Skills** + installed **Tools** do sync.

## Directory map

| Path | Role |
|------|------|
| `App.Core/` | Interfaces + DTOs (IConversationStore, ICryptoService, ISyncService, ProjectStore, SkillRunLog, WorkflowRunProgress) |
| `App.Shared/Components/` | Razor pages: Login, Chat, Notes, Sync, LocalAI, CloudProviders, Settings, Tools, Projects |
| `App.Shared/Services/` | ChatCompletionService, ChatModelCatalogService, McpToolSource, QuillInterop, Projects/*, Skills/*, Workflows/* |
| `App.Client/` | WASM impls: WasmConversationStore (IndexedDB), WasmCryptoService (WebCrypto) |
| `App.Maui/` | MAUI impls: SqliteConversationStore, MauiCryptoService, MauiSyncService, SqliteKeyStore |
| `Apis/` | WasmApiEndpoints.cs (auth/keys/tools), AiProxyEndpoints.cs (cloud model proxy) |
| `Data/` | EF Core context + entities, Migrations/ |

## Git (review before remote)

### During work — do not publish
- Commit locally only if the user asks. The default is to leave changes
  unstaged in the working tree so the user can review the diff and make small
  edits in Visual Studio / VS Code.
- **Never** `git push`, create a GitHub PR, or force-update a remote branch
  on your own initiative.
- Do not commit-and-push after each change or each successful build. Batching
  is the point; the user reviews once and publishes once.

### Publishing — only on explicit request
Trigger: the user says something like "looks good, make a PR", "open a PR",
or "this is ready to push".

On that request, in order:
1. `git status` and `git diff` — confirm exactly what is being published and
   flag anything that looks unintentional (stray debug logs, `.env`, build
   artifacts, unrelated edits).
2. Stage and commit. Group into logical commits if the change has clearly
   separate parts; otherwise one commit is fine.
   - Subject: imperative mood, under ~70 characters, lead with the verb
     (`Add`, `Fix`, `Update`, `Remove`). Plain English — no `feat:`/`fix:`
     prefixes in this repo.
   - Body: brief bullet points covering *what* changed and *why*.
3. Push the branch to `origin`.
4. Open the PR with `gh pr create`.

### PR content — required, never blank
- Fill `.github/pull_request_template.md` every time.
- **Title**: one line, imperative, specific, under ~70 characters. It becomes
  the squash commit subject on `main`, so treat it as permanent history.
- **What**: derived from the diff and commits. Use area headings when the
  change touches several parts of the app; long bullet walls are unreadable.
- **Why**: derived from the approved plan / conversation, *not* guessed from
  the diff. This is the part a diff cannot tell you. If the motivation is
  genuinely unclear, write "Why: author to confirm" rather than inventing it.
- **Testing**: state what was actually run. Never claim a test or manual check
  that was not performed. Leave blank if unknown.
- If the PR intentionally bundles unrelated changes, say so in **What** and
  explain it in **Why**, rather than presenting it as one coherent change.

### Merging — user's job
- Do **not** squash-merge, merge, or close the PR. The user reviews and
  squash-merges in the GitHub UI.
- Do **not** amend, rebase, or force-push a branch that has an open PR unless
  the user explicitly asks for that specific operation.
- After the PR is created, report the URL and stop. Delete the local branch
  only if the user asks.


## UI

Keep settings and setup **short**. Labels and a one-line lead are enough; procedures go in Help (`docs/user/` and the copy in `App.Shared/wwwroot/help/`). Wire a `HelpGlyph` on new headings (and on fields that need steps, like Home Assistant's long-lived token). Do not duplicate help articles as Razor paragraphs. See **UI copy** in [`ARCHITECTURE.md`](ARCHITECTURE.md).

- **Use existing styles.** Prefer theme tokens and shared classes in `App.Shared/wwwroot/css/app.css` (`project-*`, `cf-*`, `workflow-run-*`) over one-off styles.
- **Hover, but never hover-only.** Reveal three-dot/icon buttons on hover for precise pointers, and keep them visible/tappable on touch: `@media (hover: hover) and (pointer: fine)` + `@media (any-pointer: coarse)`. Never make an action depend on hover.
- **Scroll, don't overlay.** Do not use `position: sticky/fixed` for run or progress panels. Cap them (`max-height: min(45vh, 32rem); overflow: auto`), scroll the detail body, and keep tab/page content `flex: 1; min-height: 0; overflow: auto`.
- **Disclose long output.** Use `<details>` or expand/collapse for run steps, logs, and results instead of pushing the page.
- **Accessible controls.** Icon buttons need `title` + `aria-label`; toggles need `aria-expanded`; progress/status needs `role="status"` or `aria-live`; keep visible focus states.
- **Mobile-safe.** Keep tap targets ≥ ~2rem, wrap toolbars, and check narrow widths and safe areas.
- **Reuse patterns.** Use the shared `WorkflowRunPanel` and project tab layout; don't duplicate run UI.
- **Destructive actions.** Confirm, keep sync-aware, and clean up links (project chats, linked skills/notes/workflows).

## Documentation

When you add or change user-visible behavior, update the docs in the same change:

- `docs/user/<topic>.md` **and** `App.Shared/wwwroot/help/<topic>.md` — keep both copies identical.
- `App.Shared/wwwroot/help/catalog.json` (+ `docs/user/catalog.json`) — when adding a new help topic or anchor.
- `README.md` — key user-facing features and capabilities only. Update it when a new user-visible feature or capability ships; keep bullets concise, benefit-focused, and focused on the modalities/workflows that make Wizionic distinctive. Do not list routine UI affordances (rename, delete, unlink, resize, and similar basics) or implementation details (stack names, protocols, class/API/tool identifiers, storage formats, schemas, or internal mechanics). Screenshot captions are user-facing descriptions, not tool reference lists. Put technical detail in `ARCHITECTURE.md` and procedures in Help.
- [`ARCHITECTURE.md`](ARCHITECTURE.md) — technical design, stack, security/sync/storage internals, routing, contracts, and UI conventions.
- `CHANGELOG.md` — under `[Unreleased]` (`Added` / `Changed` / `Fixed`).

Do not leave documentation for the next agent.

## Constraints & gotchas

- **Unit tests are allowed for pure helpers only**, under `tests/Wizionic.Tests/` (xUnit, net10.0, references `App.Core` and `App.Shared`): routing/text predicates, colour mapping, tier/budget math, markdown helpers. Anything that needs the host, MAUI services, a device, or a UI is still manual validation via the running app. Do not add tests that spin up the app, HTTP, or a browser.
- Framework: .NET 10 · Blazor Web App (Auto render mode) · SQLite via EF Core · SignalR · Microsoft.Extensions.AI
- Cookie auth uses 10-year sliding expiration with Data Protection keys in SQLite (survives restarts). Sessions are server-side and revocable; the per-user encryption key is never rotated.
- Content encryption: metadata (titles/dates) stored cleartext for fast sidebar listing; message/note bodies encrypted before any persistence.
- Project records use `proj:` ids (`f|w|n|c|s`); update the `ProjectStore.ApplyAsync` regex when adding a record type. Project content is client-side encrypted; never add server storage.
- Add migrations after every model change in Core entities or DbContext.

# Testing & Verification Rules

- Verify that the project **builds successfully** and that the unit tests pass (`dotnet test tests/Wizionic.Tests`). Manual validation via the running app remains the primary test for behaviour and integrations.
- Do **not** start the application, open a browser, navigate pages, run the server, or perform any runtime / end-to-end / UI testing.
- Do **not** use browser tools, web fetching for testing, or any form of interactive verification.
- After making changes, run the build command (e.g. `dotnet build`) and, where relevant, `dotnet test tests/Wizionic.Tests`, and confirm both succeed with no errors. Add or update a test in `tests/Wizionic.Tests` when changing a pure helper it covers.
- Leave all manual, device, and browser testing to the user.
