---
id: privacy-data
title: What stays on this device
---

# What stays on this device

Full legal text: [Privacy](/privacy) and [Terms](/terms).

## On this device

- Chat, notes, gallery, and calendar **content** (AES-256-GCM before write)
- Your cloud API keys (on-device key store; they can sync between your devices over WebRTC)
- Your optional Custom search URL and API key (on-device key store; they can sync like other tool credentials)
- Connector access tokens and MCP tokens
- Device-local workflows
- Agent receipts (the orchestrator’s copy of a remote skill run) and the “this device is the orchestrator” choice

## On the Wizionic host (if you have an account)

- Email, optional password hash, optional 2FA flag and phone
- A per-user encryption key so your devices can read the same data
- Presence and WebRTC signaling (not chat payloads). While Agents is in use, presence also includes the skill **names** an online device has enabled
- Encrypted agent messages between your devices. The server routes them and does not keep the skill text or the result
- Transactional email (login codes) via Brevo
- SMS codes via Twilio if you enrolled a number
- Tool-proxy and model-proxy traffic you actually trigger
- Public provider/model metadata requests to [models.dev](https://models.dev) when you open Cloud providers or refresh models. These requests contain no API key, prompt, or chat content.

## Model catalog

Provider templates and model context/capability details come from the open [models.dev](https://models.dev) catalog. Wizionic fetches it through the host when available (otherwise directly) and caches it for a day. The upstream request is a plain `GET` for public JSON; your API keys and conversations are never part of it.

## Report inappropriate content {#report-content}

Assistant messages have a ⋮ menu with **Report this response**. Settings has the same form for image, speech, browser, or Home Assistant output with no single message.

The report opens an email to daniellgoodwin@protonmail.com with app version, time, model id, and your description. It does not attach the chat or note body. Wizionic does not run a central moderation pipeline on models you run locally.

## Signed-in data

App data is stored under `u-{userId}-` on this device. Sign-in is required; there is no guest workspace.
