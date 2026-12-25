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
- Your feedback receipts and your choice to share tool-calling traces (not synced)

## On the Wizionic host (if you have an account)

- Email, optional password hash, optional 2FA flag and phone
- A per-user encryption key so your devices can read the same data
- Presence and WebRTC signaling (not chat payloads). While Agents is in use, presence also includes the skill **names** an online device has enabled
- Encrypted agent messages between your devices. The server routes them and does not keep the skill text or the result
- Transactional email (login codes) via Brevo
- SMS codes via Twilio if you enrolled a number
- Tool-proxy and model-proxy traffic you actually trigger
- Optional feedback and tool-calling traces you choose to send (see [Feedback and opt-in data](#feedback)); the host forwards them to Wizionic’s collection service
- Public provider/model metadata requests to [models.dev](https://models.dev) when you open Cloud providers or refresh models. These requests contain no API key, prompt, or chat content.

## Model catalog

Provider templates and model context/capability details come from the open [models.dev](https://models.dev) catalog. Wizionic fetches it through the host when available (otherwise directly) and caches it for a day. The upstream request is a plain `GET` for public JSON; your API keys and conversations are never part of it.

## Report inappropriate content {#report-content}

Assistant messages have a ⋮ menu with **Report / feedback…**. Choose **Report inappropriate content** to send it to Wizionic. The same option is under **Settings → Advanced → Report inappropriate content** (and in the **Type** dropdown of any feedback report).

The report goes through the same opt-in collection service as bug reports and feature requests; you can choose to attach screenshots and the current chat/tool trace before sending. Wizionic does not run a central moderation pipeline on models you run locally.

## Feedback and opt-in data {#feedback}

**Settings → Privacy** has **Report a bug**, **Request a feature**, and the **Share tool-calling traces** toggle. Nothing is sent unless you choose it. The toggle and your local receipts stay on this device (not synced).

You can also open **Report / feedback…** from an assistant message’s ⋮ menu. The **Type** dropdown offers **Bug report**, **Feature request**, and **Report inappropriate content**.

### Send feedback {#feedback-reports}

The report dialog shows what will be sent before you send it: type, title, details, optional contact email, app version, platform, locale, a random install id, and the consent policy version and time. The Wizionic host forwards the report to Wizionic’s collection service. Generated models, notes, and chat history are not attached unless you choose to include chat context.

**Screenshots:** paste an image (Ctrl+V), drop images onto the dialog, or use **Add image**. Up to four screenshots are uploaded after the report is created; large images are resized/compressed first.

**Chat context:** when reporting from a chat message menu, two checkboxes are on by default:
- **Include chat transcript** attaches a text file with the visible chat messages (role, time, model, message text, and attachment names/types/sizes; no image bytes or deleted messages).
- **Include tool & model trace logs** attaches the model/stats/tool trace shown under responses for the chat. It does not include system prompts or the HTTP inspector dump.

Chat context is attached only to that report; it does not turn on the continuous **Share tool-calling traces** toggle.

### Share tool-calling traces {#training-traces}

Off by default. When on, a chat turn that actually calls tools sends your request, the tool calls (names, arguments, results), the assistant’s reply, the model id/provider, app version, platform, and a source tag.

It does **not** send the system prompt, earlier chat turns, attached files or images, or turns that did not call tools. Long messages, tool arguments, and tool results are shortened before sending. Tool results can contain whatever the tool read (a note, a web page, a calendar entry), so only turn this on if you are comfortable sharing that. The consent time and policy version are saved with each trace. Turning the toggle off stops future sharing; it does not delete traces already sent.

### Your reports {#delete-submission}

Each report you send returns a receipt stored on this device and listed under **Settings → Privacy → Your reports**. **Delete** removes that report and its uploaded screenshots/chat attachments from the collection server. Training traces are not listed individually; server admins can remove them on request. Turning off trace sharing does not delete earlier traces.

If a report matches one you already sent, Wizionic returns the existing report and does not upload duplicate screenshots or attachments.

## Signed-in data

App data is stored under `u-{userId}-` on this device. Sign-in is required; there is no guest workspace.
