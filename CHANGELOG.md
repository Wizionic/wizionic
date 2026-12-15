# Changelog

All notable changes to Wizionic are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project uses [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- **Home Assistant polish**:
  - `ListServices(domain)` now shows each service's field names in parentheses (`select_option(option)`, `add_item(item)`, …), so the model stops guessing argument names on unfamiliar devices.
  - `ControlLight` takes a relative `stepPct` (sent as `brightness_step_pct`) for "dim the lights" / "a bit brighter" when no absolute level is given.
  - `todo.get_items` readbacks are formatted as a short numbered list (`1. Milk — needs_action`) instead of raw JSON with uids.
  - Light confirmation now waits up to 4 s on `state_changed` events for the full request to match — state, brightness within tolerance, and the requested RGB — covering bulbs that report brightness and colour as separate events and slow ones such as LIFX; it then reads the state once and retries once with `transition: 0` only if still unmatched. A relative `stepPct` waits for an actual state change rather than accepting the pre-command state. The Home Assistant WebSocket now starts connecting on first use (a light command in a brand-new chat) and is warmed on chat open (background, only when Home Assistant is configured and its tool is not disabled), instead of waiting for the first `ListEntities` call.
- Chat reply actions are icon-only with tooltips: **Read aloud** and **Save as skill** show just their icons, and the collapsible reasoning/tool-calls/stats summary is a small activity icon instead of a text label. Each keeps an accessible label. Saving a skill switches the button to a labelled **Drafting skill…** state and then **Skill draft saved**, so the work and the result are both visible.
- **Save a chat turn as a skill**: a reply that used tools shows **Save as skill** in its action row. It sends that turn's request, answer, and tool trace to the chat model, which drafts a SKILL.md (name, description, steps, allowed tools, trigger phrases) and saves it under **Tools → Skills → Drafts**. Nothing is enabled until you review it. Replies without tool calls hide the button, and an existing skill name is reported rather than overwritten.
- **Improve an existing skill from chat**: the reply's **⋮** menu has **Improve a skill…** for any reply that used tools. Pick a skill and the model receives its current SKILL.md plus this turn's tool calls, returning a complete updated body under the same name. Approving the draft updates the skill in place and bumps its version; the skill's edit policy and trigger phrases are preserved, and the steps stay general procedure rather than a transcript.
- **Home Assistant works from your own device set**: chat gains a `ListServices` tool and derives controllable domains from the instance's `GET /api/services`, so fans, locks, vacuums, `select`s, `number`s, `todo` lists, buttons, remotes, timers, counters, and automations are usable without an app update. `GetEntityState` now reports the attributes those devices need — select options, number min/max/step, media sources and sound modes, climate/fan/preset modes. Offline devices are hidden from `ListEntities` by default (`includeUnavailable` shows them), and a command against an unavailable entity says so instead of pretending it worked.
- **Home Assistant service calls accept structured data and return payloads**: `service_data` is passed as a JSON object (a JSON string still works), which fixes every `todo`/shopping-list call failing with "could not be converted to System.String". Services that return data (`todo.get_items`, `weather.get_forecasts`, `calendar.get_events`) are called with `return_response` and their payload is passed back to the model, so lists and forecasts can be read instead of guessed. Restart/reset buttons are pressed only when the user's own message asked for a restart or answered yes, so the model cannot authorize its own speculative restart.
- **Escalated Home Assistant turns get the same context as routed ones**: when chat pulls Home Assistant in with `load_tools`, it also receives the device catalog, tool guidance, and safety rules, so it does not have to rediscover devices or act without the lock/garage/alarm guardrails.
- **Home Assistant keeps a live state connection (WebSocket)**: chat now opens one WebSocket to Home Assistant, subscribes to `state_changed`, and serves `ListEntities`/catalog lookups from that cache instead of re-downloading every entity on each call. A light change is confirmed by waiting for the entity's next state change (and re-checking for the requested RGB) instead of a blind poll; a half-applied bulb no longer triggers a 0.3 s sleep-and-retry. Reconnect is automatic, and everything falls back to the existing REST path if the socket cannot connect. Writes still use REST. The tool trace marks WebSocket work in brackets — `[ws] states served from socket cache`, `[ws] cache seeded from REST`, `[ws] confirmed by state_changed event` — so a turn shows whether the live connection or the REST fallback did the work.
- **Room targeting and instance units**: the Home Assistant catalog lists every area with its `area_id`, so "turn off the kitchen lights" can be one `CallService` call that targets the room instead of listing each entity. The catalog header states the instance's temperature unit and language, and Assist is called in that language instead of a hardcoded English.
- **Routing uses your own device names**: device-intent detection matches the friendly names, areas, and entity-id words in the cached Home Assistant catalog, so "add blue cheese to the shopping list" and "turn on the espresso machine" route to Home Assistant in a house that has them — no keyword list involved. Home Assistant can also be pulled in with `load_tools` when the rules miss, with a safety reminder in the result. Editing language still wins when it appears.
- **Local UI assets**: Bootstrap Icons and Quill 2 (including the resize-image plugin) are bundled under `App.Shared/wwwroot/vendor/` and loaded locally by the host, standalone WASM, and desktop shells. Toolbar/button icons and the Notes editor no longer depend on a CDN or WebView cache, so they work offline.
- **Local Backup & Restore (desktop)**: Settings → Backup saves notes, calendar, chats, Creations, projects, skills, workflows, safe settings, and desktop browser bookmarks/apps to a folder you choose, on demand or on a daily/weekly schedule (default 02:00). Each run is an open folder with readable HTML, lossless JSON/YAML/SKILL.md, note images/audio, chat attachments, album media, project records, and importable `.ics` copies. Unchanged media is hardlinked/copied from the previous run. Restore supports Merge, Replace, and restore-as-copy, including items deleted after the backup, with per-item selection and a restore report. Recent runs show per-section sizes and offer Open / Restore / Verify / Archive / Delete. Archive creates a portable `.zip` or a password-encrypted `.wzb`; the restore dialog can open either. Notes and Creations menus have quick “Back up this notebook/album” actions. The `Backup` agent tool (`backup_now`, `list_backups`, `backup_status`) lets skills and workflows create backups but never restore or delete. Backups are plaintext by default; password-protected notebooks, chats, and albums are included by default with a warning and can be excluded. Browser shells show that backup requires the desktop app.
- **Settings → About build stamp**: alongside the installed version, Settings shows the assembly informational version (for example `1.0.0+9cde4be`) so a running binary can be matched to its release commit.
- **Settings category rail**: Settings uses a left-side category list (Appearance, Voice, You, Chat & AI, Device, Advanced, and About; Device and About are desktop-only) so the page no longer grows into one long scroll. On narrow screens the categories become a horizontal strip. Chat & AI starts with Model profiles; Web search sits just above Help answers. App update controls now live under **About → Wizionic**.
- **Reorder Projects and Creations sidebars**: drag project rows or album rows the same way as notes. Project order is stored on this device; **My Media** stays pinned first in Creations.
- The **Tools** toolbar icon reopens the last used tab (**Tools**, **Skills**, **Workflows**, or **Agents**) and defaults to **Tools** on a first visit.
- Model capabilities now live on the model: **Chat, Tools, Vision, Image, Edit, TTS, STT**, plus concrete Lemonade component targets. A raw model uses its own roles in Chat; a model profile overrides a role when its slot is set and falls back to the chat model when empty.
- Lemonade Omni collections are parsed into their components. `LMX-Omni-*` now exposes Chat + Vision + Image + TTS + STT and routes speech/image calls to `kokoro-v1`, `Whisper-Tiny`, and the image component instead of sending the Omni name to those endpoints.
- Cloud models can be Chat and STT/TTS at the same time. A model such as `qwen3.8-omni-flash` stays in the Chat picker when STT is enabled.
- Lemonade page: the model list and edit card are side by side, the browser split is draggable and defaults to 50/50, and model rows use a compact role/context line with hover-revealed edit actions.
- Lemonade, Ollama, and Cloud share the same model edit card, capability toggles, row styling, and metadata layout.
- Home Server startup diagnostics: the installed host writes `data/logs/host.log` (content root, listen URL, database path, migrations, and startup exceptions), and the installer records service status, SCM output, recent event-log entries, and the host-log tail when a start fails.
- **Make it 3D**: images in chat get a **Make 3D** button when Lemonade has a model labeled `3d` (TRELLIS-3D, TheNoise/Hunyuan3D). Uploaded images get a **3D** button beside the thumbnail and in the full-size preview; gallery tiles offer **Make 3D** in their ⋮ menu. The image is reconstructed locally into a GLB, shown in an interactive orbit viewer, downloadable, and can be added back to the conversation as an encrypted attachment. 3D models are no longer offered as chat models.
- Every generated 3D model is saved automatically to a new **3D Models** album in Gallery — encrypted, with the source image as its tile and a **3D** badge. Opening a tile shows the same orbit viewer.
- **Lemonade 3D tool**: `lemonade_generate_3d` is a native built-in (`Tools → Built-in → Lemonade 3D`). It resolves the latest chat image (including uploads) or a `generation_id`, can create a reference image from a prompt, shows the GLB in chat, and auto-saves it to Gallery → 3D Models. "Make this image 3D" now routes to this tool instead of image generation. Skills and workflows can list `Lemonade3D` / `lemonade_generate_3d`; new seeds include **Make it 3D**, **Create concept image**, and an **Image to 3D model** workflow.
- **Lemonade audio tools**: `lemonade_generate_music` (ACE-Step) and `lemonade_generate_sound_effect` (ThinkSound) are native built-ins under **Tools → Built-in → Lemonade audio**. Music accepts optional structured lyrics and durations up to 180 seconds; SFX are capped at 30 seconds. Each clip appears in chat with an inline player and is auto-saved to the new **Gallery → Audio** album. Seeds **Make a song** and **Sound design** are included, and skills can list `LemonadeAudio` or either tool in `allowed-tools`.
- Model profiles can pin **3D**, **Music**, **Sound effects**, and **Video** models alongside image/edit/TTS/STT. Empty slots keep the automatic best-model fallback. The Lemonade image tool now uses the profile Image/Edit slots, so the image panel and chat generate with the same model.
- **Lemonade video tool**: `lemonade_generate_video` starts an asynchronous Lemonade video job from text or a start image, polls it with progress in the chat trace, and shows the clip in an inline player. Every successful clip is auto-saved to the new **Gallery → Videos** album. “Animate this image” uses the latest chat image when the model supports image-to-video. New seed skill **Animate an image**, plus a **Video** profile slot with an automatic first-installed fallback.
- Video models are detected only by the Lemonade `video` / `image-to-video` label. A custom chat GGUF named “Wan” or “Animate” is no longer shown as a video model or pinned in the Video slot. A 404 from `/v1/videos` now explains that the Lemonade server needs video support.
- **Creations** replaces the Gallery page/nav name (the route remains `/gallery`). New videos capture a poster frame at save time, so Gallery video tiles show the clip preview with a play overlay.
- **Projects media previews**: project Files now accept video/audio/GLB uploads, show media icons and a media filter, attach any file to chat, and render video, audio, and GLB in the right-side preview.
- **Projects link menu**: the Files link button now offers **Link a note…** and **Link from Creations…**. Creations links cover images, 3D models, audio, and video by reference, with preview beside chat and unlink support. The project title and tabs are centered above the chat workspace.
- **Project media links open the preview pane**: generated images, 3D models, audio, and video linked from Creations appear as chips in a project chat; selecting one opens it in the resizeable right-side preview. Images get **Copy** and **Make 3D** in that pane, GLBs orbit, audio and video play, and Download stays in the pane header.
- **Make it 3D from chat and projects**: asking for a 3D model when an image is already in the chat opens the **Make it 3D** dialog instead of sending a turn. In a project chat, a dialog result is added to the transcript and linked under **Files** automatically (as a Creations link, not a copy) with a **Model reasoning / tool calls** entry recording the model, source image, options, duration, and save target; **Add to chat** is hidden there. Compound asks ("…and a video of it", "…and a song", or a new image plus 3D) and chats without a source image still go to `lemonade_generate_3d`, whose defaults match the dialog (TRELLIS resolution 512, model-default background/UV, random seed). The tool accepts `background`, `uv`, and `seed`, and its trace records the source image id, name, size, age, and short hash plus every 3D option so a different result can be compared.
- **Project chat images stay usable**: the newest image linked from Creations is put back in the media buffer before a turn, so "make this image 3D" and "animate this image" still work after a reload. A `generation_id` that no longer exists in the session falls back to the latest image instead of regenerating a new one.
- **Generated project media is linked automatically**: project chat outputs (images, 3D, audio, video) are saved to Creations and added as project media links instead of file copies. Unsaved generated images are auto-saved to a Creations album named after the project. The chat links the media and Files lists it.
- The setup wizard can install **TRELLIS 3D** as an optional larger Lemonade model (off by default).
- Web search provider settings moved to **Settings → Web search**. Providers: **Automatic**, **Wizionic Search**, **DuckDuckGo**, and **Custom**. A **Test** button next to the dropdown checks the selected configuration; Automatic reports which provider actually answered. Automatic uses Custom when a URL is set, then Wizionic Search, then DuckDuckGo. Page reading always uses Jina Reader.
- Custom search accepts an HTTPS URL template with `{query}` and an optional API key sent as `X-API-Key`; responses may use a `results` array with `title`, `url`, and `content`/`snippet`/`description` (plus `web.results`/`organic_results`). The URL is stored on-device and the key is encrypted at rest.
- Wizionic Search: set `SEARXNG_BASE_URL` (or `SearXNG:BaseUrl`) on the Wizionic host to use a private SearXNG instance. It stays on the server-side Docker network; the app never receives its URL or a key. Enable `json` under `search.formats` in SearXNG's `settings.yml`.
- Projects: linked notes open in the side preview and can be edited there. Every entry in a whole-notebook link is editable with the basic formatting toolbar; single-entry links show just that entry, and saves sync through Notes.
- Projects: drag the divider beside the preview to resize it; double-click the divider to reset. The width is remembered for the signed-in user on this device.
- **Projects opens where you left off**: returning to Projects selects the project and chat you last used. The choice is remembered per user on this device, with the most recently active project chat as a fallback.
- **Project chat ⋮ menu**: every chat in a project's sidebar has a three-dot menu with **Pin to top**, **Rename**, **Remove from project** (for chats added from the general list), and **Delete chat**. Pinned chats show a pin icon and sort above the rest of that project's chats; pin and rename state sync with chat history.
- **Dates in project Files**: each file row shows when it was added to the project. Uploaded files and saved outputs show when they were added, and linked notes or Creations media show when they were linked.
- Notes and Projects now share `NoteEntryEditor` and `NoteEntryContent`, so note rendering, save behavior, and draft recovery stay consistent between the notebook page and the project sidebar.
- Chat replies now use a colorful Markdown theme that follows the app theme: accent-colored headings, bold text, inline code, links, list markers, themed code blocks, and tinted table headers. Body text stays neutral.
- Chat code blocks now include a **Copy** button with a copied/failed state; it works on desktop and touch. A language label appears automatically when the fenced block declares one, and that language is syntax-highlighted with the bundled highlight.js build — no language picker.
- Chat sidebar chats can be pinned to the top from the **⋮** menu. Pinned chats show a pin icon, are excluded from unpinned drag reordering, and sync their pin state across devices.
- Settings → Appearance now has a **Markdown theme** dropdown with three light palettes (Ocean, Parchment, Candy) and three dark palettes (OpenCode, Synthwave, Gruvbox). Ocean and OpenCode are the defaults. Light and dark choices are remembered separately and sync with the Appearance category. Parchment turns chat Markdown into a serif paper document; Candy adds badge backgrounds, tinted heading blocks, and rainbow list markers. Message/input backgrounds always follow the app theme; the Markdown palette only changes text and code colors.

### Changed

- Home Assistant light brightness is now asked for as a percentage (`brightness_pct` 0–100) instead of 0–255, which models routinely confused ("100% brightness" was sent as 100/255). White, warm white, cool white, and daylight are sent as a color temperature rather than RGB white, because RGB white renders warm on bulbs such as LIFX; vivid colors keep using RGB so saturated colors stay accurate. Maintenance services (`homeassistant.*`, `shell_command`, `hassio`, `recorder`, `backup`) are refused.
- **Plainer UI copy** across Settings, Sign-in, Cloud providers, Lemonade, Ollama, Tools/Skills/Workflows, the setup wizard, sync, and the main pages. Leads are now one short line, mechanism details ("mixed content", "CORS", "embeddings", "sync waits until the login server is reachable") are gone or moved into Help, and the CORS/origin command boxes on the Lemonade and Ollama pages are collapsed behind "Connecting from https://wizionic.com?". Settings labels also lost their restatements: **Tool Support** → **Tools**, **Vision Support** → **Vision**, **Enable Wizionic Customization about you** → **Remember details about me**, and the tool-routing modes read **Rules only / Hybrid / AI** with a one-line explanation. Fixed the copy typos "Run skillsfrom here", "or or run the setup wizard", and "it's available features".
- The AI router no longer merges its result with the rules route or runs a second smart-home heuristic when its reply is unusable. A rules-detected wake word, device command, or open browser panel always wins, because a device command must not be discarded; anything else the small router drops is recovered by `load_tools`, which attaches the missing group in one step. When the router call fails, the turn falls back to the rules route.
- Models with a 32k-or-larger context window no longer call the tool-routing model. Rules, the pinned tools, and on-demand loading are enough at that size, and skipping the router removes a serial round trip from every turn plus its occasional misclassification ("not a device", "not a model"). Smaller windows keep the Rules / AI / Hybrid setting, and picking **AI router** explicitly still forces the router on a large window, which doubles as the A/B comparison. Each turn's trace now starts with a **Context** line naming the tier, the resolved window, whether the router ran and how long it took, the pin count, and how many recent turns were passed; the **Tools** line adds an approximate schema token cost.
- Built-in tools now have three states under **Tools → Built-in**: **Off** (never offered), **Auto** (attached when the turn needs it), and **Always** (attached to every chat), replacing the on/off checkbox. Web search, Summarize URL, Weather, Time, Calculator, and Create skills start as **Always**, so a misrouted question can no longer take search or skill authoring away. Pins are stored on this device and are not synced; on models with a context window below 16k the pinned set is not attached, so small local models keep the lighter prompt.
- **Tools → Built-in** now has a help link next to the heading that explains what **Always**, **Auto**, and **Off** mean, when to pick each, and what **Needs setup** means. The line beside the heading uses plainer wording than the earlier shorthand.
- Chat can now pull in a tool group it was not given. When a turn needs Notes, Calendar, Gallery, PDF, image/3D/audio/video, or a connector that was not attached, the model calls `load_tools` instead of replying that the capability is unavailable; the group's tools are attached from the next step and the tool trace shows what was loaded. Home Assistant and the embedded browser stay route-gated.
- Main toolbar icons no longer show a border at rest or on hover; the active icon uses a soft border only. Tooltips now read **Tools, Skills, and Workflows** and **Media and Creations**, and the Projects icon is a closed folder.
- Workspace sidebars on Notes, Chat, Projects, Creations, and Calendar hide automatically once the window is narrow enough to squeeze the content (sidebar width + ~520px, about 770px with the default sidebar). This automatic hide is temporary: it does not replace the saved expanded/collapsed choice, and widening restores that choice.
- Project tab content is centered at a comfortable maximum width: the Draft row and chat actions, Files, Skills, Workflows, Search, and Instructions no longer stretch edge to edge on wide screens.
- Lemonade Omni models and profiles now state that Wizionic tools (Home Assistant, notes, web search, PDFs, and connectors) are disabled because Omni runs its own server-side tools.
- The per-model **Vision proxy** checkbox was removed from Lemonade and Ollama. Vision proxy is now only the profile **Vision** slot under **Settings → Model profiles**. Existing profile values are unchanged.
- Model profiles now put **Routing**, **Chat**, and **Vision** first, followed by the media and speech slots. The old “Vision proxy (optional)” label is now **Vision**, and Chat/Routing drop “model” from their labels.
- Image, 3D, and audio tool traces now show whether the model came from the profile slot, the raw chat model, the Lemonade default, or an explicit tool argument.
- Model profile TTS/STT dropdowns include per-model cloud entries (`cloud/{provider}/{model}`) and Lemonade Omni/component targets, not just provider-level APIs.
- Home Server on Windows is service-only again: the setup wizard and **Start** install, repair, and start the **Wizionic Home Server** service (including from the Microsoft Store build) and wait for `http://localhost:5150` to answer. There is no per-user fallback.
- Starting an existing Home Server repairs a service that points at another install root, waits for a previous process to release port 5150, and retries once on a cold first start. Install/update writes the database path only after the final install root is known.
- The setup wizard pulls `lfm3:1.7b` for the small Ollama chat model instead of `lfm2.5-thinking:1.2b`.
- Web search: the DuckDuckGo fallback now decodes redirect links, sends a normal browser user agent, and supplements the instant-answer API with the HTML results page when it returns fewer than the requested number of results.
- Dark theme: user message bubbles use the previous assistant surface, and assistant replies now share the page background so they blend into the canvas. Chat Markdown accents were retuned to a more vivid purple, orange, green, and blue closer to the OpenCode palette.

### Fixed

- Tool results are now budgeted per turn. Results accumulate across the function-invocation loop *after* the context trim runs, so a few large results (notebook dumps, page fetches) could push an 8k-window model far past its context before it replied (observed: 29k input tokens, 25 s TTFT). Results are truncated against the remaining budget and further calls are told to answer with what they have.
- Home Assistant no longer replaces a chat answer. When the model replies without calling Home Assistant tools, that reply is kept: the tool-required retry and the structured/Assist recovery now run only when the model produced no text at all. The generic "I wasn't able to control your Home Assistant devices" message is gone; if every path comes back empty, the reply is one neutral sentence.
- Home Assistant intent detection no longer treats editing language as device commands. "Mute", "unmute", "volume", "cover", "switch", "speaker", "stereo", and "tv" now require house or device context, and video/audio editing wording (clip, timeline, keyframe, render, sequence, subtitle, footage, export, editor names) is ignored unless the wake word is used. A follow-up such as "isn't there just a way to mute that section?" stays a normal chat turn instead of routing to Home Assistant.
- Desktop icons are back. The bundled `bootstrap-icons.css` pointed its `@font-face` at `bootstrap-icons.woff2?dd6703…`, and the desktop shell's `app://` handler passes the query string into the file lookup, so the request 404'd and every `bi-*` glyph rendered blank (the Notes editor and other assets were unaffected). The local copy now declares the font URLs without the npm cache-busting hashes.
- The new-chat mascot no longer renders at its full 512 px on phones. The hero image carries explicit `width`/`height` attributes and a viewport cap, so it stays 88 px (64 px on narrow screens) even while the stylesheet is still loading, stale, or missing.
- Tool routing now passes the last two exchanges to the routing model and remembers which modules the chat recently used, so a short follow-up ("confirm the default pack", "yes, do that") is classified from context instead of being read as a standalone sentence. The recent-module list is a hint only and never forces tools; on-demand loads are capped at 12 functions per turn.
- Tool routing: asking the assistant to **generate**, author, design, draft, update, or fix a skill now attaches the skill-authoring tool. The intent check only recognised create/make/save-style verbs, so "can you generate a skill based on these prompts?" was answered with "I don't have a skill-creation tool in this session."
- Tool routing: questions that imply information newer than the model's training — a product or technology it may not know, a release, a version number, "this month", "last week", or a year — now attach web search instead of answering from memory. The router prompt also prefers including cheap read-only modules when it is unsure, rather than defaulting to pure chat, because a missing tool fails the whole turn.
- Settings sync no longer wipes Lemonade/Ollama configuration from another device. Server URL, API key, model list, and media defaults are applied only when the peer targets the same non-local server; empty key/model lists keep local values, model lists merge, and model profiles merge without clearing local slots. Equal-timestamp peers keep local real settings, and settings exchanges no longer reset the key store or flash the Lemonade page.
- Desktop updates no longer keep running an old cached copy of the shared sidebar/theme scripts. The WebView2 HTTP/code cache is deleted once per app version before WebView2 starts, so JS/CSS fixes take effect without Ctrl+Shift+R. The clear no longer reloads the Blazor page at startup, so Windows no longer shows an "open this link" prompt.
- The chat model picker no longer displays the first Ollama model while a Lemonade or cloud profile is actually in use. Profile options are retained when a catalog snapshot is incomplete, a selected profile is never replaced, and the picker re-applies its value when the option list changes.
- Project chats no longer occasionally switch to the first Ollama model (`gemma3:1b`). The model picker waits for the key store to finish loading, a last-resort model is treated as provisional and re-resolved when profiles return, and that fallback is never saved as your next default.
- Workspace sidebars no longer open collapsed on desktop or forget that you expanded them. The narrow-window auto-hide is no longer saved as a preference, the saved value is reset once to expanded, and opening a project chat no longer re-initializes the sidebar. Shrinking the window still hides the sidebar and gives the main content the full width.
- Projects no longer reopens the first project in the index like a chat from an earlier day; it remembers the project and chat you actually used last.
- Lemonade and Ollama settings no longer revert to `localhost` between launches. The desktop warmup now refreshes the saved server URL instead of overwriting it, sign-in adopts setup-wizard settings from the signed-out namespace, and the settings pages load after auth so a background reload cannot display or save stale defaults. A peer’s default localhost URL also no longer replaces a saved LAN URL during settings sync.
- The Make it 3D dialog now receives the selected image bytes, content type, and filename correctly instead of their variable names, so generated PNG images no longer fail with “image is not a supported format.” Uploaded chat images and gallery tiles can start 3D reconstruction through the same dialog.
- Voice mode now stops when switching to a model without speech-to-text or text-to-speech; its status clears and any in-flight capture/transcription is canceled instead of falling back to Lemonade's default STT.
- Cloud models with STT/TTS flags no longer disappear from the Chat picker; Chat is an explicit capability instead of “no other modality flags”.
- Raw Lemonade Omni models show the mic, voice mode, Speak/Read aloud, and image palette again, using the model’s own components.
- The setup wizard no longer reports “The Windows Service could not be installed” when the service has started but the provisioning script’s result line is missing or SCM has not reported Running yet. It now verifies the service definition, waits for the service, and probes `localhost:5150` before declaring success; the generated script and its output are recorded in the install log.
- Re-running the setup wizard from Settings no longer asks for the first Home Server account when you are already signed in through this Home Server.
- The sign-in page now refreshes its first-account status when the setup wizard closes. If the Home Server already has the account (a stale "no users yet" page), creating it switches to password sign-in with the username filled in and shows "Account created. Sign in with your password." instead of a contradictory "already exists" error.
- The setup wizard no longer skips the first account when the Home Server service does not answer. It starts/repairs the service, probes `localhost:5150`, and stays on the Home Server step with **Retry** and the log path instead of silently advancing.
- A Home Server install that reported success while the service was stopped now fails visibly, and the service start is retried once (cold first start / antivirus scan) before reporting an error.
- Reinstalling from the Microsoft Store adopts the existing `WizionicHomeServer` service instead of treating it as "already installed" without starting it.
- Home Server uninstall now removes the service even when the recorded install mode is missing, waits for it to disappear, and deletes machine-owned login data with elevation.
- The desktop app restarts by package activation after a Microsoft Store install instead of trying to launch its WindowsApps executable directly.
- Chat tables now wrap their cells and long values instead of being clipped, and a reply containing a table widens the message column (up to 1320 px) so wide tables stay readable. The composer keeps its normal width.
- Notes: read-only HTML entries now keep the same line breaks and blank lines the Quill editor shows, including pasted/imported notes whose lines end with `<br>` plus a source newline.
- Notes: entering edit mode keeps the current scroll position instead of jumping past the note and into the next entry.

## [0.3.36] — 2026-11-30

### Added

- Built-in tools can be switched on or off individually under **Tools → Built-in**, including PDF and cloud images. A disabled tool is never offered to the model, even when a skill or slash command asks for it.
- The desktop setup wizard asks whether you use Home Assistant before it installs Lemonade or Ollama. Home Assistant now starts off by default; answering yes enables it.
- When no routing model is configured, AI/Hybrid routing uses the hosted `wizionic/router` when available. A local router installed or selected during setup still takes precedence.
- Hosted providers now support a stable public model id (`UpstreamModelId`) and a router-only flag. The sample `wizionic-router` proxy exposes `wizionic/router` and forwards to Lemonade's `Wizionic3.5-0.8B-router-Q5_K_M.gguf`; it appears under Settings → Tool routing, not the chat picker.
- Proxied providers can opt in on a local Home Server with `AllowOnHomeserver`. Free Chat is restored through Lemonade on `http://host.docker.internal:13305/v1/` using `LEMONADE_API_KEY`. The production deploy adds the Docker `host-gateway` mapping; the URL lives in `appsettings.json`, not indexed environment overrides.
- Projects workspace: a project-scoped **Search** tab covers files, linked notes, and chats; linked skills have **Run** / **Unlink**; **Recent runs** can rerun a project skill with its stored message; **Recent workflow runs** groups steps by run; project chat rows have a confirmed **trash** action; **Save result** writes a Markdown summary on demand.

### Changed

- Hybrid routing skips the router-model call when only predictable tools are enabled (Time, Calculator, Notes, Calendar, Gallery, PDF), reducing time to first token.
- The AI router describes only the enabled capabilities, and skills run with the tools that remain available when one is disabled.
- Home Assistant replies now include confirmed state attributes (brightness, color, volume, temperature) instead of only the entity state. If HA returns no changed states, Wizionic fetches the entity state once.
- Chat remembers compact tool results from recent turns, so follow-ups can use the actual entity, color, brightness, or volume rather than relying on the assistant's prose.
- When a built-in tool is turned off, the system prompt tells the model it is disabled and where to re-enable it. Home Assistant follow-ups like "turn it off" route from the active device session in AI/Hybrid mode.
- `GetEntityState` returns a compact state and key attributes instead of the full HA JSON blob; provider failures are marked as failed in the tool trace.
- Hosted router responses now parse the first balanced JSON object. Proxy replies that duplicate the JSON in content and reasoning no longer produce a false `AI reply not JSON` fallback. The Settings routing test includes the raw reply when parsing still fails.
- Light colors resolve names and `#RRGGBB` to explicit `rgb_color` (purple/violet = `#8000FF`). `ControlLight` verifies the readback, polls briefly for lag, and retries once with the current brightness before reporting an unconfirmed change. Compact state uses `last_updated` so attribute changes are visible.
- Project skill and workflow text results stay in the project chat; only attachments and tool outputs save to **Files** automatically. The shared run panel is non-sticky, capped and scrollable, and collapses when a run finishes.

### Fixed

- Skill and workflow text results no longer create `.md` files automatically; use **Save result** when you want a Markdown copy.
- Long skill and workflow runs no longer cover the Files/Skills/Workflows tabs; the run panel scrolls while tab content stays visible.
- Deleting a project chat removes the conversation on every synced device and cleans up its project links.

## [0.3.23] — 2026-11-21

### Changed

- Setup wizard Local AI defaults pull the Wizionic fine-tuned router `wizionic/Wizionic3.5-0.8B-router:Q5_K_M` (Ollama: `hf.co/wizionic/Wizionic3.5-0.8B-router:Q5_K_M`) instead of Qwen3.5 0.8B. Lemonade and Ollama model refreshes detect it and, when no routing model is configured, set it as the Hybrid routing model. Existing routing choices are untouched.

## [0.3.22] — 2026-11-11

### Added

- Desktop and the installed site remember a sign-in on this device. After one online open, a later start with no internet still opens local notes and history. The account page says when that saved sign-in is in use. Sign out, a rejected session, or a login-server change clears it. On Windows the saved sign-in is protected with your Windows account.

### Changed

- The sign-in screen and the account page name the login server (`https://wizionic.com`, or **Localhost login** with the URL, such as `http://localhost:5150`). You do not have to open **More options** to see which host you are signing into.

### Fixed

- Windows setup wizard: when Lemonade would download the NVIDIA CUDA llama.cpp package, it installs and selects Vulkan instead. That CUDA package needs Windows 11 22H2 to unpack, and a failed unpack hangs the first chat. AMD ROCm, CPU-only, an already-installed CUDA package, and a backend you set yourself are left unchanged.

## [0.3.21] — 2026-10-05

### Changed

- Windows install on the README and the login page points to the [Microsoft Store](https://apps.microsoft.com/detail/9MX9NNG2FN2B). The sideload script remains in the repo and is not shown on those pages.

### Fixed

- AI tool routing keeps non related to home assistant questions as a normal chat answer. A Home Assistant route is kept only for a device command or the assistant wake word. If the chat model already answered and the message does not name a device, that answer is kept.
- Notes: a paste followed immediately by save (checkmark, Ctrl+S, or clicking outside the note) is stored. Opening a note still does not count as an edit for sync.
- Windows embedded browser: a site with a web app manifest (for example Excalidraw) is detected when pinning from the sidebar, so **Install app** is offered along with **Pin page**.

## [0.3.20] — 2026-09-17

Microsoft Store release, published 2026-09-22.

### Added

- Calendar event **Alert** shows a dismissible alarm and repeats the sound (1 or 5 minutes, half-second gap). **Subscribe** adds an ICS/webcal feed (Canvas) and polls it.
- Calendar no longer auto-creates a **Personal** calendar on each device (that was duplicating via sync).
- Forgot password: **Forgot password?** on the Password tab (or **Forgot current password?** when signed in) emails a login code. Verifying it removes the password and turns two-factor off so you can **Add a password** again.
- WASM login on phone, tablet, Mac, or Chromebook recommends installing as a PWA, with Help steps for Chrome, Safari, Samsung Internet, Firefox, and Edge.
- Desktop sign-in: **More options** picks public wizionic.com or a local Home Server (same restart prompt as Settings).
- `scripts/install.ps1` (also `https://wizionic.com/install.ps1`): download `Wizionic-win-Setup.exe`, verify `SHA256SUMS`, `Unblock-File`, run the per-user Velopack installer.
- Home Assistant page: connection status, area-grouped devices with toggles, climate/cover/scene/script tools, room names in search via HA templates.
- Chat **Voice mode** (soundwave): listen for the assistant-name wake word, end on pause, send, speak the reply. Works without Home Assistant as normal chat.
- Settings → Voice: assistant name / wake word (migrated off the Home Assistant page).

- Settings → Model profiles: named stacks (chat, image, edit, TTS, STT, voice, routing override, vision proxy). Chat lists profiles at the top of the model menu. Palette, mic, Speak, and cloud `generate_image` use the selected profile only. A raw model in the list still chats and can call tools; it does not inherit Imagine, speech, or a vision proxy.
- Cloud providers is now a generic OpenAI-compatible add form (name, base URL, API key) instead of fixed Groq / Gemini / OpenRouter boxes. Refresh models, then Chat lists them as `cloud/{provider}/{model}` with tools, vision, image generate/edit, and STT/TTS when the vendor exposes those APIs.
- Desktop app checks GitHub Releases for a newer version at startup, when shown from the tray, or when started again while already running, and asks whether to install only when one is available.
- Settings → Reply length: global max output tokens for chat (default 16,384). This is an app generation cap, not the model context window.
- Chat attachments now include markdown, plain text, and common source/config files. The file is decoded and sent to the model with the message (any chat model, not only vision). Images and PDFs stay on the existing vision path; unsupported binaries are rejected in the UI.
- Optional two-factor sign-in after a password: email code always, SMS via Twilio Verify if a phone is enrolled. Notebook/chat/album unlock stays password-only.
- In-app Help (`/help` and a top-bar ?). Settings cards and setup pages open the matching article. No model required.
- Setup wizard can create the first Home Server account (username + password, no email code) when the local Users table is empty. The API only accepts loopback. Login password tab accepts that username.

### Changed

- Calendar: hovering an event highlights it and shows the pointer; empty slots use the default cursor. Clicking the lower part of a multi-hour event edits it instead of opening a new one.
- Sign-in is required. Unauthenticated visitors only see the login landing page (and legal pages); chat, notes, gallery, and other app features are gated. Guest IndexedDB / guest-key migration is removed. Existing signed-in data under `u-{userId}-` is unchanged.
- Windows install on README and the login page now leads with `irm … | iex` instead of a browser `.exe` download. Unsigned Edge downloads still hit Mark of the Web / SmartScreen.
- Setup wizard Local AI defaults: Lemonade pulls Qwen3.5 0.8B, Whisper Small, Kokoro, and LFM2.5 1.2B Instruct (larger Qwen/LFM/Nemotron optional). Ollama pulls `qwen3.5:0.8b` and `lfm2.5-thinking:1.2b` (larger optional). After a Home Server install while signed into wizionic.com, Done signs out and restarts onto localhost. Desktop login refreshes Lemonade/Ollama model lists when those servers are installed.
- Refreshing Lemonade models fills blank **Lemonade** profile slots (chat, STT, TTS, image, edit) and, when Qwen3.5 0.8B is present, sets it as the Hybrid routing model and selects the profile in Chat. Settings no longer has a separate Use in Chat button.
- Settings no longer replaces the chat system prompt. A locked core (identity, tool habits, do-not-harm, human control) is always sent. **Custom instructions**, About you, Memories, and the assistant name are additive. Existing saved full prompts migrate to custom instructions unless they were the old default.
- Home Assistant chat instructions no longer say “never refuse” device control. High-risk actions (locks, garage, alarms, unnamed scripts, extreme climate) ask or refuse; ordinary lights and media still run as before.
- Locked core also refuses child sexual abuse material, help planning or covering up a murder, and help planning harm to a person. Human control (interruptibility) does not override that.
- Lemonade **Context size** is sent as `ctx_size` on `POST /v1/load` before chat (and saved to Lemonade model options). Chat auto-load was ignoring the Wizionic field and staying at 4096.
- Refresh Models now writes each chat model’s advertised window into Lemonade options. Chat loads with that size without clicking Save. Loads never sit at 4096 (floor 16k unless you saved a smaller override).
- Home Assistant turns no longer attach Native search tools or MCP/GitHub unless the message needs them. Dropped redundant ListLights/ListServices schemas and shortened HA tool text. A kitchen-light command should be HA tools only.
- Settings → **Chat HTTP inspector**: opt-in, this-session log of router / load / chat request bodies (desktop chat never appears in the browser Network tab). Memory only — not written to disk or encrypted chat history. Tool turns now log each inner HTTP round (`chat-1` tool_calls, `tool` invoke, `chat-2` final text).

### Fixed

- Setup wizard Local AI checkboxes and Finish no longer freeze the dialog for ~30s (sync HTTP probes on the UI thread). Model pulls show a moving progress bar from CLI output.
- Windows Lemonade setup installs the Microsoft Visual C++ 2015–2022 x64 runtime when `vcruntime140.dll` / `msvcp140.dll` are missing (fresh Windows; models otherwise fail to load).
- Windows Velopack updates no longer look like a logout / empty library when `Package.appxmanifest` identity changes. Unpackaged data is `%LocalAppData%\Wizionic\userdata`; startup copies the largest existing `wizionic_local.db` from the old MAUI `Publisher\Package\Data` folders.
- Desktop WebRTC no longer waits for STUN gathering before sending an offer (campus firewalls were hanging until the 90s timeout). Sync retries `webrtc-need-offer` while waiting. Offline leftover devices can be forgotten on Devices & Sync.
- Signed-in clients fetch short-lived ICE/TURN servers from `/api/sync/ice-servers` (Cloudflare Realtime when the host is configured) so sync can relay when STUN is not enough.
- WASM first paint no longer crashes: host SSR now registers a no-op calendar ticker (`ICalendarBackgroundService`) so `WorkflowDueBootstrap` can construct.
- Notes sync no longer sends the notebook id as the sidebar title, and a GUID title from a peer no longer overwrites a real name. Same guard for album titles.
- WebRTC answerer (Windows MAUI vs Linux Dell): incoming DataChannels are often already open before `onopen` is wired, so the answerer never sent its own manifest, calendar, or note updates and sat on `active: manifest` for 90s then tore down the live channel. Fire open if already open (same as WASM `readyState === 'open'`), send the pending outbound item on the first inbound DataChannel message, and do not close a live channel on handshake timeout.
- Linux MAUI DataChannel apply: Sync page `StateHasChanged` from SIPSorcery threads threw "current thread is not associated with the Dispatcher" and aborted message handling. Marshal UI notifies to the main thread; wrap change events so a UI exception cannot drop a calendar/note apply.
- Calendar LWW used `StartUtc` as the write clock, so future events tied on every edit and stale peers could win. Last-write is now `ModifiedUtc`/`DeletedAt`. Ignoring a stale remote calendar/event now pushes the newer local copy back.
- Sync protocol: treat matching content fingerprints as up to date (stop re-sending unchanged gallery images when only `LastUpdated` differs), start the 45s-style ack timer after send not before ICE, ignore acks for a different active item, and serialize coordinator queue mutations. Peer-online catch-up now includes calendars. Lemonade Base URL / API key / model list saves trigger settings sync. WASM default device names use a real bullet (`Chrome • Windows`) instead of mojibake. Desktop “Used” storage is live chat+notes+gallery content; SQLite WAL/freelist is shown separately as on-disk overhead.
- Settings LWW no longer lets a never-saved peer (ticks 0/1, factory localhost) overwrite a device that already has a real Lemonade/Ollama URL. The Lemonade page reloads in-memory settings (does not reset WASM config to localhost). Incoming settings only ack after apply/ignore; DataChannel .NET callbacks are deferred off the WebRTC stack so Opera/WASM can write localStorage. CORS / mixed-content checks are display-only and do not block applying a synced Base URL.
- WebRTC: only the lexicographically smaller device id creates offers; the other answers or sends `webrtc-need-offer`. Stops both sides offering at once (answer applied, DataChannel never opens, 90s timeouts). DataChannels stay open between items.
- WebRTC ICE: browser callbacks are deferred so Chromium ICE is not lost during `setLocalDescription`; candidates that arrive before the peer connection exists are queued; Chromium `*.local` mDNS host candidates are rewritten to LAN IPv4 on MAUI. Offer/answer wait for ICE gathering so host candidates are inside the SDP (Chrome was applying the answer with no local candidates on the wire).
- Direct image generate/edit now records the real catalog model (`cloud/…` or `lemonade/…`) and a one-line provenance trace instead of always labeling the result as Lemonade.
- With a cloud chat model selected (e.g. Grok 4.6), image-intent turns attach `generate_image` for that provider instead of `lemonade_generate_image`. The tool trace names the vendor and model.
- Chat again uses the normal streaming path for Lemonade (thinking stays on). The thinking-off raw HTTP client is documented as Help-only.

## [0.2.0] — 2026-08-15

First public source release.

### Added

- Public open-source documentation: license, privacy policy, terms, security policy, and self-host guide.
- Live `/privacy` and `/terms` pages for the hosted site (Google OAuth + SignPath).
- Unsigned GitHub Actions release workflow for Windows and Linux installers.

### Changed

- Desktop app updates now come from [GitHub Releases](https://github.com/Wizionic/wizionic/releases/latest) instead of wizionic.com. Login/sync stay on wizionic.com.
- Existing 0.1.x installs still check wizionic.com until they install a 0.2.x build once.
