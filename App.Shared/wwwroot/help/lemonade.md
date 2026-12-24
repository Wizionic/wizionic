---
id: lemonade
title: Lemonade (local AI)
---

# Lemonade (local AI)

[Lemonade Server](https://lemonade-server.ai/) is a local OpenAI-compatible server (often used on AMD). Default URL: `http://localhost:13305`.

## Install

- Desktop app: Settings → **Run setup wizard**, or install from [the Lemonade guide](https://lemonade-server.ai/docs/guide/install/).
- The setup wizard requires a real Lemonade executable (or a running process); a leftover settings folder from an uninstall is not treated as installed.
- On Windows, if Lemonade would download the NVIDIA CUDA llama.cpp package, the wizard installs and selects Vulkan instead. That CUDA package needs Windows 11 22H2 to unpack, and a failed unpack hangs the first chat. AMD ROCm and CPU-only PCs are left on Lemonade’s own choice.
- Enter the base URL (and an API key only if you set `LEMONADE_API_KEY` on the server). API keys are sent only over HTTPS to non-local servers; plain `http://` is only used for localhost.
- **Save and Test**, then **Refresh Models from Lemonade**. The URL stays saved on this device; desktop startup refreshes models from that URL instead of replacing it with `localhost`. Signing in keeps a LAN URL configured by the setup wizard.
- **Clear Base URL** empties the URL and marks Lemonade as not configured. The right-hand preview then shows a placeholder instead of trying to load `localhost`, **Refresh Models** asks for a URL, and settings sync does not restore a cleared URL from another device. A malformed URL is rejected with a message instead of being saved; a URL missing its slashes after `http:` is repaired.
- Use each model’s edit card to turn **Chat** on and review its image, speech, and other roles. Refresh fills capabilities from Lemonade labels and Omni components.
- **Context size** is filled from Lemonade’s advertised window when you Refresh models. Chat loads the model with that size (Wizionic will not leave Lemonade at the 4096 auto-load default). Save the model only if you type a different number.
- When Lemonade omits a context window, Wizionic can fill it from [models.dev](https://models.dev). Lemonade's labels and the size it reports always win.

## Browser on wizionic.com

Allow the site origin on Lemonade (CORS). Mixed content may still block `http://localhost` from HTTPS:

```
[System.Environment]::SetEnvironmentVariable("LEMONADE_ALLOWED_ORIGINS","https://wizionic.com","User")
```

The desktop app talks to Lemonade without that browser restriction.

## Models and capabilities

The model list is on the left and the edit card sits beside it, so the card stays visible even with a long list. Drag the divider between the Lemonade area and the browser to resize them; the browser starts at 50%. Double-click the divider to reset it.

Click the pencil on a model to edit it:

- **Chat** — show the model in the Chat picker.
- **Vision / Tools** — chat capabilities.
- **Image / Edit / 3D / Audio / Video / TTS / STT** — modality roles. A model can have several roles at once.
- **Omni bundle** — an Omni collection lists its planner, image, ASR, and TTS components. Speech output points at `kokoro-v1`, speech input at `Whisper-Tiny`, and image generation at the image component.

Omni runs Lemonade's server-side tools. Wizionic tools (Home Assistant, notes, web search, PDFs, and connectors) are disabled when Omni is the chat model, raw or inside a profile. Use a regular chat model for app tools; Omni can still generate images and speak on its own.

Capabilities live on the model. Selecting a raw model in Chat uses its own roles. A profile on [Settings → Model profiles](/settings) can override those roles; an empty profile slot falls back to the chat model’s capability.

## Images and speech

When those services are enabled, chat can generate or edit images. Images appear in the chat. Use **save to gallery** only if you want to keep one. The active model profile’s **Image generation** and **Image edit** slots also apply to the native image tools, so the image panel and chat use the same model. `lemonade_edit_image` (and cloud `edit_image`) can edit the latest uploaded or generated image in the chat, or an image named by `generation_id` from `list_recent_chat_images`; you never need to paste base64.

Uploaded images in chat also have three small icons — **3D**, **Edit image**, and **Generate video** — with hover explanations. **Edit image** opens the same image panel with that image as the source; **Generate video** opens a short image-to-video dialog using a supporting Lemonade or cloud video model (for example an LTX image-to-video model or a cloud Wan model) and lists the clip under **Creations → Videos** while the chat exists (Save to album there for a durable copy). Generated image cards use the same three icons plus icon-only **Download**, **Copy**, and **Save to Creations**, and the full-size image preview shows each of those as its own text button. The composer’s single capabilities button lists the profile’s modalities and opens the Advanced image, Generate video, Make 3D, Text to speech, Generate music, and Generate sound effect dialogs; see [Chat](/help/chat).

For voiceovers and narration, select a **Text-to-speech** model and a **Voice** in the active model profile — a Lemonade TTS model such as Kokoro (`kokoro-v1`, voices like `af_sky`) or a configured cloud TTS provider. For a Kokoro model the Voice picker lists common Kokoro voices (for example `af_sky`, `af_bella`, `bf_emma`) and OpenAI-style aliases such as `shimmer`; choose **Custom voice…** for another Kokoro voice ID. Other Lemonade TTS models such as OpenMOSS use a free-text voice or style instruction. Ask for a voiceover: “Use the profile voice to generate a voiceover that says …”. The model calls `text_to_speech`, which uses that profile’s model and Voice (never a voice chosen by the model), so clips generated from the same profile keep a consistent voice for video editing. The clip appears in chat with a player and download button and is listed under **Creations → Audio** while this chat exists (Save to album there for a durable copy). WAV is requested when the provider supports it; if the provider returns MP3, the file is saved and downloaded as MP3. Each clip covers up to about 4,000 characters — split a longer script into shorter clips with the same profile voice. **Read aloud** uses the same profile TTS model and Voice. The composer’s **stars → Text to speech…** opens a direct voiceover dialog with the active profile’s provider/model/Voice shown, a 0.5–2.0 speed override, and the finished clip added to the chat automatically. Voiceovers have their own **Text to speech** toggle under **Tools → Built-in**; skills can list `Speech` or `text_to_speech` in `allowed-tools`. The actual file name (including the effective voice) is reported by the tool and shown under the player; refer to that name rather than an internal artifact id.

For an Omni collection, Lemonade can also return spoken audio inside the reply. Wizionic extracts that audio and shows it with the message.

## Music and sound effects

When Lemonade has a model labeled **Audio** (for example ACE-Step-Music for music, ThinkSound-SFX for sound effects, or MOSS-SoundEffect), chat can generate original audio. Ask for music — “make a 30-second synthwave theme”, “write a short jingle”, or “compose background music” — and the model calls `lemonade_generate_music`. Add lyrics with `[verse]` / `[chorus]` tags for vocals, or leave them out for an instrumental. Ask for a sound effect or ambience — “glass shattering on a stone floor”, “sci-fi door opening” — and it calls `lemonade_generate_sound_effect`.

The clip appears in chat with an inline player and a download button, and is listed under **Creations → Audio** while this chat exists (Save to album there for a durable copy). Music defaults to 30 seconds and caps at 180; sound effects default to 5 seconds and cap at 30. Generation runs on the GPU; vocal tracks take longer than instrumentals. The composer’s **stars → Generate music…** and **Generate sound effect…** open a shared audio dialog in that mode (with a Music/Sound effect toggle inside): enter a prompt, optional lyrics/language, duration, model, and advanced steps/CFG/seed, and the finished clip is added to the chat automatically. Audio is its own **Lemonade audio** toggle under **Tools → Built-in**, and a skill can list `LemonadeAudio`, `lemonade_generate_music`, or `lemonade_generate_sound_effect` in `allowed-tools`. The active model profile can pin a **Music** model and a **Sound effects** model; empty slots auto-pick the best installed audio model.

These tools generate new audio. “Play music” or “turn the music down” stays a Home Assistant media command.

## Video

When Lemonade has a model labeled **Video** (for example Wan2.1-T2V or an image-to-video model), chat can generate a short clip. Ask for a video — “make a 5-second video of a cat walking through tall grass” — for text-to-video. Ask to animate an image — “animate this image” or “turn this into a video” — and the tool uses the latest chat image when the model supports image-to-video. Uploaded images in chat also have a video icon that opens **Generate video from image** for that exact image, with an optional motion prompt and duration. In **Creations**, an image tile’s ⋮ menu offers **Make Video** for the same image-to-video dialog. The clip appears in chat with an inline player and a download button, and is listed under **Creations → Videos** while this chat exists (Save to album there for a durable copy).

Only models that Lemonade reports with the **Video** or **image-to-video** label are used. A custom chat GGUF whose name happens to contain “Wan” or “Animate” is not a video model, even if it loads through `/v1/chat/completions`. Install a video model through Lemonade’s supported video backend, and update Lemonade if `/v1/videos` is missing.

Cloud video models are selected the same way: add a video model in [Cloud providers](/cloud-providers), turn on **Video generation** for it, and choose `Provider · Model` in the profile’s **Video** slot or in the video dialog. Cloud jobs use the same text-to-video, image-to-video, progress/cancel, poster, chat attachment, and Creations → Videos flow; cloud clips download as MP4 and default to `1280x720`.

Video generation runs as a Lemonade or cloud job and can take minutes; Lemonade jobs are GPU-heavy. The active model profile can pin a **Video** model; an empty slot uses the first installed Lemonade video model, then the first added cloud video model. A video request is routed to the video tool, not image generation or playback.

## Make it 3D

When Lemonade has a model labeled **3D** (for example TRELLIS-3D or TheNoise/Hunyuan3D), images in chat show a **Make 3D** button. Uploaded chat images have a **3D** button beside the thumbnail, and the full-size image preview also offers **Make 3D**. Creations tiles offer **Make 3D** in their ⋮ menu. The mesh is reconstructed locally from that image. TRELLIS returns a textured GLB; TheNoise returns geometry (and can return STL/OBJ from its API).

The result appears in an interactive viewer — drag to orbit, scroll to zoom. **Download** the GLB, or **Add to chat** to keep it with the conversation. Every generated model in chat is added to the transcript and listed under **Creations → 3D Models** as a virtual chat item while that chat exists; use **Save to album** there for a durable copy. The 3D Models tiles show a **3D** badge and open the same interactive viewer. A model generated from the standalone Creations 3D dialog is saved durably and stays after any chat is deleted. In a **project chat**, a model produced by the dialog is added to the transcript automatically (and linked under **Files**), with a **Model reasoning / tool calls** entry recording the model, source image, resolution/background/UV/seed, duration, and where it was saved. 3D reconstruction runs on the GPU and can take minutes; if no 3D model is installed, install one in Lemonade and refresh models here. The active model profile can pin a **3D model**; an empty slot auto-picks the first installed 3D model.

Use the **Make 3D** button on an image, the image preview, or the composer’s **stars → Make 3D…** when an image is attached to open the **Make it 3D** dialog and pick the model and options before it runs. Typing a 3D request in chat — “make this image 3D”, “turn it into a 3D model”, or “export a GLB” — sends it as a normal chat turn; when a source image is in the conversation, the model calls the native `lemonade_generate_3d` tool (the same tool used for compound prompts or when the chat has no image yet). That tool uses the most recent image in the conversation (including an upload) or a `generation_id` from an earlier image tool, and its defaults match the dialog: TRELLIS resolution 512, model-default background and UV atlas, random seed. If the chat has no image and you include a description, the tool can generate a source image first. The result is shown in the same viewer and listed under **Creations → 3D Models** while that chat exists (Save to album for a durable copy). 3D has its own **Lemonade 3D** toggle under **Tools → Built-in**; a skill can list `Lemonade3D` or `lemonade_generate_3d` in `allowed-tools`. A 3D request is routed to Lemonade 3D, not Cloud images.

For a cleaner mesh from a photo, set **Background** to **BiRefNet** in Advanced options. A seed makes a good result reproducible; leave it blank for random. Higher resolution adds detail but takes longer.

## What leaves the device

Requests go to your Lemonade URL. They are not sent to wizionic.com unless you pick a hosted/proxied model instead.
