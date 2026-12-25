# Backup and restore

Backup saves a copy of your device data to a folder you choose. It is independent of
sync and of the login server: you can read it without Wizionic, and restore it into
the same account or a new one.

Available in the **desktop app** (Windows and Linux). The browser version cannot write
to a local folder.

## What is backed up

- **Notes** — notebooks, entries, note images, earlier versions, and (on desktop) lecture audio.
- **Calendar** — calendars, events, reminders, and an importable `.ics` copy of each
  calendar.
- **Chats** — conversations, messages, attachments, titles, and pinned/protected flags.
- **Creations** — albums and their original images, videos, audio, and 3D models.
- **Projects** — project records, files, note/media/chat/skill links, project workflows, and memory records.
- **Skills** — portable `SKILL.md` files and their enabled state.
- **Workflows** — YAML definitions and enabled state.
- **Settings** — safe categories only: about-you, custom instructions, appearance,
  model profiles, and local-AI URLs/models. API keys and tokens are not included.
- **Browser** — bookmark folders, bookmarks, and pinned sidebar apps (desktop only).
  Browser history is not included.

Password-protected notebooks, chats, and Creations albums are included by default so a
recovery is complete. Because the backup is a plain folder, their content is readable
in it. Turn off **Include password-protected notebooks, chats, and albums** on the
Backup page if you would rather skip locked items.

Not included: browser history, the login server URL, account keys, provider API keys,
OAuth/MCP tokens, and the Home Assistant token.

## Set it up {#schedule}

1. Open **Settings → Backup**.
2. Choose a folder. The default is `Documents/Wizionic Backups`; any writable folder
   works, including a network or removable drive. Do not choose the app's own data
   folder.
3. Pick the sections you want. Notes and calendar are selected by default; chats,
   Creations, projects, browser data, and settings can add a lot of size.
4. Choose a schedule:
   - **Manual only** — run it yourself.
   - **On launch** — at most once a day, when the app starts.
   - **Daily** — at a local time you choose (02:00 by default).
   - **Weekly** — on a day and time you choose.
5. Set how many successful backups to keep, then **Save settings**.

Automatic runs happen while Wizionic is open. If the app was closed at the scheduled
time, the missed run happens on the next launch. A removed drive or unavailable network
folder is reported in the status line; the app does not silently write somewhere else.

The Workflows **Import samples** list includes a **Daily notes & calendar backup**
workflow. Import the **Back up notes and calendar** skill first if you want the sample
to run. The standalone schedule above does not need a model or a skill.

**Back up now** creates a run immediately. The newest runs are listed on the page with
**Open**, **Restore**, **Verify**, **Archive**, and a trash button. Verify re-hashes
every file against the manifest. Archive creates a single `.zip` next to the run, or a
password-encrypted `.wzb` if you enter a password. The trash button asks for confirmation
and removes that run folder from disk; it also refreshes this list.

Unchanged media is reused between runs on the same drive, so a large Creations album is
not copied again for every backup. Each run still opens and restores independently.
The size shown for a run is its logical file size; the folder may share unchanged files
with earlier runs.

Use **Choose items** next to a section to back up only selected notebooks, calendars,
chats, albums, projects, skills, workflows, or settings. The selection is saved with the
backup settings and is used by scheduled runs too.

Quick actions:
- **Notes** notebook menu → **Back up this notebook**
- **Notes** notebook options (⋮) → **Back up all notes**
- **Creations** album menu → **Back up this album**

## What the folder looks like {#format}

Each run is a dated folder:

```
Wizionic Backup 2026-12-12 14-32-05/
  README.html                 ← open this in a browser
  FORMAT.md
  manifest.json               ← counts and SHA-256 file list
  notes/
    index.html
    notebooks.json            ← lossless restore data
    notebooks/<name>/notebook.html
    media/images/<hash>.png
    media/audio/<clip>.webm
  calendar/
    index.html
    calendars.json            ← lossless restore data
    Personal.ics
  chats/
    index.html
    conversations.json        ← conversation index
    conversations/<name>/chat.json
    conversations/<name>/chat.html
    media/<hash>.png
  creations/
    index.html
    albums.json               ← album and media index
    media/<album>/<item>.png
  projects/
    index.html
    blocks.json               ← raw project records
    blocks/<record>.bin
  skills/
    index.html
    skills.json
    skills/<name>/SKILL.md
  workflows/
    index.html
    workflows.json
    workflows/<name>.yaml
  settings/
    index.html
    settings.json
    settings/<category>.json
  browser/
    index.html
    browser.json              ← bookmark folders, bookmarks, sidebar apps
```

The HTML files are for reading and sharing; the JSON files are what restore uses. The
folder is a snapshot, so a backup taken before a deletion is the one to restore.

## Restore {#restore}

1. Sign in to the account that should receive the data. To recover after losing access,
   create a new account on any Wizionic server first.
2. Open **Settings → Backup → Restore…**.
3. Choose the backup folder (or its parent; the newest run is selected).
4. Inspect the summary. A warning appears if the backup was made by a different account
   or is marked partial.
5. Pick the sections and choose a mode:
   - **Merge** — adds missing items, restores items deleted after the backup, and keeps
     your current data. This is the safe default.
   - **Replace** — overwrites matching items with the backup versions.
   - **Restore as a copy** — leaves existing items alone and imports the backup item
     with a new name and id.
6. Use **Preview** to see new/existing/deleted/missing counts, then **Restore**.
   The result panel includes a restore report with imported, skipped, and failed counts.
   Use **Choose items** in the restore dialog to restore only selected items.

To restore from a single-file archive, use **Choose archive** in the restore dialog.
A plain `.zip` opens directly. A `.wzb` archive asks for the password used when it was
created. The app extracts it to a temporary folder for the restore and removes that
folder afterward.

Restore is idempotent in Merge mode: running the same backup twice adds nothing new.
Restored items are queued for normal device sync, so other signed-in devices receive
them. If other devices are online during a restore, expect normal last-write-wins merges
on items that changed in both places.

Projects can link to notes, chats, skills, and Creations. Restore those sections too if
you want the links inside a project to resolve.

## Security {#security}

Backups are **not encrypted** by default. Anyone who can open the folder can read the
notes, chats, calendar events, media, project records, skills, workflows, settings, and
browser bookmarks inside. Keep backups on a drive you trust and consider disk encryption
on that drive. Wizionic never stores your account encryption key in a backup, so losing
the account does not make the backup unreadable — that is intentional.

The optional **password-encrypted `.wzb` archive** protects the portable single file, but
the original backup folder remains plaintext. The password is not stored anywhere. A lost
password cannot be recovered.

Restore does not import the old login-server URL or any account secrets. Restoring into
a different account re-encrypts the content with that account's key.

## Limits

- The app must be running for automatic backups. There is no OS-level scheduler yet.
- A backup is a full snapshot of the selected sections, not an incremental archive.
- Creations media can be large; include that section only when you have room.
- Restore is a manual, confirmed action. The agent tools can create and list backups but
  cannot restore or delete data.
