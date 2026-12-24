---
id: documents
title: Projects and files
---

# Projects and files

Open **Projects** (the folder icon) and select **＋** beside Projects. Enter a name, optionally add a description and files, then select **Create**. Click the project title to edit its details. Older PDFs are under **Unfiled documents**. Drag projects in the left list to reorder them; the order is saved on this device. When you return to Projects, Wizionic reopens the project and chat you last used.

## Chats

Each project can hold several chats. Under the project in the left list, the **＋** adds a new chat and the chat icon adds an existing chat from your general list. Chats appear as sub-items; selecting one opens it with the project's files and instructions. Each chat has a **⋮** menu on hover or touch: **Pin to top** keeps it above the other chats in the project, and **Rename** changes its title. An added chat keeps its history and sync identity; **Remove from project** returns it to the general list without deleting it. **Delete chat** deletes it on every synced device and removes it from the project.

Open **Instructions** to save project guidance. **Use account memories in this project** is on by default; turn it off so chats in this project ignore global account memories and only use project-scoped memories. Project instructions and files still apply.

## Files and answers

Open **Files → ＋** to add PDFs, Markdown, text, HTML, Word (`.docx`), images, video, audio, or 3D models (32 MB per file). Each row shows when the item was added to the project: files and saved outputs show when they were added, and linked notes or Creations media show when they were linked. Select a filename to preview it beside chat. PDF controls change pages and zoom; video and audio play inline; 3D models open in the orbit viewer; the download icon exports a copy. HTML and Word open as a readable, script-free page; Markdown renders formatted. Images can be attached to a chat for vision analysis. For a project file or linked media, the preview header also has a pencil to rename and a trash button to delete; renaming keeps the preview open.

Text is indexed automatically on this device, including up to two million characters per file. HTML and Word are indexed by their visible text. Scanned PDFs without a text layer are preview-only. Use the **Search** tab to search files, linked notes, and chats; keyword search works without an embedding model, and configuring a local Help embedding model also enables semantic project search. Source buttons under an answer open the passages supplied to the model, at their original pages. Deleting a file removes it from future retrieval. Existing answers can still contain quotations.

## Linking notes and Creations media

In **Files**, select the link icon:

- **Link a note…** opens the notebook/entry picker. The link opens beside chat and follows the note as it changes.
- **Link from Creations…** opens a picker for images, 3D models, audio clips, and video from your Creations albums, including My Media. The item stays in Creations; the project stores a link, not a copy. Select the linked item in Files to preview it beside chat; **Unlink** removes it from the project only.
- Linked Creations media rows have the same pencil **Rename file** button as uploaded files. Renaming edits the item in Creations itself, so the new name appears everywhere that item is linked. If the item has not synced to this device yet, Wizionic waits instead of renaming only the link.
- Linked Creations media rows and their open preview have a **trash** button. Deleting removes the media at its source — from Creations, or from its chat message for chat-generated items — and removes every project link and project-chat link chip that pointed to it. The confirmation warns that linked projects will be affected and shows **Deleting…** while it works; the result reports how many projects were updated. **Unlink** still removes only the link in this project. Deleting an uploaded project file removes it from this project and its synced devices. Pencil and trash in the preview act on the item being previewed.

For linked notes, select an entry (or its pencil) to edit it there with the basic formatting toolbar; the check button saves and the X cancels. For a whole-notebook link every entry is editable, while a single-entry link shows just that entry. The open icon still opens the notebook in Notes, where AI editing, dictation, and version history are available. Drag the divider between the workspace and the preview to make the pane wider or narrower; double-click the divider to reset it. Unlinking removes it from the project but keeps the note. When you ask project chat to save something as a note, Wizionic adds the link under **Files** and as a preview card in the chat. Links sync with the project; the note itself syncs through Notes. A linked note shows **Waiting for note sync** until it arrives on this device, and protected notebooks must be unlocked in Notes before they can be viewed or edited. A linked Creations item shows **Waiting for this item from Creations sync** until that media arrives on this device.

## Creating outputs

Choose a **Draft** format (PDF, Markdown, TXT, or HTML) before sending a request. Wizionic runs relevant tools first, then streams the document and opens the finished file in the chosen format. For example, ask it to search the web for recent news or check which lights are on and include the results in a report. Live tools require a model that supports tool calls. Generated images, 3D models, audio, and video in a project chat are materialized as durable items in **Creations** and linked into the project — the chat shows a link, not a stored copy, that opens the item in the right-side preview pane (resizable, with playing/orbiting and icon-only controls with hover titles: Copy, Make 3D, Edit image, Generate video, Download, and Close), and **Files** lists the linked media. Project-chat image links keep the same **Make 3D**, **Edit image**, and **Generate video** icons as chat images; clicking one resolves the image from Creations on demand. Images generated in a project chat are saved to a Creations album named after the project. Ordinary text results stay in the chat. Ordinary chat can still save PDFs to the unfiled library.

## Skills

Open **Skills** to link the skills this project uses. Linked skills appear as cards with their last run; use **Run** on a card or pick one from the run list. The project's files and instructions are included as context. Text results appear in the project chat; generated media is linked from **Creations**, while other attachments are saved under **Files**. A **Recent runs** list offers a rerun button that restores the previous message, even if the skill is no longer linked. Unlinking a skill removes it from the project only.

## Search

Open **Search** to look through indexed files, linked notes, and project chats at once. Search is project-scoped and runs locally on this device. Results are grouped with snippets; selecting a file opens its preview at the matching page, a note opens its preview, and a chat opens that conversation. Search runs when you press Enter or **Search**. Scanned files without a text layer and locked notebooks are not searchable until indexed or unlocked.

## Workflows and devices

Link a device workflow from the **Workflows** tab. Its definition travels with the project. **Run now** saves its transcript in the project; the referenced skill and a suitable model must be available on the executing device. Text results stay in the chat — use **Save result** on the run panel to write a Markdown summary under **Files**. **Recent workflow runs** below the workflow grid groups steps by run and keeps history after you dismiss the live panel. Scheduled runs stay on the device where the workflow was configured.

Project data is stored under your account in IndexedDB (web) or SQLite (desktop), with file contents and search indexes encrypted. Enable **chat history auto-sync** and select your devices in Sync, or sync chat history manually. Both peers must be online for transfer; completed file parts are retained between connections. Each device builds its own search index. Relevant excerpts are included when you send a project question to your selected chat model, including cloud models.
