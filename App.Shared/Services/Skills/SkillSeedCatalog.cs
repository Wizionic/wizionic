using App.Core.Skills;

namespace App.Shared.Services.Skills;

/// <summary>Built-in example skills (import on demand).</summary>
public static class SkillSeedCatalog
{
    public static IReadOnlyList<SkillRecord> CreateExamples()
    {
        return new[]
        {
            Make("positive-inspiration-image", PositiveInspirationMarkdown),
            Make("create-concept-image", CreateConceptImageMarkdown),
            Make("make-it-3d", MakeIt3DMarkdown),
            Make("make-a-song", MakeASongMarkdown),
            Make("sound-design", SoundDesignMarkdown),
            Make("animate-image", AnimateImageMarkdown),
            Make("random-house-lights", RandomHouseLightsMarkdown),
            Make("stock-snapshot-note", StockSnapshotNoteMarkdown),
            Make("github-morning-brief", GitHubMorningBriefMarkdown),
            Make("github-create-issue-from-note", GitHubCreateIssueMarkdown),
            Make("weekly-planning-block", WeeklyPlanningBlockMarkdown),
            Make("research-url-to-notes", ResearchUrlToNotesMarkdown),
            Make("backup-notes-calendar", BackupNotesCalendarMarkdown),
        };
    }

    private static SkillRecord Make(string name, string markdown) => new()
    {
        Id = name,
        Name = name,
        Markdown = markdown.Trim() + "\n",
        Enabled = true,
        // Imported examples are read-only until the user opts in.
        EditPolicy = SkillEditPolicy.Off,
        UpdatedAtUtc = DateTimeOffset.UtcNow
    };

    private const string PositiveInspirationMarkdown = """
---
name: positive-inspiration-image
description: >
  Generate a positive inspirational image with an uplifting message overlaid,
  save the image to the Positive pics gallery album, and save the message text
  to the Positive message notebook. Use when the user wants inspiration, positive
  vibes, uplifting images, or runs /positive-inspiration-image.
license: MIT
compatibility: Wizionic with Lemonade (or other image generation) + Gallery + Notes
metadata:
  author: wizionic
  version: "1.0"
  tags: gallery,notes,image,inspiration
  trigger-phrases: inspiration, positive vibes, uplifting image
allowed-tools: Lemonade Gallery Notes list_gallery_albums save_to_gallery list_recent_chat_images list_notebooks create_notebook add_note_entry
---

# Positive inspiration image

## Purpose
Create a short uplifting message, generate a matching inspirational image, save the image to Gallery album **Positive pics**, and save the message text to notebook **Positive message**.

## Steps
1. Invent a brief, original uplifting message (1–2 sentences). Keep it kind and non-religious unless the user asked otherwise.
2. Generate an image that matches the message (warm light, hopeful scenery or abstract positivity). Prefer Lemonade image tools when available; otherwise describe the image and use whatever image tools are available.
3. Ensure a gallery album named exactly `Positive pics` exists (create if needed via gallery tools).
4. Save the generated image into that album using `save_to_gallery` (use the latest chat image if listed by `list_recent_chat_images`).
5. Ensure a notebook named exactly `Positive message` exists (`list_notebooks` / `create_notebook`).
6. Add a note entry with the uplifting message text (`add_note_entry`).
7. Confirm to the user: album name, notebook name, and the message text.

## Examples
- User: "Give me a positive boost"
- User: /positive-inspiration-image

## Notes
- If Gallery or Notes tools fail, still share the message and image in chat.
- Do not skip saving when tools are available.
""";

    private const string CreateConceptImageMarkdown = """
---
name: create-concept-image
description: >
  Generate a clean, centered concept image from the user's description and save it to
  Gallery album Concepts. Use for design concepts, product shots, or as the source for
  a 3D model or video workflow.
license: MIT
compatibility: Wizionic with Lemonade (or another image model) + Gallery
metadata:
  author: wizionic
  version: "1.0"
  tags: gallery,image,concept,3d
  trigger-phrases: concept image, product concept, design concept
allowed-tools: Lemonade Gallery list_gallery_albums save_to_gallery lemonade_generate_image
---

# Concept image

## Purpose
Create one clean subject image and keep it in the **Concepts** album.

## Steps
1. Turn the user's request into a concrete visual description: one centered subject, plain background, even lighting, and no text unless asked.
2. Generate the image with `lemonade_generate_image` (or the available image tool).
3. Ensure a Gallery album named exactly `Concepts` exists.
4. Save the generated image to it with `save_to_gallery` (use the latest chat image).
5. Tell the user the image is in chat and saved to Creations → Concepts.

## Examples
- "Create a concept image of a ceramic lamp"
- /create-concept-image "a matte black desk lamp"

## Notes
- One image per run unless the user asks for variations.
- Keep the subject isolated so it works well as a 3D reconstruction source.
""";

    private const string MakeIt3DMarkdown = """
---
name: make-it-3d
description: >
  Turn the latest image in the conversation into a textured 3D model (GLB) with Lemonade,
  listed under Creations → 3D Models while the chat exists. Use for "make this image 3D", "turn this into a 3D model",
  or /make-it-3d.
license: MIT
compatibility: Wizionic with Lemonade and a model labeled 3D (for example TRELLIS-3D)
metadata:
  author: wizionic
  version: "1.0"
  tags: lemonade,3d,image,mesh
  trigger-phrases: make it 3d, 3d model, turn this image 3d, glb
allowed-tools: Lemonade3D Gallery lemonade_generate_3d
---

# Make it 3D

## Purpose
Reconstruct a 3D mesh from an image already in the chat. The GLB is shown in an orbit viewer and listed under **Creations → 3D Models** while this chat exists (use **Save to album** there for a durable copy).

## Steps
1. Use the latest image in this conversation — generated or attached. If the user gives a `generation_id`, pass it to the tool.
2. Call `lemonade_generate_3d`. Omit `generation_id` to use the latest image. If there is no image and the user gave a description, pass it as `prompt` so the tool can create a source image.
3. Do not paste base64 or claim a model exists if the tool failed.
4. Tell the user the model is shown in chat and listed under Creations → 3D Models while this chat exists.

## Examples
- "Can you make this image 3D?"
- /make-it-3d

## Notes
- 3D reconstruction runs on the GPU and may take minutes.
- If no 3D model is installed, say so and point to the Lemonade page; do not offer Cloud image generation instead.
""";

    private const string MakeASongMarkdown = """
---
name: make-a-song
description: >
  Generate an original music track (with optional vocals) using Lemonade ACE-Step,
  list it under Creations → Audio while the chat exists, and share it in chat. Use for songs, jingles, or background music.
license: MIT
compatibility: Wizionic with Lemonade and an audio-generation model (ACE-Step-Music)
metadata:
  author: wizionic
  version: "1.0"
  tags: lemonade,audio,music,song
  trigger-phrases: make a song, write a song, generate music, jingle
  input-schema: '{"style":{"type":"string"},"lyrics":{"type":"string"},"duration":{"type":"integer","default":30}}'
allowed-tools: LemonadeAudio Gallery lemonade_generate_music
---

# Make a song

## Purpose
Create a short original track and list it under **Creations → Audio** while this chat exists (use **Save to album** there for a durable copy).

## Steps
1. Turn the request into a music style prompt: genre, mood, tempo, instruments, and voice (for example “warm acoustic folk ballad, fingerpicked guitar, gentle female vocals”).
2. If the user supplies lyrics or asks for vocals, keep the line breaks and section tags (`[verse]`, `[chorus]`, `[bridge]`). Otherwise omit lyrics for an instrumental.
3. Call `lemonade_generate_music`. Use a duration of 30 seconds unless the user asks for shorter or longer (max 180).
4. Do not paste base64. Tell the user the track is in chat and listed under Creations → Audio while this chat exists.

## Examples
- "Make a 30-second upbeat synthwave theme"
- /make-a-song "gentle piano lullaby"

## Notes
- Vocal tracks take longer than instrumentals.
- If no audio-generation model is installed, point to the Lemonade page; do not offer text-to-speech or video instead.
""";

    private const string SoundDesignMarkdown = """
---
name: sound-design
description: >
  Generate a short sound effect or ambience with Lemonade ThinkSound, list it under
  Creations → Audio while the chat exists, and share it in chat. Use for impacts, foley, UI sounds, or ambience.
license: MIT
compatibility: Wizionic with Lemonade and an audio-generation model (ThinkSound-SFX)
metadata:
  author: wizionic
  version: "1.0"
  tags: lemonade,audio,sfx,sound
  trigger-phrases: sound effect, sfx, foley, ambience
allowed-tools: LemonadeAudio Gallery lemonade_generate_sound_effect
---

# Sound design

## Purpose
Create a short, descriptive sound effect and list it under **Creations → Audio** while this chat exists (use **Save to album** there for a durable copy).

## Steps
1. Describe the sound physically: source, material, action, and space (“glass shattering on a stone floor”, “heavy wooden door creaking in a quiet hallway”).
2. Call `lemonade_generate_sound_effect`. Use 5 seconds by default; keep it under 30.
3. Do not paste base64. Tell the user the clip is in chat and listed under Creations → Audio while this chat exists.

## Examples
- "Sound effect of glass shattering"
- /sound-design "sci-fi door opening with a hydraulic hiss"

## Notes
- One clip per request unless the user asks for variations.
- If no SFX model is installed, point to the Lemonade page; do not substitute generated music.
""";

    private const string AnimateImageMarkdown = """
---
name: animate-image
description: >
  Animate the latest image in the conversation into a short video with Lemonade,
  listed under Creations → Videos while the chat exists. Use for "animate this image", "turn this into a video",
  or /animate-image.
license: MIT
compatibility: Wizionic with Lemonade and a video model (image-to-video for start images)
metadata:
  author: wizionic
  version: "1.0"
  tags: lemonade,video,image,animation
  trigger-phrases: animate this image, make a video, turn this into a video
allowed-tools: LemonadeVideo Gallery lemonade_generate_video
---

# Animate an image

## Purpose
Turn the latest image in the conversation into a short video and list it under **Creations → Videos** while this chat exists (use **Save to album** there for a durable copy).

## Steps
1. Use the latest image in this conversation. If the user names a `generation_id`, pass it.
2. Call `lemonade_generate_video` with `use_latest_image=true` (or `generation_id`) and a short motion prompt. Use about 4 seconds unless the user asks for more (max 20).
3. Do not paste base64. Tell the user the video is in chat and listed under Creations → Videos while this chat exists.
4. If the selected video model does not accept a start image, say an image-to-video model is needed.

## Examples
- "Animate this image"
- /animate-image "slow camera push-in, gentle parallax"

## Notes
- Video generation runs as a Lemonade job and may take minutes.
- If no video model is installed, point to the Lemonade page.
""";

    private const string RandomHouseLightsMarkdown = """
---
name: random-house-lights
description: >
  Set all lights in the house to a random color at about 40% brightness via Home Assistant.
  Use when the user wants party lights, random colors, colorful house, or runs /random-house-lights.
license: MIT
compatibility: Wizionic desktop (MAUI) with Home Assistant configured
metadata:
  author: wizionic
  version: "1.0"
  tags: home-assistant,lights
  trigger-phrases: party lights, random colors, colorful lights
allowed-tools: HomeAssistant ListEntities ControlLight CallService
---

# Random house lights

## Purpose
Turn house lights into a colorful scene: each light gets a random color at roughly 40% brightness.
Do **not** merely toggle lights off/on. Colors and ~40% brightness are required.

## Steps
1. Discover lights with `ListEntities(domain='light')`.
2. For **each** light entity found (skip only if permanently unavailable if the tool cannot target it):
   - Turn the light **on** with a **random vivid color** (vary hue across lights — e.g. different RGB or named colors).
   - Set brightness to approximately **40%** (brightness ~102 on 0–255, or brightness_pct 40).
   - Prefer `ControlLight` with color + brightness parameters; otherwise `CallService` `light.turn_on` with `rgb_color` / `hs_color` and brightness.
3. Do **not** use Assist/`ProcessConversation` as the primary path — use ListEntities + ControlLight/CallService.
4. If no lights are found, say so clearly and stop.
5. Summarize each light with the color you applied.

## Examples
- User: "Party mode lights"
- User: /random-house-lights

## Notes
- This skill is intended for MAUI with Home Assistant configured. If HA tools are unavailable, explain that.
- Prefer real tool calls over claiming success without calling tools.
""";

    private const string StockSnapshotNoteMarkdown = """
---
name: stock-snapshot-note
description: >
  Look up a stock ticker (default MSFT if none given) using the embedded browser when available,
  extract price and change, summarize, and save a dated entry to the Stock snapshots notebook.
  Use when the user wants a stock quote, market snapshot, or runs /stock-snapshot-note.
license: MIT
compatibility: Best on Wizionic MAUI with browser panel; falls back to search_web/summarize_url
metadata:
  author: wizionic
  version: "1.0"
  tags: browser,notes,stocks,finance
  trigger-phrases: stock quote, stock snapshot, ticker price
  input-schema: '{"ticker":{"type":"string","description":"Stock symbol e.g. MSFT","default":"MSFT"}}'
allowed-tools: BrowserAgent Native Notes navigate_to get_page_content search_web summarize_url get_time list_notebooks create_notebook add_note_entry
---

# Stock snapshot → note

## Purpose
Produce a short, factual stock snapshot for a ticker and **persist it** in notebook **Stock snapshots**.

## Steps
1. Determine the ticker symbol from the user message or run parameters. If missing, use **MSFT**.
2. Prefer the embedded browser when tools are available:
   - `navigate_to` a public quote page, e.g. `https://finance.yahoo.com/quote/{TICKER}`
   - `get_page_content` and extract last price, day change, and any clear volume/market-cap if present.
3. If browser tools fail or are unavailable, fall back to `search_web` for `{TICKER} stock price` and/or `summarize_url` on a public quote URL.
4. Call `get_time` (if available) for the snapshot timestamp.
5. Ensure notebook **Stock snapshots** exists (`list_notebooks` / `create_notebook`).
6. `add_note_entry` with a clear title and body, e.g.:
   - Ticker, price, change, source URL, and timestamp
   - 2–4 sentence plain-language summary (not investment advice)
7. Reply in chat with the same snapshot and confirm the note was saved.

## Examples
- /stock-snapshot-note
- /stock-snapshot-note AAPL
- "Snapshot NVDA into my notes"

## Notes
- Not financial advice. If data is missing or the page is blocked, say so honestly.
- Do not invent prices — only report what tools returned.
""";

    private const string GitHubMorningBriefMarkdown = """
---
name: github-morning-brief
description: >
  Using the connected GitHub OAuth connector, fetch the authenticated user, list recent repos,
  peek at open issues on the most relevant repo, and save a morning brief to notebook GitHub brief.
  Use when the user wants a GitHub status check or runs /github-morning-brief.
license: MIT
compatibility: Requires GitHub connected on Tools (OAuth connector)
metadata:
  author: wizionic
  version: "1.0"
  tags: github,oauth,notes
  trigger-phrases: github brief, github status, my repos
allowed-tools: MCP Notes github_get_user github_list_repos github_list_issues list_notebooks create_notebook add_note_entry
---

# GitHub morning brief

## Purpose
Give a concise “what’s going on in my GitHub” summary and save it to notes.

## Steps
1. Call `github_get_user` for the authenticated profile (login, name).
2. Call `github_list_repos` and pick up to **5** repos (prefer recently pushed / updated if the payload shows dates).
3. Optionally call `github_list_issues` on the top repo (owner/repo) for open issues — summarize count + top 3 titles only.
4. If any GitHub tool fails with auth errors, stop and tell the user to **Connect GitHub** on the Tools page.
5. Ensure notebook **GitHub brief** exists; `add_note_entry` with:
   - Date heading
   - User login
   - Bullet list of repos (name + one-line purpose if description present)
   - Issues peek (if fetched)
6. Reply in chat with the same brief (keep it short).

## Examples
- /github-morning-brief
- "GitHub status for me"

## Notes
- Read-only: do not create or close issues in this skill.
- Prefer real tool results; never invent repo or issue names.
""";

    private const string GitHubCreateIssueMarkdown = """
---
name: github-create-issue-from-note
description: >
  Create a GitHub issue in a repo the user specifies (owner/repo) using the GitHub OAuth connector,
  then log the issue URL in notebook GitHub issues. Use when filing a bug from chat or /github-create-issue-from-note.
license: MIT
compatibility: Requires GitHub connected on Tools with permission to create issues on the target repo
metadata:
  author: wizionic
  version: "1.0"
  tags: github,oauth,notes,issues
  trigger-phrases: create github issue, file a bug, open issue
  input-schema: '{"owner":{"type":"string"},"repo":{"type":"string"},"title":{"type":"string"},"body":{"type":"string"}}'
allowed-tools: MCP Notes github_create_issue github_get_user list_notebooks create_notebook add_note_entry
---

# Create GitHub issue + log note

## Purpose
Turn a natural-language bug report into a real GitHub issue, then record the link in Notes.

## Steps
1. Parse **owner**, **repo**, and issue **title/body** from the user message or run parameters.
   - If owner/repo missing, ask in chat (do not guess a private repo).
   - Title: short imperative summary. Body: steps to reproduce / expected / actual when possible.
2. Optionally `github_get_user` to confirm auth is working.
3. Call `github_create_issue` with owner, repo, title, and body.
4. From the tool result, extract the issue HTML URL or number.
5. Ensure notebook **GitHub issues** exists; `add_note_entry` with title, repo, URL, and a one-line summary.
6. Tell the user the issue URL clearly.

## Examples
- /github-create-issue-from-note owner=octocat repo=Hello-World title="Login button broken" body="..."
- "File an issue on myorg/myapp: crash when opening settings"

## Notes
- If the tool returns 401/403/404, explain permissions or wrong owner/repo — do not fake success.
- Do not mass-create issues; one issue per run unless the user explicitly asks for more.
""";

    private const string WeeklyPlanningBlockMarkdown = """
---
name: weekly-planning-block
description: >
  Using the current time, schedule three Focus Block events this week (e.g. Mon/Wed/Fri morning)
  on the default calendar and create a Weekly plan checklist note. Use for weekly planning or /weekly-planning-block.
license: MIT
compatibility: Wizionic with Calendar + Notes
metadata:
  author: wizionic
  version: "1.0"
  tags: calendar,notes,planning
  trigger-phrases: weekly plan, focus blocks, plan my week
allowed-tools: Calendar Notes Native get_time list_calendars list_events add_calendar_event list_notebooks create_notebook add_note_entry
---

# Weekly planning block

## Purpose
Lay down a light weekly structure: three **Focus block** calendar events + a planning note.

## Steps
1. Call `get_time` to establish “now” and the local date.
2. `list_calendars` and pick the primary/default calendar (first writable / default if unclear).
3. Choose three weekdays still remaining in the next 7 days (prefer Mon/Wed/Fri; if past, use next occurrences).
4. For each day, `add_calendar_event` titled **Focus block**, roughly **09:00–10:00** local (1 hour), with a short description “Deep work — protected time”.
5. Avoid exact duplicates: if `list_events` already shows a Focus block that day, skip creating another.
6. Ensure notebook **Weekly plan** exists; `add_note_entry` with a checklist:
   - Top 3 outcomes for the week
   - Links/reminders for the three focus blocks (dates/times)
7. Confirm in chat what was scheduled.

## Examples
- /weekly-planning-block
- "Set up my focus blocks this week"

## Notes
- Do not delete existing events.
- If calendar tools fail, still create the Weekly plan note with suggested times.
""";

    private const string ResearchUrlToNotesMarkdown = """
---
name: research-url-to-notes
description: >
  Open or fetch a URL from the user message, extract key points, and save a bullet summary plus the link
  into notebook Research. Prefer the embedded browser; fall back to summarize_url. Use for research or /research-url-to-notes.
license: MIT
compatibility: MAUI browser preferred; summarize_url works on WASM/host
metadata:
  author: wizionic
  version: "1.0"
  tags: browser,notes,research
  trigger-phrases: research this url, summarize page into notes, save article
  input-schema: '{"url":{"type":"string","description":"https URL to research"}}'
allowed-tools: BrowserAgent Native Notes navigate_to get_page_content summarize_url search_web list_notebooks create_notebook add_note_entry
---

# Research URL → notes

## Purpose
Turn a web page into a durable research note with source link.

## Steps
1. Extract the URL from the user message (must be http/https). If missing, ask for a URL.
2. Prefer browser tools when available:
   - `navigate_to` the URL
   - `get_page_content` and identify title + main points
3. Fallback if browser unavailable/fails: `summarize_url` on the same URL (optionally `search_web` for context).
4. Ensure notebook **Research** exists.
5. `add_note_entry` with:
   - Page title
   - Source URL
   - 5–10 bullet key points
   - One-line “why it matters” if obvious from the content
6. Reply with the summary and confirm save.

## Examples
- /research-url-to-notes https://example.com/article
- "Research this into my notes: https://..."

## Notes
- Do not invent content not present on the page.
- Skip login-walled pages gracefully and report the limitation.
""";

    private const string BackupNotesCalendarMarkdown = """
---
name: backup-notes-calendar
description: >
  Create a local backup of the user's notes and calendar in the folder they chose
  under Settings → Backup. Use when the user asks to back up, archive, or save a
  copy of their notes/calendar, or runs /backup-notes-calendar.
license: MIT
compatibility: Wizionic desktop app with a configured backup folder
metadata:
  author: wizionic
  version: "1.0"
  tags: backup,notes,calendar
  trigger-phrases: back up my notes, backup notes and calendar, archive my data
allowed-tools: Backup backup_now list_backups
---

# Back up notes and calendar

## Purpose
Create a local, open-format backup without changing any user data.

## Steps
1. Call `backup_now` with `sections` set to `notes,calendar`.
2. If it reports that no folder is configured, tell the user to open
   **Settings → Backup** and choose a folder. Do not guess a path.
3. Report the backup folder and item counts from the tool result.
4. If the user asks what backups exist, call `list_backups` and summarize the
   most recent runs.

## Rules
- Never restore or delete data from a skill; restore is a user-confirmed action
  on the Backup page.
- Do not claim a backup exists unless `backup_now` or `list_backups` confirmed it.
""";
}
