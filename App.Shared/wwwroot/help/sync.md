---
id: sync
title: Devices and sync
---

# Devices and sync

Signed-in devices see each other through the Wizionic server (presence only). **File contents move peer-to-peer over WebRTC**, encrypted. The server does not store your chats or notes.

## Use it

1. Sign in on each device with the same account.
2. Open [Devices & Sync](/sync). You should see the other device.
3. Choose what to sync (chats, notes, gallery, calendar, selected settings).
4. Pick a peer and sync. Only changed items are sent.

Settings sync is additive for local AI servers: a peer's Lemonade/Ollama URL, key, and model list are applied only when both devices point at the same non-local server. An empty peer value never clears your local API key, model list, or profile slots.

On Windows and Linux desktop, close-to-tray keeps this device online so other devices can still sync until you Quit.

**Forget** on an offline row hides a leftover device (for example after a reinstall). It comes back if that device signs in again.

First-time copy of notes between a dorm network and a home PC often needs the same Wi‑Fi (or copying `wizionic_local.db`). Presence (green dots) can work while WebRTC cannot. Across the internet, sync may use a short-lived TURN relay from the login server when a direct path fails.

## Login server (desktop)

The desktop app can use wizionic.com or a **Home Server**. On the PC that hosts it, Login server is `http://localhost:5150`. Other devices must use the network URL from that PC’s Settings → Home Server (not localhost). Pointing at the wrong host is a common reason 2FA or new APIs “do not exist.”

## AI server

A device with Ollama or Lemonade can serve as the AI backend for another peer over a dedicated data channel. Pick that on the Sync page.

## Agents

Running a skill on another device is separate from sync. See [Agents](/help/agents). Notes and chats still move only over WebRTC. Agent messages are encrypted and sent through the login server to that one device. The server does not keep the skill text or the result.

## What the server sees

Presence, WebRTC signaling (offers, answers, ICE). Not message or note bodies.
