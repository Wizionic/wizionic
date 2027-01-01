---
id: chat
title: Chat
---

# Chat

Type in the box and send. The selected model answers using your conversation on this device.

A reply stops when the model finishes or when it hits **Settings → Reply length** (default 16,384 new tokens). That is not the same as the model’s context window.

## Pinned chats

Use the **⋮** menu on a chat in the sidebar and choose **Pin to top**. Pinned chats stay above the unpinned list and show a pin icon. They are excluded from drag reordering, so unpinned chats only reorder among themselves. Choose **Unpin from top** to return the chat to the unpinned group. Pin state syncs with the chat.

## Searching chats

Click the magnifier icon in the **AI Chats** sidebar header to open a compact search panel. It searches chat titles and the visible messages of your regular chats on this device. Password-protected chats are skipped until unlocked in the current session. Search is local keyword matching; it does not send chat text to a model or cloud service. Click a result to open that chat and jump to—and briefly highlight—the matching message. Close the panel with the X or Escape.

## Selecting and deleting chats

Click the checklist icon in the **AI Chats** header to enter selection mode. Click chats or their checkboxes to select them, or use **Select all**. **Delete** asks once for confirmation, removes the selected conversations on this device, syncs the deletes to your other devices, and leaves you on the next remaining chat or a new chat. **Cancel** leaves selection mode without deleting anything.

Replies are rendered as Markdown, including tables. Table cells wrap to the message width, and a reply with a table widens the message column (up to 1320 px) so wide tables stay readable. The composer keeps its normal width.

When a reply used memories, a small brain chip with the count appears under it. Hover the chip for **Used N memories**; click it to expand the **Pinned** and **Recalled** chips. Memory text is resolved from your current stored entries: a deleted memory shows as **Deleted memory**, and an entry changed since the reply is marked **Edited since**.

Markdown styling follows the app theme: headings, bold text, inline code, links, and list markers use accent colors, while body text stays neutral for readability. Assistant message backgrounds always follow the app theme; the Markdown palette changes text and code colors only. Fenced code blocks that declare a language are syntax-highlighted automatically and include a **Copy** button. Pick a different Markdown palette under [Settings → Appearance](/help/settings-appearance) — three light and three dark palettes are available, and each mode remembers its own choice.

## Model menu

**Profiles** appear first in the menu when you have created any on [Settings → Model profiles](/settings). A profile is a named stack (chat + image + speech). Its slots override the chat model’s own roles.

A **raw model** (xAI, Lemonade, Ollama, …) uses the capabilities that live on that model: tools, vision, image/edit, TTS, and STT. If the model has those roles, the palette, mic, Speak, and Read aloud appear without a profile. A profile can override any role. Selecting a raw image model still means Send generates with that model.

Models are grouped by source:

- **Ollama** — `http://localhost:11434` (or the URL on the Ollama page). No API key.
- **Lemonade** — `http://localhost:13305` by default. Configure on the Lemonade page.
- **Your cloud keys** — any OpenAI-compatible provider you add on [Cloud providers](/cloud-providers).
- **Hosted / proxied** — only if the site offers them. Those requests go through wizionic.com.

If a model cannot see images, **Vision** on the selected profile can describe attachments as text first. Set it under [Settings → Model profiles](/settings).

## What the model can do

If tools appear for this chat, the model may search the web, read a URL, use notes/calendar/gallery, create PDFs, Lemonade image/speech, or connectors you enabled. It should only call tools that are listed. See [Tools](/help/tools) and [Settings → tool routing](/help/tool-routing).

The model is told which model and provider it is running on, its context window, and the tools available for the turn, so it can answer questions about itself.

**Lemonade Omni** runs its own server-side tools. Wizionic tools (Home Assistant, notes, web search, PDFs, and connectors) are disabled when Omni is the chat model, raw or inside a profile. Use a regular chat model for app tools; Omni can still generate images and speak on its own.

**Tools (N):** in the reasoning collapse is the *available* set for that turn, not what ran. `lemonade_generate_image` listed there does not mean Lemonade drew the picture.

If you selected a **cloud chat** model (e.g. Grok 4.6) and asked it to draw something, the turn should list `generate_image` (not `lemonade_generate_image`) and a line like `🎨 generate_image(xAI · grok-imagine-image)`.

A **direct** image (palette, or Send with an image model selected) never goes through that tool loop. The collapse then shows a single provenance line, for example `🎨 Image generate · xAI · grok-imagine-image`. The `save_to_gallery` tool after that is a later chat turn.

Images from Lemonade get a **Make 3D** button when a Lemonade model with the **3D** label is installed. The GLB opens in an interactive viewer; every generated model is listed under **Creations → 3D Models** as a virtual chat item while that conversation exists (use **Save to album** there to keep a durable copy). Creations tiles offer **Make 3D** in their ⋮ menu. To open the **Make it 3D** dialog explicitly, click the **Make 3D** button on an image or use **stars → Make 3D…** with an image attached. Typing a 3D request in chat (“make this image 3D”, “turn it into a 3D model”) sends it as a normal chat turn so the model can call the native `lemonade_generate_3d` tool. See [Lemonade](/help/lemonade).

Uploaded images get three small icon buttons beside the thumbnail (and in the full-size preview), each with a hover tooltip:

- **Cube — Make 3D** opens **Make it 3D** for that image.
- **Wand — Edit image** opens the image editor with that image as the source, using the active profile’s image-edit model and the same prompt, steps/CFG/size/seed/upscale controls.
- **Camera — Generate video** opens **Generate video from image** with an optional motion prompt and duration (4 seconds by default, max 20). The clip appears in chat and is listed under **Creations → Videos** while this chat exists.

The icons only use capabilities configured for the active profile; if the available video models cannot take a start image, the video icon is disabled with an explanatory tooltip. Natural-language requests also work without pasting base64: the Lemonade and cloud image-edit tools use the image’s `generation_id` from `list_recent_chat_images` or the latest uploaded/generated image in the chat. See [Lemonade](/help/lemonade) and [Cloud providers](/help/cloud-providers).

In the composer, a single **stars** button replaces the old palette and capability badges. Hovering shows `Profile supports: …`; clicking opens the modality chips for the active profile plus an **Open dialog** list: **Advanced image…**, **Generate video…**, **Make 3D…**, **Text to speech…**, **Generate music…**, and **Generate sound effect…**. With a pending image attached, the first three open the image editor with that image, image-to-video, and the 3D dialog. Without an image, **Advanced image…** opens image generation and **Generate video…** opens text-to-video; **Make 3D…** stays disabled until an image is attached. The audio and voiceover entries stay available when their model or TTS provider is configured and open the shared audio or text-to-speech dialog directly. The **+** button now opens the file picker directly.

Generated image messages use the same three creation icons plus **Download**, **Copy**, and **Save to Creations** as icon-only buttons with hover titles. In the full-size preview, each action is a separate text button: Download, Copy, Save to Creations, Make 3D, Edit image, Generate video, and Close.

Ask for a voiceover or narration — “generate a voiceover that says …” or “use the profile voice to narrate this” — and the model calls `text_to_speech`. It uses the active profile’s **Text-to-speech** provider/model and **Voice**, appears in chat with an inline player and Download button, and is listed under **Creations → Audio** while this chat exists. Changing the profile Voice affects only new clips. **stars → Text to speech…** opens a direct voiceover dialog instead: type the narration, see the active profile voice, optionally override the speaking speed (0.5–2.0), and the finished clip is added to the chat automatically. Both paths use the same profile voice and about 4,000-character limit. See [Lemonade](/help/lemonade).

Ask for music or a sound effect — “make a 30-second synthwave theme”, “sound effect of glass shattering” — and the model calls the native Lemonade audio tools. The clip appears with an inline player and is listed under **Creations → Audio** while this chat exists. **stars → Generate music…** or **Generate sound effect…** opens the shared audio dialog in that mode (you can also switch between Music and Sound effect inside it): enter a prompt, optional lyrics/vocal language for music, duration, model, and advanced steps/CFG/seed, and the finished clip is added to the chat automatically. See [Lemonade](/help/lemonade).

Ask for a video — “make a 5-second video of a cat walking” or “animate this image” — and the model calls the native video tool, which uses the profile’s **Video** model (Lemonade or a cloud provider). Or use the video icon on an uploaded image in Chat to open **Generate video from image** directly (optional motion prompt, duration 4s default/max 20). The clip appears with an inline player and is listed under **Creations → Videos** while this chat exists. See [Lemonade](/help/lemonade) and [Cloud providers](/help/cloud-providers).

**Creations → Videos**, **Audio**, and **3D Models** are hybrid views: chat-generated media comes directly from that chat’s attachments, so deleting the chat removes its unsaved items automatically. A video tile gets a preview thumbnail before you open it (older chat videos without one are backfilled on view). Choose **Save to album** on a virtual item to materialize a durable copy in a regular album; that copy survives chat deletion. Items generated from the standalone Creations video/3D dialogs are saved durably and stay alongside virtual items. Use a tile’s ⋮ → **Rename…** to rename media (including My Media images); its chat attachment label and project **Files** links update together.

## PDF documents

Ask for a PDF — "make a PDF report about…", "turn this into a PDF", "export this note as PDF" — and a tool-capable model calls `generate_pdf`. The PDF is rendered **on your device** and appears under the reply as a card with a **Download** button. Click **Save to Documents** to keep it in the device-local [Documents](/documents) library (or ask the model to save it). Headings, lists, bold/italic, code blocks, quotes, and links are supported; tables and images are not rendered yet. The file is stored encrypted with the conversation like any attachment.

## Attachments

Use **+ → Upload a file** in the chat box.

- **Markdown, plain text, and common source/config files** (`.md`, `.txt`, `.cs`, `.json`, `.py`, and similar) are decoded and sent as text with your message. Any chat model can read them — vision is not required. Large files are truncated (the first ~80,000 characters) so they fit the context window.
- **Images and PDFs** need a vision-capable model, or a profile **Vision** model that describes the file first.
- Office files (`.docx`, `.xlsx`, `.pptx`) and other binaries are not supported yet.

Attachments stay in the conversation on this device. They are not uploaded to wizionic.com unless you chose a hosted/proxied model.

## Report a response {#report}

Assistant messages have a ⋮ menu. **Report this response** opens an email to Wizionic with app version, time, and model id. It does not attach the chat. Settings has the same form for image, speech, or tool output with no single message.

## Privacy

Message bodies are encrypted before they are written to IndexedDB (browser) or SQLite (desktop). Titles in the sidebar may be stored in cleartext so the list stays fast.
