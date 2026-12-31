---
id: notes
title: Notes
---

# Notes

Notebooks and entries live on this device. Bodies are encrypted; titles may be cleartext so the sidebar can list them quickly.

## Basics

- Create a notebook, then add entries. The editor is rich text (Quill).
- Click or tap an entry to edit. The check mark or **Ctrl+S** (**Cmd+S** on Mac) saves and closes the editor.
- Use the layout icons above the entries to switch between **One column** (the default) and **Two columns**. Two columns uses the full available width, and narrow windows fall back to one column. Editing stays in the entry's column so the neighboring entry remains visible. The choice is remembered on this device.
- A note linked to a project can also be edited from the project's side preview with the basic formatting toolbar. AI editing, dictation, and earlier versions stay on this Notes page. See [Projects and files](/help/documents).
- While editing, the stars button on the toolbar opens Chat with that note available to the AI. Summaries stay in chat until you explicitly ask to save or overwrite the notebook.
- The mic on the toolbar dictates into the entry. It stays on until you click it again or click outside the note. Pick the speech-to-text model under [Settings → Voice](/help/settings-voice).
- On the desktop app, that same session also saves compressed audio on this device (not synced). Hover a phrase and click to play from that moment, or use a timestamp chip. A trash button on the player removes the recording but keeps the text. Deleting the notebook also deletes its audio from this device.
- A pause of about three seconds starts a new paragraph. You can also press Enter while recording to move the cursor.
- Click the magnifier icon beside **Notebooks** to open the search panel. It contains **Find in notes** and, when a chat model is selected, **Ask my notes**. Close it with the X or Escape.
- The last notebook you opened is remembered on this device.
- After a pause in typing, the editor saves an encrypted draft on this device. If editing was interrupted, reopen the notebook and choose **Recover unsaved edit**. Use the check mark or **Ctrl+S** to commit your edit before closing the app.
- If two devices change the same entry independently, Notes keeps one version and stores the other as an **Earlier version** on that entry. Open it from the entry's date line to compare, restore, or dismiss it. Earlier versions stay out of search, out of the notebook body, and out of the sync payload.
- The date line shows when an entry was last edited, with its creation time when the two differ.
- Each entry can use **⋮ → Background…** to choose **Theme**, **Light**, or a **Custom color**. Theme keeps the current app-theme behavior; custom colors include readable text and controls.
- Use the clipboard icon beside an entry to copy the whole entry as plain text. While editing, **Copy selection** copies the selected text, and right-clicking a selection offers **Copy as plain text** and **Copy as formatted text**. A confirmation appears after copying.
- **Paste as plain text** on the editor toolbar pastes without inherited formatting. If clipboard reading is blocked, it asks you to press Ctrl+V for one plain-text paste.
- Screenshots pasted into a note are stored once per device and synced by content, so editing the text around a picture no longer re-sends the picture. A device still on an older build may show a missing image until it is updated.
- Use the up/down arrows on an entry to move it in the notebook. Drag to reorder when the UI allows it. Entry order stays on the device you set it on; only the text syncs.
- Sign in if you want the same notebooks on another device via [sync](/help/sync).

## Password-protected notebooks

If you set an **account password**, you can lock a notebook. Unlock asks for that password only — not email or SMS 2FA.

Protected notebooks cannot be read or edited by chat tools until you unlock them in the UI.

## Chat tools

When Notes tools are listed, the model can search notes, list notebooks, add an entry, or append to one. It overwrites an existing entry only when you explicitly ask it to save. It cannot invent a notebook password. Protected notebooks stay out of search and tools until you unlock them.
