

<p align="center">
  <img src="wwwroot/images/IconWhiteBG180.png" width="120" alt="Wizionic">
  <br>
  <strong>Private · Local · Open Source</strong>
  <br>

</p>


---
# Wizionic <sup>
*(pronounced wiz-eye-onic)*
### Your AI workspace for media creation, smart-home automation and P2P sync between devices.

A private and secure AI workspace built for your home: encrypted data that syncs peer-to-peer across your devices.  Wizionic brings together local multimodal AI—including STT, TTS, audio FX, music, image, video, and 3D generation—alongside first-class Home Assistant control via natural language, Skills, Workflows, and Agents.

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

- **🔒 Private by design** — Your content stays encrypted on your devices and syncs directly between them. No Wizionic cloud storage is required.
- **✉️ Optional feedback** — Report a bug or request a feature (with screenshots and optional chat/tool trace) from chat or Settings, and opt in to share tool-calling traces that help improve Wizionic. Nothing is sent unless you choose it.
- **🔄 Peer-to-peer sync** — Keep chats, notes, calendar, Creations, projects, Skills, installed Tools, and safe settings in step across your devices. Workflows stay local to the device where they are scheduled.
- **🏠 Home Assistant** — Control your smart home with natural language. *"Hey Wizionic, set all the lights in my house to random colors and play some wild music"*.
- **✨ Local AI that creates** — Chat with models on your own computer through **AMD Lemonade** or **Ollama**, or bring your own OpenAI-compatible cloud provider. Generate and edit images, create video from text or a source image, build 3D models from images, compose music and sound effects, and create spoken voiceovers. Vision, speech-to-text, and voice conversations are supported too.
- **🎨 Creations** — A private gallery for generated and uploaded media: images, video, 3D models, audio, and media shared with projects. Preview videos, audio, and interactive 3D models in place, organize items into albums, and save chat-only creations to keep them.
- **🧩 Projects** — Bring chats, files, linked notes, Skills, Workflows, and generated media together around a goal. Project context stays available to the AI, related media and notes open beside the conversation, and search covers the whole project.
- **🧠 Memories** — opt in and Wizionic can learn durable preferences, projects, and details from chats, then recall the relevant ones later. Merge duplicates and supersede stale facts with your active model (manual or opt-in automatic), keep projects on their own memories when you turn account memories off, and inspect the memories used under each reply. Review, edit, pin, or delete every memory, keep sensitive topics off, copy or export memories for another AI, and import memories from elsewhere. Memories stay encrypted on your devices.
- **🛠️ Tools + Skills + Workflows + Agents** — Extend chat with built-in tools, MCP servers, OAuth connectors, and Home Assistant. Turn repeatable procedures into reusable Skills, schedule them as Workflows on the calendar, and use Agents to run a skill on another signed-in device with progress and results coming back.
- **🔎 Web search** — Choose Automatic, private Wizionic Search, DuckDuckGo, or your own compatible search endpoint. Pages can be read and summarized in chat.
- **💬 Chat** — Search old conversations, select and clean up chats in bulk, pin important chats, and render theme-aware Markdown, tables, syntax-highlighted code, and copyable code blocks. Each turn tells the model which model, provider, context, and tools it is using so it can answer questions about itself.
- **📝 Notes** — Write rich-text notebooks with per-entry paper colors and an optional two-column entry view, search across them or ask questions about them with your chosen model, dictate or record on desktop, protect notebooks with your account password, and link notes into projects.
- **🌐 Browser** — A built-in multi-tab browser with split view, bookmarks, and installable web apps. The AI can optionally navigate, read pages, click elements, and fill forms for you.
- **🗄️ Local backups** — Save notes, calendar, chats, Creations, projects, Skills, Workflows, and safe settings to a folder you control, on demand or on a schedule. Backups are readable without Wizionic, can be restored selectively, and can be archived as a `.zip` or encrypted `.wzb`. Backup is desktop-only.
- **📱 Mobile as a PWA** — Install the Wizionic web client on Android or iOS. Your phone can sync your data and use one of your more powerful devices for AI chat.

---

## 🖥️ Screenshots

### 1. Chat

The available features depend on the capabilities of your installed Lemonade or Ollama models and if you have Home Assistant installed.
<p align="center"><img src="wwwroot/screenshots/Chat.png" alt="Wizionic Chat"></p>

### 2. Creations Tool

Organize generated and uploaded images, video, 3D models, music, sound effects, and voiceovers into albums and preview them in place. Media stays in Creations and can be opened alongside project chats. Eligible media syncs across your devices.
<p align="center"><img src="wwwroot/screenshots/Gallery.png" alt="Creations Tool"></p>

### 3. Home Assistant Configuration
If you have installed Home Assistant (https://github.com/home-assistant) Wizionic provides first-class integration to control and automate your smart home with Local AI.  Give your Home Assistant instance a name so the AI knows when you're referring to your smart home. "Hey Bro" is the assistant name in the example.

<p align="center"><img src="wwwroot/screenshots/HomeAssistant.png" alt="Home Assistant"></p>

### 4. Sync
Wizionic is designed for people who use multiple devices.   To keep important your data safe, it is important for the data to exist on multiple devices in the event of an unrecoverable device failure.  The sync feature detects all the devices for the logged in user and allows syncing of data and settings to all devices automatically.  From the Sync settings page, it is possible to disable sync for certain devices or features. 
<p align="center"><img src="wwwroot/screenshots/Sync.png" alt="Sync"></p>


### 5. Tools - Skills - Workflows - Agents
Available tools including built-in tools, MCP & OAuth tools, Home Assistant as a tool if installed.
<p align="center"><img src="wwwroot/screenshots/Tools.png" alt="Wizionic Tools"></p>

Import or create Skills that combine multiple tools into reusable AI actions.
<p align="center"><img src="wwwroot/screenshots/Skills.png" alt="Wizionic Skills"></p>

Automate repetitive tasks by scheduling AI Skills to run whenever you want. Import or create **Workflows** and schedule them to run with assigned models.
<p align="center"><img src="wwwroot/screenshots/Workflows.png" alt="Wizionic Workflows"></p>

**Agents** (Tools → Agents) lets one signed-in device ask another online device to run a skill with its own model and tools. Progress streams back as steps, and receipts show what succeeded or failed so later runs can build on it.

Edit Workflows to change their schedule or model they use.  Scheduled workflows will appear on the calendar
<p align="center"><img src="wwwroot/screenshots/EditWorkflow.png" alt="Wizionic Edit Workflow"></p>

### 6. Browser Tool

Wizionic includes a built-in multi-tab browser that can optionally be controlled by the AI to navigate, read page content, click elements, and fill in fields. Background tabs are suspended to save memory.

A split view lets you display multiple sites, and the right-hand toolbar can pin sites and install Progressive Web Apps (PWAs). Bookmarks stay in sync across your devices.
<p align="center"><img src="wwwroot/screenshots/Browser.png" alt="Browser Tool"></p>

### 7. Notebook Tool

Wizionic includes full-featured encrypted notebooks. Chat messages can be saved to notebooks, entries can be reordered, edited with rich text, protected with a password, searched, summarized with AI, and exported. Notes can also be linked into projects.
<p align="center"><img src="wwwroot/screenshots/Notebooks.png" alt="Notebook Tool"></p>

### 8. Calendar Tool

Scheduled Workflows appear on the calendar. The calendar supports multiple calendars and is available to the AI for listing, adding, updating, and removing events.
<p align="center"><img src="wwwroot/screenshots/Calendar.png" alt="Calendar Tool"></p>

### 9. Lemonade Configuration
AMD Lemonade is given as an option to install on your computer if you do not already have a local AI server installed. The setup wizard can also install it at a later time after install.   Refresh Models will get the current list of models available for Wizionic to use. Specific models from Lemonade can be chosen for Image Generation, Image Editing, Text to Speech, and voice.  The right side displays the local Lemonade configuration website where different models can easily be downloaded.

<p align="center"><img src="wwwroot/screenshots/Lemonade.png" alt="Lemonade Configuration"></p>

### 10. Settings
Settings is where you configure many options for Wizionic. A category rail keeps Appearance, Voice, personal facts, Chat & AI options, desktop device settings, advanced tools, and About/updates in separate sections.
<p align="center"><img src="wwwroot/screenshots/Settings.png" alt="Settings"></p>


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


## Releases

Releases are continuous CI build artifacts. The supported stable channel is the Microsoft Store build. See CHANGELOG.md for user-facing changes.

## Contributing

Wizionic is open source to ensure **transparency** and **trust**. You can inspect the code to verify our privacy model.

- **Contributors:** Thank you for your interest, please see [CONTRIBUTING.md](CONTRIBUTING.md).

## Maintainers
This project is currently maintained by @daniellgoodwin . 
- **Bugs:** Open an issue for reproducible bugs.
- **Security:** Report vulnerabilities privately via [GitHub Security Advisories](SECURITY.md) or `daniellgoodwin@protonmail.com`.

## Technical architecture

See [ARCHITECTURE.md](ARCHITECTURE.md) for the stack, security model, sync, storage, and implementation details.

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
