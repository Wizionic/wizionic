---
id: gallery
title: Creations
---

# Creations

Creations is the media library (still at `/gallery`). Albums and media live on this device. Image, 3D, audio, and video bytes are encrypted at rest.

## Basics

- Create albums and save images, 3D models, audio, and video from chat (for example after Lemonade generates one).
- **3D Models**, **Audio**, and **Videos** are hybrid views: media generated in chat appears there from that chat’s attachments while the chat exists, so deleting the chat removes unsaved items automatically. Standalone Creations video/3D dialog results and legacy saved copies stay as durable items alongside them. A video tile gets a poster preview (missing posters are extracted lazily and remembered).
- In **3D Models**, **Audio**, or **Videos**, use a tile’s ⋮ menu → **Save to album** to materialize a durable encrypted copy in a regular album (it survives chat deletion), or **Delete from chat** to remove the item from its chat message. 3D tiles open the orbit viewer; audio and video tiles open an inline player.
- Use a tile’s ⋮ menu → **Rename…** (or the pencil in the lightbox) to rename any image, audio, video, or 3D item. Renaming a virtual chat item also updates its filename in chat; linked project **Files** entries update automatically because the item has one name. If you omit the extension, the original extension is kept.
- Use the **trash** button in a tile’s ⋮ menu or beside the pencil in the full-screen lightbox to delete any image, audio, video, or 3D item. Wizionic warns that the item will be removed from Creations or its chat message and from any projects that link to it, and keeps the confirmation open with **Deleting…** while it works. After deleting from the lightbox it stays open on the next item (or the previous one if you deleted the last) so you keep your place. **Unlink** in a project removes only that project’s link.
- You can protect an album with your account password the same way as a notebook.
- Drag albums in the left list to reorder them. **My Media** stays pinned first, and the order is saved on this device.
- Sync copies albums you choose to other signed-in devices.

## Chat

Prefer `generation_id` from an image that was just created. Do not ask the model to “also save” every image unless you want it in Creations.
