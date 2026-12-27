---
id: tools
title: Tools, MCP, and connectors
---

# Tools, MCP, and connectors

Open [Tools](/tools). Tabs: **Tools**, **Skills**, **Workflows**, **Agents**. The toolbar icon reopens the last tab you used; a first visit opens **Tools**.

## Built-in tools {#built-in}

Each built-in tool has one of three states under **Tools → Built-in**:

- **Always** — available in every chat. Best for tools you reach for constantly, such as search, time, or weather. It costs a little prompt space on every turn, so keep this list short.
- **Auto** — added only when a question needs it. This is the default, and it is what keeps small local models fast.
- **Off** — never offered. The assistant will say the tool is turned off rather than acting as if it failed.

A card that shows **Needs setup** keeps its saved state, but the tool has no model or connection behind it yet — for example Cloud images without a provider key, or Home Assistant before it is configured. Setting it to **Always** does not install anything.

Web search, Summarize URL, Weather, Time, Calculator, and Create skills start as **Always**, so a misrouted question cannot take search or skill authoring away. Everything else starts as **Auto**; Home Assistant and the embedded browser are desktop-only, and the desktop setup wizard asks whether you use Home Assistant before it installs local AI models (it starts off by default). Pins are stored on this device and are not synced.

When listed for a chat, the model may call web search, URL summarize, time, weather, and calculator. Search and summarize run through the Wizionic host so the browser does not hit CORS limits. Those requests include the query or URL you (or the model) sent.

Groups that are **Auto** are not all sent every turn. If a turn needs one that was not loaded, the model can load it by name instead of answering that the capability is missing; the tool trace shows the load.

The **Lemonade 3D** card turns image-to-3D on or off independently of Lemonade image tools and **Text to speech**. It appears as **Needs setup** until a Lemonade model labeled 3D is installed. A request such as “make this image 3D” routes to that tool instead of image generation. Typed 3D requests are sent as normal chat turns; use the **Make 3D** buttons or **stars → Make 3D…** to open the Make it 3D dialog with its model and options.

The **Lemonade audio** card does the same for music and sound effects. It appears as **Needs setup** until an audio-generation model (ACE-Step-Music or ThinkSound-SFX) is installed.

The **Text to speech** card generates voiceover and narration clips from text using the active profile’s Text-to-speech provider, model, and Voice. It appears as **Needs setup** until a TTS provider/model is available. Clips are shown in chat and listed under **Creations → Audio** while that chat exists; use **Save to album** in Creations to keep a durable copy.

The **Lemonade video** card handles text-to-video and image-to-video. It appears as **Needs setup** until a Lemonade model labeled Video is installed.

Search provider settings are in **Settings → Web search**. See [Web search](/help/web-search).

`generate_pdf` creates a PDF from markdown entirely on your device — nothing is uploaded. The result appears under the reply as a downloadable card. See [Chat → PDF documents](/help/chat).

## MCP servers

Add an MCP server if you want extra tools (GitHub, Notion, and so on). Discovery is cached on the device. Tokens stay in the on-device key store.

## Connectors (OAuth)

Gmail, Google Calendar, GitHub, Notion, Stripe, and similar **app** logins. Wizionic’s client id lives on the host; **your access token stays on this device**.

Keep Wizionic signed in while connecting. If a connection fails, sign in again and retry from Tools.

Enable only what you need. The model should prefer the smallest set of tools that finishes the request.

## Skills, workflows, and agents

See [Skills, workflows, and agents](/help/skills). To run a skill on another device, see [Agents](/help/agents).
