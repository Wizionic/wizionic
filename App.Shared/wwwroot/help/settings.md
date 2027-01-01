---
id: settings
title: Settings
---

# Settings

This page stays local except the **login server** URL on desktop (that is where the app signs in). Use the category rail on the left to switch groups: **Appearance**, **Voice**, **You**, **Chat & AI**, **Privacy**, **Device**, **Advanced**, and **About**. Device and About appear on desktop.

The desktop app checks for a newer installer when it starts, when you show the window from the tray, or when you start Wizionic again while it is already running. You are asked only if an update is available. **Settings → About** still has a manual check. Microsoft Store installs update in the Store instead; Settings will not offer a GitHub check on those installs. About also shows the installed version and the build's informational version (for example `1.0.1+9cde4be`), so you can confirm which build is running.

## Login server (desktop only) {#login-server}

Where this app authenticates and announces presence. Public default is `https://wizionic.com`. A Home Server on **this PC** uses `http://localhost:5150`. Other devices on your network use the **On your network** URL from Settings → Home Server (computer name `.local` or the PC’s IP, port 5150). After you change it, restart if the app asks you to. The desktop sign-in screen shows the current login server. **More options** changes it.

The website always uses its own origin.

## Home Server (desktop only) {#home-server}

Optional login website on this PC (Windows Service, or systemd on Linux). Install asks for confirmation. **This PC** stays on `http://localhost:5150`. Other phones, PCs, and browsers use the network name or IP shown after install.

The Windows Service starts at boot. **Start** repairs the service definition when needed and waits until `http://localhost:5150` answers; **Stop** pauses the website. Starting or stopping from a normal terminal fails with access denied — the app elevates, or use **Services** / an elevated terminal.

**Uninstall** removes the service and deletes those login accounts and keys on this PC. Chats and notes already on each device stay on those devices. Uninstalling the Microsoft Store app does not remove the Home Server; run **Uninstall** here first.

You cannot Stop or Uninstall while this app is signed in through this Home Server. Switch Login server to wizionic.com (or another Home Server) first.

Other devices must use port **5150** (not 5050) and the **IP** if the `.local` name does not resolve — Android often cannot resolve `.local`. After install, Wizionic signs you out and restarts so you are not still on wizionic.com.

## Appearance {#appearance}

Theme follows a palette or the OS. On desktop you can put the main icons on the **top** or as a **left** rail. Right-click the nav bar to show or hide individual icons, including **Documents**.

**Markdown theme** sets the colors used for headings, bold text, code, links, and list markers in chat replies. Three light palettes (Ocean, Parchment, Candy) and three dark palettes (OpenCode, Synthwave, Gruvbox) are available. Ocean and OpenCode are the defaults. Message backgrounds always follow the app theme; the Markdown palette changes text and code colors only, including automatic syntax highlighting for fenced code blocks. Each mode remembers its own choice, so switching between a light and dark app theme keeps the right palette. The selection follows the same Appearance sync as the main theme.

**Ctrl +** / **Ctrl −** zoom the whole app; a small badge shows the current zoom percent. **Ctrl 0** resets to 100% and re-calibrates the badge. You can also check the level anytime via right-click → **Show zoom level**.

## Desktop {#desktop}

On Windows and Linux desktop, closing the window hides Wizionic to the system tray so **sync** and **scheduled workflows** keep running. Right-click the tray icon (or Settings → Quit Wizionic) to fully exit.

**New window** (tray menu or Settings) opens another window in the same app so you can keep Notes in one and Chat in another. Starting Wizionic again while a window is already visible also opens a new window. Only one process stays running. On Linux, the native embedded browser overlay stays on the first window; extra windows are Blazor (Notes, Chat, Calendar, Settings).

Optional **Start with Windows** (Linux: **Start with session**) launches at sign-in. **Start minimized at logon** only applies to that login launch; clicking the app in the Start menu / application launcher always shows the window. These settings stay on this PC (they are not synced).

If Linux has no system-tray service (typical stock GNOME without the AppIndicator extension), close still quits so you are not left with a hidden process and no icon. KDE Plasma and Linux Mint Cinnamon show the icon.

The Home Server service is separate: it can stay running after you Quit, but it does not run workflows or hold chat/note bodies.

Uninstalling the GitHub desktop app also stops and removes Home Server (service, website files, and login accounts on this PC) and deletes this Windows user’s local Wizionic data, so the next install is a first run with the setup wizard. AMD Lemonade and Ollama are separate products and stay installed unless you uninstall them yourself.

## Voice {#voice}

**Assistant name** is the wake word for Voice mode in Chat (soundwave button). The default is **Wiz-Ionic** (pronounced “wiz-eye-onic”). If Home Assistant is connected on the desktop app, the same name addresses smart-home commands (`Hey Wiz-Ionic, turn off the kitchen light`). Two or more syllables work better than a short common word. Stored on this device (and synced with **About you**).

Voice mode listens for the wake word, captures until you pause, sends the command, and speaks the reply. By default it then waits for the wake word again so it does not transcribe music or background noise. Optional **Keep listening after a command** allows ~30s of follow-ups without the name. The mic button is still push-to-talk dictation into the box.

**Notes speech-to-text** is the transcription model for the mic on a note (Lemonade Whisper or a cloud STT provider). It is independent of the Chat model profile. Empty = Lemonade’s default STT, then a cloud STT provider if Lemonade has none.

## Privacy {#privacy}

Optional. **Report a bug** and **Request a feature** open a short form; you can add screenshots and choose whether to attach chat/tool context from a chat menu, then tick consent before sending. **Share tool-calling traces** is off by default. **Your reports** keeps local receipts so you can delete a report (and its attachments) from the server. Consent choice and receipts stay on this device. See [Feedback and opt-in data](/help/privacy-data) for exactly what is sent.

## About you {#about-you}

Optional name and occupation sent with every chat when **Remember details about me** is on. Stored on this device (and synced if you enable settings sync).

## Memories {#memories}

**Add new memory** stores a fact you write yourself. Choose a kind, a scope (global or a project), **Always include** for pinned entries that are sent with every chat in scope, and **Sensitive** when the entry touches health, beliefs, relationships, or similar topics. Pinned entries are always considered; other entries are recalled when relevant.

**Collect memories automatically** is off by default. When on, after a reply the active chat model reviews that exchange for durable facts and preferences you stated, then saves short entries with their source chat. Cloud models receive an extra request for this. Entries learned in a project chat stay scoped to that project. Passwords, API keys, account numbers, and card numbers are rejected. Health, beliefs, politics, and similar topics are skipped unless **Include sensitive topics** is on. Wizionic does not search old chats for memory; only completed exchanges while this is on are considered.

**Use memories in chat** controls whether pinned and recalled entries are sent to the model. Recall is local: keyword matching always works, and selecting a local embeddings model under **Chat & AI → Help answers** adds semantic similarity. Project chats see global and project memories; turn off **Use account memories in this project** on a project's **Instructions** tab to ignore global account memories there while keeping that project's memories. Memories are stored encrypted on your devices, not in a wizionic.com memory service, and sync with the **Memories** sync toggle. They cannot override Wizionic’s operating rules.

**Consolidate now** asks your active chat model to merge duplicates and supersede stale facts among related active memories in the same scope. Source entries stay stored as **Superseded** and the new entry shows what it was built from; the run appears under **Consolidation history**. **Undo last** restores the previous entries and removes the generated entry. **Consolidate memories automatically** is off by default; when on, Wizionic checks after replies and when Settings opens (at most once every 24 hours) when related memories exist. Cloud models receive memory text only, not chats. Secrets are rejected and sensitive entries follow **Include sensitive topics**.

Every entry shows its kind, origin (Manual, Automatic, or Imported), scope, status, and date; **Stored details** shows the full record (status, timestamps, subject key, extractor model/confidence, source excerpt, source chat id, and consolidation provenance when present). Pin, edit, or delete any entry. **Delete all memories** removes every entry from your synced devices; text already used in an older chat stays in that chat.

Assistant replies that used memories show a small brain chip with the count. Hover it for **Used N memories**; click it to expand the **Pinned** and **Recalled** chips. The chat stores memory ids and hashes, not copied memory text, so a deleted memory shows as **Deleted memory** and a changed entry is marked **Edited since**.

**Export and import:** **Copy for another AI** copies Markdown bullets formatted `[date] - memory`; **Export Markdown** downloads the same text for pasting into another assistant’s memory import; **Export JSON** saves a lossless Wizionic file. Exports are plain text and omit sensitive entries unless **Include sensitive items in exports** is checked. **Import** accepts Wizionic JSON, Markdown exports, `[date] - memory` lines, or bullet/plain lists, and skips duplicates. Imported text is not uploaded anywhere.

## Reply length {#reply-length}

How many new tokens a chat reply may generate. Default is **16,384**. This is an app stop, not the model's context window (that is still set per Ollama/Lemonade model). If a model advertises a lower output ceiling (models.dev or the vendor), Wizionic uses the lower value. Thinking models share this budget between hidden reasoning and the visible answer.

## Web search {#web-search}

Choose **Automatic**, **Wizionic Search**, **DuckDuckGo**, or **Custom**, then use **Test** next to the dropdown. Automatic uses Custom when set, then Wizionic Search, then DuckDuckGo. See [Web search](/help/web-search).

## Tool routing {#tool-routing}

Decides which tool **modules** (Native, Lemonade, Gallery, Notes, and so on) are attached before the model runs.

- **Rules** — instant, no extra model call. Default.
- **Hybrid** — rules for clear cases; a small model when the message is ambiguous. It sees the last two exchanges, so a short follow-up like "confirm the default pack" classifies correctly. When only predictable tools are enabled (Time, Calculator, Notes, Calendar, Gallery, PDF), Hybrid stays on rules and skips the router model.
- **AI** - classify with the routing model. A wake word, a device command, or the open browser panel skips the model and keeps the rules route, because a device command must not be discarded. Falls back to rules when the router call fails, and a Home Assistant pick is kept only for a device command or the wake word.

This is not the same as enabling MCP servers. Routing only chooses among modules that are already available. Hosted router models (for example `wizionic/router`) appear in the routing dropdown but stay out of the normal chat model menu. If no routing model is selected, Wizionic uses the hosted `wizionic/router` when available. A local router installed during setup is auto-selected and takes precedence.

Each built-in tool is **Off**, **Auto**, or **Always** under [Tools → Built-in](/help/tools). **Always** tools are attached to every chat, so a misrouted question can never take search or skill authoring away. Web search, Summarize URL, Weather, Time, Calculator, and Create skills start as **Always**; pinned tools are stored on this device. **Off** tools are never offered to the model.

A model with a large context window (32k or more) skips the routing model entirely: rules, the pinned tools, and on-demand tool loading cover it. Smaller windows keep the Rules / AI / Hybrid choice above. The chat trace states which path ran.

## Chat HTTP inspector {#chat-http-inspector}

Optional. Settings toggle logs router, model-load, and chat request/response for this session in memory. Desktop chat does not appear in the browser Network tab (those calls are native). Nothing is written to disk or to encrypted chat history. Copy if you want a dump.

## Model profiles {#model-profiles}

A **profile** is a named stack: optional routing override, chat, vision, image, edit, 3D, music, sound effects, video, TTS, STT, and voice. A profile slot overrides the chat model’s own role for that modality.

Chat lists profiles at the top of the model menu. The image panel, mic, Speak, voiceover tool, 3D tool, audio tools, and video tool use the profile slots when they are set. Video models can come from Lemonade or a configured cloud provider. If a slot is empty, they fall back to the selected chat model’s own capability or the best installed Lemonade model. The profile’s **Text-to-speech** model and **Voice** are used by Read aloud and by the `text_to_speech` voiceover tool; changing them affects new clips only.

Choose **Voice** from the list for the selected Text-to-speech provider: Kokoro voices for Lemonade (`af_sky`, `af_bella`, and other common English voices, plus OpenAI-style aliases such as `shimmer`), provider-discovered voices for xAI-style cloud TTS, or built-in OpenAI voices for OpenAI-compatible models such as `gpt-4o-mini-tts` (`coral`, `nova`, `sage`, `marin`, `cedar`, and others). **Custom voice…** accepts any voice ID or style instruction the provider supports — for example OpenMOSS voice-design descriptions. Leaving Voice on **Default** uses the provider default shown on that option (such as `alloy` for OpenAI speech models or `shimmer` for Kokoro); the effective voice is shown in the tool trace and used in the generated file name.

Create or edit profiles on Settings. Add keys and refresh models on [Cloud providers](/cloud-providers) or [Lemonade](/lemonade). Refreshing Lemonade fills blank slots on the **Lemonade** profile (chat, routing, STT, TTS, image, edit, 3D, music, sound effects, video) and selects that profile in Chat when you were not already on another stack. Pick a profile at the top of the Chat model menu.

If you pick a raw model in Chat (not a profile), you get that model plus its own tools, vision, image/edit, TTS, and STT capabilities. A profile is only needed when you want to override those roles or pin a stack across providers.

If the profile's chat model is **Lemonade Omni**, Wizionic tools (Home Assistant, notes, web search, PDFs, and connectors) are disabled for that profile. Omni uses Lemonade's server-side tools instead; use a regular chat model when you need app tools.

## Help answers {#help-answers}

Optional. The Help panel can **Ask** a chat model using only the shipped help articles.

- **Answer model** — writes the reply. Off keeps Help as browse + search.
- **Embeddings model** — optional local Ollama or Lemonade embeddings model. Builds a small index in `help_rag.db` on desktop (not your chat history). Without it, Ask still works from keyword matches.
- Changing the answer model does not rebuild the index. Changing the embeddings model or the articles does.

A cloud answer model sends the question and a few article excerpts to that provider. Browse never needs a model.

## Custom instructions {#system-prompt}

Optional extra preferences sent with every chat (tone, length, how you like answers). They cannot change Wizionic’s operating rules, tool list, or safety. The locked core (identity, workspace, tool habits, do-not-harm, no help with child sexual abuse material or planning harm to a person) is always sent; Settings shows it under **View System Prompt**.

For your name and job use **About you**. For facts to remember use **Memories**. For the wake word use **Voice**.
