---
id: tools
title: Tools, MCP, and connectors
---

# Tools, MCP, and connectors

Open [Tools](/tools). Tabs: **Tools**, **Skills**, **Workflows**, **Agents**. The toolbar icon reopens the last tab you used; a first visit opens **Tools**.

## Built-in tools

Every built-in capability can be switched off under **Tools → Built-in**. A disabled tool is never offered to the model, so it cannot be called even by a skill. Home Assistant and the embedded browser are desktop-only; the web app does not list them. The desktop setup wizard asks whether you use Home Assistant before it installs local AI models; Home Assistant starts off by default.

When listed for a chat, the model may call web search, URL summarize, time, weather, and calculator. Search and summarize run through the Wizionic host so the browser does not hit CORS limits. Those requests include the query or URL you (or the model) sent.

The **Lemonade 3D** card turns image-to-3D on or off independently of Lemonade image and speech tools. It appears as **Needs setup** until a Lemonade model labeled 3D is installed. A request such as “make this image 3D” routes to that tool instead of image generation.

The **Lemonade audio** card does the same for music and sound effects. It appears as **Needs setup** until an audio-generation model (ACE-Step-Music or ThinkSound-SFX) is installed.

The **Lemonade video** card handles text-to-video and image-to-video. It appears as **Needs setup** until a Lemonade model labeled Video is installed.

Search provider settings are in **Settings → Web search**. See [Web search](/help/web-search).

`generate_pdf` creates a PDF from markdown entirely on your device — nothing is uploaded. The result appears under the reply as a downloadable card. See [Chat → PDF documents](/help/chat).

## MCP servers

Add an MCP server if you want extra tools (GitHub, Notion, and so on). Discovery is cached on the device. Tokens stay in the on-device key store.

## Connectors (OAuth)

Gmail, Google Calendar, GitHub, Notion, Stripe, and similar **app** logins. Wizionic’s client id lives on the host; **your access token stays on this device**.

Enable only what you need. The model should prefer the smallest set of tools that finishes the request.

## Skills, workflows, and agents

See [Skills, workflows, and agents](/help/skills). To run a skill on another device, see [Agents](/help/agents).
