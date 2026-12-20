---
id: cloud-providers
title: Cloud providers
---

# Cloud providers

Wizionic is built for local AI. You can still plug in any **OpenAI-compatible** cloud endpoint so Chat can use that vendor’s models from this device.

## Add a provider

1. Open [Cloud providers](/cloud-providers).
2. Optionally search the **Template** list. Templates come from [models.dev](https://models.dev) and fill the display name, base URL, and provider id. You can still edit them.
3. Enter the API key (and change the URL if your endpoint differs).
4. Save and **Refresh models**, then **Add** the models you want (below).

Keys stay in this app’s local key store and are never sent to models.dev.

Example for xAI / Grok: base URL `https://api.x.ai/v1`.

CometAPI image models route to their native endpoints automatically: FLUX 3.x models such as `flux-3.1-image` submit asynchronously to `POST /flux/v1/{model}` and poll `GET /flux/v1/get_result` until ready, and Gemini/Nano Banana models such as `gemini-nano-banana-3` use `POST /v1beta/models/{model}:generateContent`. Other providers and other image models keep the OpenAI-compatible `/images/generations` and `/images/edits` routes. When the active profile uses Cloud image models, Chat prefers the Cloud `generate_image`/`edit_image` tools and uses Lemonade local image tools only as a fallback if a Cloud call fails. The tool trace shows which provider and model actually produced the image.

Cloud video models work through the OpenAI-style `/v1/videos` job API (used by CometAPI for Wan, HappyWan, Flux 3 video, Seedance, Veo, MiniMax H3, and similar models): Wizionic submits `model`, `prompt`, `seconds`, `size` (default `1280x720`), and an optional `input_reference` image, polls `GET /v1/videos/{id}`, and downloads `GET /v1/videos/{id}/content` as MP4. On CometAPI, **Grok Imagine Video** uses `POST /grok/v1/videos/generations` and polls `GET /grok/v1/videos/{request_id}`; **Kling** uses the model routes `POST /text-to-video/{model}` or `POST /image-to-video/{model}` (or the Omni route), polls `GET /tasks?task_ids={id}` with a fallback to the legacy Kling task query path, and downloads the returned video URL. The generic `kling_video` alias maps to Kling 4.0. Cloud video models appear alongside Lemonade video models in the profile **Video** slot and in the Generate video dialog, Gallery **Make Video**, and the native video tool. Refresh models marks likely video models automatically; use the per-model **Video generation** toggle if a vendor name is missed.

## Models.dev metadata

[models.dev](https://models.dev) is an open catalog of model names, context windows, output limits, modalities, and pricing. Wizionic uses it to fill gaps the vendor API does not report.

- **Refresh models** uses the vendor’s model list first. models.dev fills context, output limits, tools/vision, and image/speech flags when they are missing.
- **Sync metadata** re-applies models.dev values to models you already refreshed. Your **Add** choices and capability overrides still win.
- Each matched model shows a small **models.dev** badge and its context/output size.
- Providers that are not listed on models.dev (for example CometAPI) still get model-name matching, including common reseller aliases and snapshot/date suffixes. The provider row says **name-matched N** or **not in models.dev**; unmatched rows keep `CTX 0`, which you can edit.
- The catalog is fetched through the Wizionic host when available (otherwise directly from models.dev), cached for a day, and reuses cached data when offline. Only public metadata is requested — no API key, prompt, or chat content is sent.

## Add models to your lists

Refresh lists every model the vendor exposes — often hundreds. Only models you **Add** appear in Chat, Skills, Workflows, and Settings pickers.

1. Expand a provider with **Models**.
2. Click **+** on each model you want; an **Added** badge confirms it. Use the filter box or **Added only** to find rows.
3. Click the trash can to remove a model from the pickers again.
4. Click the pencil to edit the model in the card beside the list: label, context, Chat, Tools, Vision, Image, Edit, Video, TTS, and STT.

The model list beside the edit card is resizable: drag the divider between the list and card, or double-click it to reset the width. Clicking a provider’s **Chat / Vision / Image / Edit / Video / TTS / STT** badge filters its model list to that capability; click the active badge again, or the filter chip in the toolbar, to clear it. **Refresh** updates auto-detected capabilities from the vendor list and models.dev while keeping your manual toggles and **Add** choices. A normal Refresh also repairs stale auto-detected capabilities; **Update details** additionally refreshes context/output metadata.

Refresh keeps your Add choices and capability overrides; new vendor models start un-added.

## What Chat can do

Capabilities live on the model. A model can carry several roles at once — for example an Omni model with **Chat + Vision + STT + TTS** — and appears in every picker for its roles.

- **Chat** — streaming replies, tools when enabled, and image attachments when vision is on.
- **Image / Edit** — palette and image editing when the model has those roles.
- **Video** — text-to-video and image-to-video jobs. Video-only models stay out of the Chat picker unless you also turn Chat on; choose the model in a profile’s **Video** slot or in the video dialog.
- **TTS / STT** — mic (speech-to-text) and Speak (text-to-speech) when the model has those roles. This is not a live Realtime voice session. The profile’s TTS model and Voice are also used by the `text_to_speech` voiceover tool, whose clips appear in chat and are listed under Creations → Audio while the chat exists (Save to album for a durable copy). For OpenAI speech models such as `gpt-4o-mini-tts`, the profile Voice picker lists built-in OpenAI voices (`coral`, `nova`, `sage`, `marin`, `cedar`, and others) alongside any voices reported by the provider; **Custom voice…** accepts other IDs your provider supports. Leaving Voice on Default uses the real fallback voice shown (for example `alloy`) in the trace and file name.
- **Profiles** — a profile on [Settings → Model profiles](/settings) overrides which model is used for each role. An empty slot falls back to the selected chat model’s own capability.

### What the capability toggles mean

**Refresh models** guesses flags from the vendor catalog and models.dev. They describe what the model can do, not a list of features you must enable by hand.

- **Chat** — leave on for any text model, including multi-modal models that also do speech or images.
- **Tools / Vision** — leave on for chat models that support them. They describe chat behavior, so for a pure image model (Chat off) they have no effect; image slots use only **Image** and **Edit**. You can turn them off without affecting image generation or editing.
- **Image / Edit** — image generators and editors. A combined chat+image model keeps Chat on too.
- **Video** — video generators. Leave Chat/Tools off for video-only models; the Video profile slot and video dialogs use **Video** directly.
- **TTS / STT** — models that expose a speech endpoint. Per-model speech uses the model id; provider-level `/tts` and `/stt` APIs remain available as profile slots.

You can override a wrong guess. The model card is the only place capabilities are edited.

## Hosted / proxied models

Some models on wizionic.com are called through `/api/proxy/chat` because they use a **server** key. Those requests go through the host. Prefer a user-keyed or local model when you want the bytes to stay on this machine.

## What leaves the device

- **User-keyed models:** this device → the vendor, using your key.
- **Proxied models:** this device → wizionic.com → the vendor.
- **Local Ollama/Lemonade:** this device → localhost (or the URL you set).
