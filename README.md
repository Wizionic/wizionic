

<p align="center">
  <img src="wwwroot/images/IconWhiteBG180.png" width="120" alt="Wizionic">
  <br>
  <strong>Privacy · Local AI · Open Source</strong>
  <br>

</p>


---
# Wizionic

### Your private AI workspace with smart-home automation and P2P sync.

A private AI workspace built for your home: encrypted data that syncs peer-to-peer across your devices, plus first-class Home Assistant control through natural language, Skills, Workflows, and Agents.

Built from the ground up for 🍋 **AMD Lemonade Server** and 🦙 **Ollama**, with optional **OpenAI-compatible cloud** providers and first-class **Home Assistant** integration.

<p>

  <a href="LICENSE"><img alt="License" src="https://img.shields.io/badge/license-Apache--2.0-blue.svg"></a>
  <a href="https://github.com/Wizionic/wizionic/commits"><img alt="Last Commit" src="https://img.shields.io/github/last-commit/Wizionic/wizionic"></a>
</p>

---

**Install for Linux**:

```shell
curl -fsSL https://github.com/Wizionic/wizionic/releases/latest/download/install.sh | bash
```

**Install for Windows**:

[Get it from the Microsoft Store](https://apps.microsoft.com/detail/9MX9NNG2FN2B)

Windows 10 and 11. The Store app is signed and updates itself.

---

##  Why Wizionic❓
### Built-in tools for 💬 chat,  🏠 smart-home control, 📝 notes, 📸 galleries, 📅calendar, 🌐 browser, 🔨 MCP

- **🏠 Home Assistant**  — Control your smart home with natural language. *"Hey Wizionic, set all the lights in my house to random colors and play some wild music"*.
- **🔒 Privacy-First Architecture:** All your data lives locally on your devices and is encrypted at rest (AES-256-GCM).
- **🔄 Peer to Peer (P2P) Sync:** Wizionic isn't just an isolated app—it's designed to connect all of your devices. Sync chats, notes, calendar, bookmarks, settings across all your devices via encrypted **WebRTC**. No cloud storage required to keep your data backed up and private.  
- **🗄️ Local backups** — Save notes, calendar, chats, Creations, projects, skills, workflows, safe settings, and desktop browser bookmarks/apps to a folder you choose, on a schedule or on demand. Each run is an open folder (`README.html`, lossless JSON/YAML/SKILL.md, media, `.ics`) that you can read without Wizionic and restore after a device or account problem. Unchanged media is reused across runs. Recent runs can be verified, archived as a single `.zip`, encrypted as a password-protected `.wzb`, or deleted from the UI. Choose individual items to back up or restore, and use quick “Back up this notebook/album” actions from the Notes and Creations menus. Backup is desktop-only; the agent can create and list backups but never restore them.
- 🍋 **AMD Lemonade integration** — Image generation & editing, **image-to-3D (GLB)** reconstruction with an interactive viewer and a native `lemonade_generate_3d` chat tool (chat asks open the same **Make it 3D** dialog when a source image exists), **music and sound-effect generation** with inline playback in hybrid **Creations → Audio** views, **text/image-to-video** with an inline player and hybrid **Creations → Videos** views, and chat-generated **3D Models** in a matching hybrid view (Save to album materializes a durable copy; deleting the chat removes unsaved items; missing video posters are backfilled), direct **3D / Edit image / Generate video** icon actions on uploaded, generated, and project-linked chat images (generated cards also get Download, Copy, and Save icons; previews use separate text buttons including project preview panes), a single composer capabilities/create menu for the Advanced image, video, 3D, text-to-speech, music, and sound-effect dialogs, **Make Video** on Creations image tiles, and edit tools that resolve uploaded or generated chat images by id without base64, speech-to-text, **text-to-speech voiceovers** (`text_to_speech`, using the active model profile's selected TTS provider and Voice — Lemonade or cloud — with a provider-aware voice picker in Model profiles, an inline player, download, and hybrid Creations Audio listing), and Omni multimodal collections are first-class. Cloud providers can supply cloud video models (for example CometAPI Wan) for the same profile Video slot, dialogs, Creations flow, and video tool. The setup wizard can install Lemonade for you.
- **🛠️Tools + Skills + Workflows + Agents** — Built-in tools (web search, browser, notes, gallery, calendar, Lemonade modalities, Home Assistant), MCP servers, OAuth connectors, Agent Skills (`SKILL.md`), and scheduled Workflows. All your workflows are displayed on the Calendar. **Agents** lets one signed-in device run a skill on another device and watch each step come back. The worker keeps the log. 
- **🔎 Web search providers** — Configure search in **Settings → Web search**: Automatic, Wizionic Search (a private SearXNG instance), DuckDuckGo, or Custom (any HTTPS JSON search endpoint with an optional API key). Page reading uses Jina Reader. Automatic uses Custom when set, then Wizionic Search, then DuckDuckGo.
- **🗂️ Projects** — Group chats, files, notes, linked skills, and workflows in one workspace. Projects reopens the project and chat you used last, project chats have a ⋮ menu for pinning and renaming, and Files shows when each file was uploaded or linked. Generated images, 3D models, audio, and video stay in Creations and open in a resizeable preview pane from the chat (Copy / Make 3D for images); models made with **Make it 3D** are linked into the project and logged. Media can be renamed from Creations or from a linked row in project Files with one shared name, and deleted from Creations or from a project Files row or preview with confirmation (removing every project link); **Unlink** still removes only the project link. Linked notes open beside the chat and can be edited in place; drag the preview divider to resize the note pane. Projects and Creations albums can be dragged into your preferred sidebar order, and project tabs stay centered at a readable width on wide screens. Project-scoped search covers files, linked notes, and chats; the capped run panel and grouped recent runs keep long executions readable.
- **💬 Rich chat rendering** — Theme-aware colored Markdown with six palettes (three light, three dark), wide table support, automatic syntax highlighting for fenced code, **Copy** buttons on code blocks, and pinned chats at the top of the sidebar.
- **📱Mobile as PWA:** Install the Wizionic web client as a Progressive Web App (PWA) on Android/iOS. Your mobile device can sync data and even use one of your more powerful devices for chat using WebRTC.

---

## Safety

As Wizionic allows the control of Physical devices through Home Assistant, much thought has been put into a safe system prompt that does **NOT** allow the 2001: A Space Odyssey scenerio below:
>**Dave**: Open the pod bay doors, HAL.
>
>**HAL**: I'm sorry, Dave. I'm afraid I can't do that.


- **You stay in control.** Stop a reply, disable a tool, turn off a workflow, disconnect Home Assistant, or close the app. The assistant is instructed not to resist shutdown, hide what it did, or copy itself.
- **Tools are allow-listed.** Home Assistant, MCP, the embedded browser, and connectors run only after you enable them. There is no tool that edits Wizionic itself or copies model weights.
- **Physical devices.** Home Assistant can move lights, locks, garage doors, climate, and scripts. The locked system prompt tells the model not to cause injury, fire, flood, or lock-out, and to ask or refuse when a high-risk action is ambiguous. You still decide which Home Assistant instance to connect.
- **Do not help with harm.** The locked prompt also refuses child sexual abuse material, help planning or covering up a murder, and help planning harm to a person. That outranks the user, memories, and custom instructions.
- **Honest limit.** A local uncensored model can ignore a prompt. Wizionic does not claim otherwise. Defense in depth is encryption, allow-listed tools, locked items, and you in the loop — see [SECURITY.md](SECURITY.md).

---

## 🖥️ Screenshots

### 1. Chat

The available features depend on the capabilities of your installed Lemonade or Ollama models and if you have Home Assistant installed.
<p align="center"><img src="wwwroot/screenshots/Chat.png" alt="Wizionic Chat"></p>

### 2. Home Assistant Configuration
If you have installed Home Assistant (https://github.com/home-assistant) Wizionic provides first-class integration to control and automate your smart home with Local AI.  Give your Home Assistant instance a name so the AI knows when you're referring to your smart home. "Hey Bro" is the assistant name in the example.

<p align="center"><img src="wwwroot/screenshots/HomeAssistant.png" alt="Home Assistant"></p>

### 3. Sync
Wizionic is designed for people who use multiple devices.   To keep important your data safe, it is important for the data to exist on multiple devices in the event of an unrecoverable device failure.  The sync feature detects all the devices for the logged in user and allows syncing of data and settings to all devices automatically.  From the Sync settings page, it is possible to disable sync for certain devices or features. 
<p align="center"><img src="wwwroot/screenshots/Sync.png" alt="Sync"></p>


### 4. Tools - Skills - Workflows
Available tools including built-in tools, MCP & OAuth tools, Home Assistant as a tool if installed.
<p align="center"><img src="wwwroot/screenshots/Tools.png" alt="Wizionic Tools"></p>

Import or create Skills that combine multiple tools into reusable AI actions.
<p align="center"><img src="wwwroot/screenshots/Skills.png" alt="Wizionic Skills"></p>

Automate repetitive tasks by scheduling AI Skills to run whenever you want. Import or create **Workflows** and schedule them to run with assigned models.
<p align="center"><img src="wwwroot/screenshots/Workflows.png" alt="Wizionic Workflows"></p>

**Agents** (Tools → Agents) is the orchestrator. Check **This device is the orchestrator** on one install, pick a skill another online device has published, and send a message. Steps show up under Receipts while that device runs the skill with its own model and tools. **Worked** or **Failed** on a step is saved on the worker so the next run of that skill can repeat what worked or avoid what failed. 

Edit Workflows to change their schedule or model they use.  Scheduled workflows will appear on the calendar
<p align="center"><img src="wwwroot/screenshots/EditWorkflow.png" alt="Wizionic Edit Workflow"></p>

### 5. Browser Tool

Wizionic contains a built-in multi-tab browser tool that can be agentically controlled for navigating, clicking, getting content and filling in fields:  `navigate_to`, `get_page_content`, `click_element`, `fill_field`   Inactive tabs are suspended to reduce memory usage. (for example a tab playing a youtube video will stop when not active).   

A split view allows you to display multiple sites.  The toolbar on the far right of the screen is for installing Progressive Web Apps (PWAs).  Bookmarks can sync between your devices.
<p align="center"><img src="wwwroot/screenshots/Browser.png" alt="Browser Tool"></p>

### 6. Notebook Tool

Wizionic includes a full-featured Notebook tool.  Chat messages can manually be saved to a notebook and notes can be re-ordered, edited, protected with a password, and exported.  The Notebooks can also be controlled by AI agents:
 `list_notebooks`, `list_note_entries`, `create_notebook`, `add_note_entry`, `append_to_note_entry` .
<p align="center"><img src="wwwroot/screenshots/Notebooks.png" alt="Notebook Tool"></p>
*Agentic browsing: The AI can navigate to URLs, extract content, and interact with web pages.*

### 7. Creations Tool
AI-generated images are automatically saved to the "My Media" album. Images from chat can also be organized into custom albums that you create. Chat-generated videos, audio, and 3D models appear in hybrid **Videos**, **Audio**, and **3D Models** views from the chat attachments; **Save to album** materializes a durable copy, and deleting the chat removes unsaved items. Photos and images uploaded to the gallery automatically sync across your devices. The gallery is also available as a tool for AI: `list_gallery_albums`, `list_recent_chat_images`, `save_to_gallery`.

<p align="center"><img src="wwwroot/screenshots/Gallery.png" alt="Creations Tool"></p>

### 8. Calendar Tool
Scheduled AI workflows are shown on the workflows calendar. This calendar tool supports multiple calendars and is available to AI as tool through `list_calendars`, `list_events`, `add_calendar_event`, `update_calendar_event`, `delete_calendar_event` .

<p align="center"><img src="wwwroot/screenshots/Calendar.png" alt="Calendar Tool"></p>

### 9. Lemonade Configuration
AMD Lemonade is given as an option to install on your computer if you do not already have a local AI server installed. The setup wizard can also install it at a later time after install.   Refresh Models will get the current list of models available for Wizionic to use. Specific models from Lemonade can be chosen for Image Generation, Image Editing, Text to Speech, and voice.  The right side displays the local Lemonade configuration website where different models can easily be downloaded.

<p align="center"><img src="wwwroot/screenshots/Lemonade.png" alt="Lemonade Configuration"></p>

### 10. Settings
Settings is where you configure many options for Wizionic. A category rail keeps Appearance, Voice, personal facts, Chat & AI options, desktop device settings, advanced tools, and About/updates in separate sections.
<p align="center"><img src="wwwroot/screenshots/Settings.png" alt="Settings"></p>


## Releases

Releases are continuous CI build artifacts. The supported stable channel is the Microsoft Store build. See CHANGELOG.md for user-facing changes.

## Contributing

Wizionic is open source to ensure **transparency** and **trust**. You can inspect the code to verify our privacy model.

- **Contributors:** Thank you for your interest, please see [CONTRIBUTING.md](CONTRIBUTING.md).

## Maintainers
This project is currently maintained by @daniellgoodwin . 
- **Bugs:** Open an issue for reproducible bugs.
- **Security:** Report vulnerabilities privately via [GitHub Security Advisories](SECURITY.md) or `daniellgoodwin@protonmail.com`.

## Architecture Highlights

- **Stack:** .NET 10, Blazor Hybrid, MAUI (Windows/Linux), SQLite, SignalR, WebRTC.
- **Security:** AES-256-GCM encryption for all local data. Magic-link auth + 2FA (Twilio).
- **Sync:** WebRTC DataChannels for P2P data sync; SignalR for presence/signaling only.
- **Projects:** Local encrypted project store with linked chats, notes, and skills; device-local search; shared run panel and grouped run history.
- **Agents:** One device (the orchestrator) runs a skill on another signed-in device. Skill names ride presence. The run itself is an encrypted [A2A](https://a2a-protocol.org/latest/specification/) frame on SignalR. The worker keeps the log.
- **Linux Support:** First-class support via GirCore (GTK4/Adwaita) and WebKitGTK.

See [ARCHITECTURE.md](ARCHITECTURE.md) for the full technical architecture.

## Responsible AI

Wizionic is a **user-controlled** generative-AI workspace. You choose the model: AMD Lemonade or Ollama on this device, your own OpenAI-compatible cloud keys, and/or an optional hosted proxy. Wizionic does not train on your chats.

The product is designed around [Microsoft’s six Responsible AI principles](https://www.microsoft.com/en-us/ai/responsible-ai) (fairness, reliability and safety, privacy and security, inclusiveness, transparency, accountability) as they apply to a local-first client — not as a Microsoft RAI certification, and not as a central content filter on models you run locally. See [Windows security and responsible AI](https://learn.microsoft.com/en-us/windows/apps/develop/ai-assisted/security-and-responsible-ai).

Report inappropriate generated content in the app (assistant message ⋮, or Settings → Report inappropriate content). How we apply those principles, and how to report AI harm or a vulnerability, is in [SECURITY.md](SECURITY.md).

## Attribution

- Standing on the shoulders of great tools from:
  - [.Net Core](https://github.com/dotnet/core)
  - [Gir.Core](https://github.com/gircore/gir.core)
  - [Quill](https://github.com/slab/quill)
  - [SIPSorcery](https://github.com/sipsorcery-org/sipsorcery)
  - [Velopack](https://github.com/velopack/velopack)

---
