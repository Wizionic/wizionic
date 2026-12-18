using App.Core.Lemonade;
using App.Core.Storage;
using App.Shared.Services;
using App.Shared.Services.Tools;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Markdig;

namespace App.Shared.Components;

public partial class ChatPage
{
    [Inject] ProjectRetrieval Retrieval {get;set;}=default!;
    [Inject] ProjectStore Projects {get;set;}=default!;
    [Parameter] public string? ProjectId {get;set;}
    [Parameter] public string? ProjectChatId {get;set;}
    [Parameter] public string? ProjectName {get;set;}
    /// <summary>"" (off), "pdf", "md", "txt", or "html".</summary>
    [Parameter] public string DraftFormat {get;set;}="";
    [Parameter] public EventCallback<string> OnDraft {get;set;}
    [Parameter] public EventCallback OnProjectSaved {get;set;}
    [Parameter] public EventCallback<ProjectFile> OnOutput {get;set;}
    [Parameter] public EventCallback<ProjectSource> OnSource {get;set;}
    [Parameter] public EventCallback<ProjectMediaLink> OnMediaOutput {get;set;}
    [Parameter] public EventCallback<Attachment> OnPreview {get;set;}
    public void AttachProjectFile(Attachment image){pendingFiles.Add(image);StateHasChanged();}
    private List<ProjectSource>? pendingSources;
    private byte[]? inlinePdf; private string inlinePdfName="";
    async Task PreviewPdf(Attachment att){if(ProjectId!=null)await OnPreview.InvokeAsync(att);else{inlinePdf=Convert.FromBase64String(att.DataBase64);inlinePdfName=att.Name;StateHasChanged();}}
    async Task<List<LocalConvo>> ScopedChatIndex()
    {
        var all = await ConversationStore.LoadIndexAsync();
        if (ProjectId == null)
        {
            var linked = await Projects.AllLinkedChatIdsAsync();
            return all.Where(c => !ProjectStore.IsChat(c.Id) && !linked.Contains(c.Id)).ToList();
        }
        var prefix = ProjectStore.ChatPrefix(ProjectId);
        var mine = await Projects.LinkedChatIdsAsync(ProjectId);
        return all.Where(c => c.Id.StartsWith(prefix) || mine.Contains(c.Id)).ToList();
    }
    async Task<List<ChatMessage>> ProjectRequest(bool drafting, CancellationToken ct){
        pendingSources=null;
        if(ProjectId==null)return messages;
        var history=messages.ToList(); var ix=history.FindLastIndex(m=>m.Role=="user");if(ix<0)return history;
        var budget=_contextLimit is >0 ? Math.Clamp((_contextLimit.Value-(_contextUsed??0)-512)*3,0,8400):8400;
        var result=await Retrieval.FindAsync(ProjectId,history[ix].Content,ct,budget);pendingSources=result.Sources;
        var context = result.Context;
        if (drafting) context += "\nWrite the requested document as Markdown, beginning with its title. Wizionic exports your answer to the chosen format.";
        history.Add(App.Core.Chat.ProjectTurnContext.Create(context, drafting));
        return history;
    }

    /// <summary>Export a finished Markdown draft to the selected format.</summary>
    private static Attachment ExportDraft(string markdown, string format, string title)
    {
        var slug = System.Text.RegularExpressions.Regex.Replace(title, @"[^\p{L}\p{N} _-]+", "").Trim();
        if (slug.Length == 0) slug = "Project report";
        switch (format)
        {
            case "md":
            {
                var b = System.Text.Encoding.UTF8.GetBytes(markdown);
                return new Attachment(slug + ".md", "text/markdown", Convert.ToBase64String(b), b.Length);
            }
            case "txt":
            {
                var plain = MarkdownToPlain(markdown);
                var b = System.Text.Encoding.UTF8.GetBytes(plain);
                return new Attachment(slug + ".txt", "text/plain", Convert.ToBase64String(b), b.Length);
            }
            case "html":
            {
                var body = Markdown.ToHtml(markdown, new MarkdownPipelineBuilder().UseAdvancedExtensions().Build());
                var html = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>" + System.Net.WebUtility.HtmlEncode(title) +
                    "</title><style>body{font-family:system-ui,sans-serif;max-width:46rem;margin:2rem auto;line-height:1.6;padding:0 1rem}table{border-collapse:collapse}td,th{border:1px solid #ccc;padding:.3rem .5rem}</style></head><body>" +
                    body + "</body></html>";
                var b = System.Text.Encoding.UTF8.GetBytes(html);
                return new Attachment(slug + ".html", "text/html", Convert.ToBase64String(b), b.Length);
            }
            default:
            {
                var rendered = MarkdownPdfService.Render(title, markdown, "a4");
                return new Attachment(slug + ".pdf", "application/pdf", Convert.ToBase64String(rendered.Bytes), rendered.Bytes.Length);
            }
        }
    }

    private static string MarkdownToPlain(string md)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(md, @"```[\s\S]*?```", m => m.Value.Trim('`', '\n'));
        t = System.Text.RegularExpressions.Regex.Replace(t, @"!\[([^\]]*)\]\([^)]*\)", "$1");
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\[([^\]]*)\]\([^)]*\)", "$1");
        t = System.Text.RegularExpressions.Regex.Replace(t, @"^\s{0,3}#{1,6}\s+", "", System.Text.RegularExpressions.RegexOptions.Multiline);
        t = System.Text.RegularExpressions.Regex.Replace(t, @"(\*\*|__|\*|_|`)", "");
        t = System.Text.RegularExpressions.Regex.Replace(t, @"^\s*[-*+]\s+", "- ", System.Text.RegularExpressions.RegexOptions.Multiline);
        return t.Trim();
    }

    async Task<ChatMessage> SaveProjectOutputs(ChatMessage message){
        if(ProjectId==null)return message;
        List<ProjectSource> outputs = message.ProjectOutputs?.ToList() ?? [];
        List<Attachment> failed=[];
        if (message.Attachments != null)
        foreach(var att in message.Attachments){try{
            if(await TryLinkProjectMediaAsync(att, outputs)) continue;
            var f=await Projects.AddFileAsync(ProjectId,att.Name,att.ContentType,Convert.FromBase64String(att.DataBase64),ProjectChatId,message.ItemId);
            outputs.Add(new(f.Id,f.Name,1));SyncService.ScheduleProjectSync();if(!_pageDisposed)await OnOutput.InvokeAsync(f);
        }catch(Exception ex){failed.Add(att);SetAttachStatus("Could not save project output: "+ex.Message,true);}}

        // Surface notes saved during this project chat as preview links in the transcript.
        try
        {
            var known = outputs.Select(o => o.FileId).ToHashSet();
            foreach (var row in (await Projects.IndexAsync()).Where(r => r.Id.StartsWith(ProjectId + ":n:") && !ProjectStore.Deleted(r)))
            {
                if (known.Contains(row.Id)) continue;
                var link = await Projects.ReadAsync<ProjectNoteLink>(row.Id);
                if (link?.ChatId != ProjectChatId) continue;
                outputs.Add(new ProjectSource(row.Id, link.Title, 0));
                known.Add(row.Id);
            }
        }
        catch { /* note links are optional */ }

        return message with {Attachments=failed.Count==0?null:failed,ProjectOutputs=outputs.Count>0?outputs:null};
    }

    /// <summary>
    /// Generated media belongs in Creations. Link the existing Gallery item, or save an
    /// unsaved generated image to the project's Creations album first, instead of copying
    /// the bytes into project Files.
    /// </summary>
    private async Task<bool> TryLinkProjectMediaAsync(Attachment att, List<ProjectSource> outputs)
    {
        var albumId = att.GalleryAlbumId;
        var imageId = att.GalleryImageId;

        var projectAlbumName = string.IsNullOrWhiteSpace(ProjectName) ? "Project images" : ProjectName.Trim();
        if (string.IsNullOrWhiteSpace(albumId) || string.IsNullOrWhiteSpace(imageId))
        {
            var isImage = att.ContentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true;
            var isMedia = isImage
                          || att.ContentType?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true
                          || att.ContentType?.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) == true
                          || att.ContentType?.StartsWith("model/", StringComparison.OrdinalIgnoreCase) == true;
            if (!isMedia)
                return false;

            if (isImage)
            {
                var raw = Convert.FromBase64String(att.DataBase64);
                var saved = await GallerySaveHelper.SaveImageWithIdsAsync(
                    GalleryStore, GallerySyncBridge, StorageQuota, projectAlbumName, raw, att.ContentType, att.Name);
                if (!saved.Ok || string.IsNullOrWhiteSpace(saved.AlbumId) || string.IsNullOrWhiteSpace(saved.ImageId))
                    return false;
                albumId = saved.AlbumId;
                imageId = saved.ImageId;
            }
            else
            {
                var saved = await SaveMediaAttachmentToAlbumAsync(att, projectAlbumName);
                if (saved.AlbumId is null || saved.ImageId is null)
                    return false;
                albumId = saved.AlbumId;
                imageId = saved.ImageId;
            }
        }

        var mime = string.IsNullOrWhiteSpace(att.ContentType) ? "application/octet-stream" : att.ContentType;
        var link = new ProjectMediaLink(albumId, imageId, att.Name, mime, DateTime.UtcNow.Ticks);
        var linkId = ProjectId + ":m:" + Guid.NewGuid().ToString("N");
        await Projects.SaveAsync(linkId, att.Name, link);
        outputs.Add(new ProjectSource(linkId, att.Name, 0));
        SyncService.ScheduleProjectSync();
        if (!_pageDisposed) await OnMediaOutput.InvokeAsync(link);
        return true;
    }

    /// <summary>
    /// Materialize a generated media attachment into a physical Creations album when a
    /// project needs a durable :m: link (chat-generated audio/video/3D are otherwise virtual).
    /// </summary>
    private async Task<(string? AlbumId, string? ImageId, string? Error)> SaveMediaAttachmentToAlbumAsync(
        Attachment att, string albumQuery)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(att.DataBase64))
                return (null, null, "Attachment has no data.");

            var raw = Convert.FromBase64String(att.DataBase64);
            if (!await StorageQuota.CanAcceptBytesAsync(raw.LongLength))
                return (null, null, "Not enough storage under the device limit.");

            var albums = await GalleryStore.LoadIndexAsync();
            var (albumId, albumTitle, created) = GallerySaveHelper.ResolveOrCreateAlbum(albums, albumQuery);
            if (created)
            {
                await GalleryStore.CreateAlbumAsync(albumId, albumTitle);
                GallerySyncBridge.ScheduleAutoSyncAlbumMetaAfterLocalSave(albumId, albumTitle);
            }

            var now = DateTime.UtcNow;
            var imageId = Guid.NewGuid().ToString("N");
            var contentType = string.IsNullOrWhiteSpace(att.ContentType) ? "application/octet-stream" : att.ContentType;
            var gi = new GalleryImage(
                Id: imageId,
                Name: string.IsNullOrWhiteSpace(att.Name) ? $"generated-{now:yyyyMMdd-HHmmss}" : att.Name,
                ContentType: contentType,
                DataBase64: att.DataBase64,
                Size: raw.LongLength,
                ThumbnailBase64: att.ThumbnailBase64,
                Timestamp: now,
                ModifiedAt: now);
            await GalleryStore.UpsertImageAsync(albumId, gi);
            GallerySyncBridge.ScheduleAutoSyncAlbumImageAfterLocalSave(albumId, imageId);
            GallerySyncBridge.ScheduleAutoSyncAlbumMetaAfterLocalSave(albumId, albumTitle);
            return (albumId, imageId, null);
        }
        catch (Exception ex)
        {
            return (null, null, ex.Message);
        }
    }

    /// <summary>After a UI "Add to notes" save in a project chat, link the note into the project.</summary>
    private async Task LinkProjectNote(string noteId, string? entryId, string title)
    {
        if (ProjectId == null) return;
        try
        {
            var linkId = ProjectId + ":n:" + Guid.NewGuid().ToString("N");
            await Projects.SaveAsync(linkId, title, new ProjectNoteLink(noteId, entryId, title, ProjectChatId, DateTime.UtcNow.Ticks));
            SyncService.ScheduleProjectSync();
            if (messages.Count > 0)
            {
                var last = messages[^1];
                var outputs = last.ProjectOutputs?.ToList() ?? [];
                if (!outputs.Any(o => o.FileId == linkId)) outputs.Add(new ProjectSource(linkId, title, 0));
                messages[^1] = last with { ProjectOutputs = outputs };
                await SaveCurrentConvo();
            }
        }
        catch { /* linking is best-effort */ }
    }

    private void OnProjectsChangedReconcile() => _ = InvokeAsync(ReconcileProjectNoteLinks);

    /// <summary>
    /// Attach note links saved in this chat (including earlier turns or another device)
    /// to the transcript so they render as clickable preview chips.
    /// </summary>
    private async Task ReconcileProjectNoteLinks()
    {
        if (ProjectId == null || _pageDisposed || isSending) return;
        try
        {
            var referenced = messages.Where(m => m.ProjectOutputs != null)
                .SelectMany(m => m.ProjectOutputs!).Select(o => o.FileId).ToHashSet();
            var toAdd = new List<ProjectSource>();
            foreach (var row in (await Projects.IndexAsync()).Where(r => r.Id.StartsWith(ProjectId + ":n:") && !ProjectStore.Deleted(r)))
            {
                if (referenced.Contains(row.Id)) continue;
                var link = await Projects.ReadAsync<ProjectNoteLink>(row.Id);
                if (link?.ChatId != ProjectChatId) continue;
                toAdd.Add(new ProjectSource(row.Id, link.Title, 0));
                referenced.Add(row.Id);
            }
            if (toAdd.Count == 0) return;
            var idx = messages.FindLastIndex(m => m.Role == "assistant");
            if (idx < 0) return;
            var msg = messages[idx];
            var outputs = msg.ProjectOutputs?.ToList() ?? [];
            outputs.AddRange(toAdd);
            messages[idx] = msg with { ProjectOutputs = outputs };
            await SaveCurrentConvo();
            await InvokeAsync(StateHasChanged);
        }
        catch { /* note chips are best-effort */ }
    }

    // --- Project media links -------------------------------------------------
    // Generated media lives once in Creations; the chat message stores only a thin link.
    // Clicking a link opens ProjectsPage's preview pane; tools and the Make it 3D dialog
    // resolve the link back to bytes on demand.

    [Inject] IChatMediaLibrary ChatMedia { get; set; } = default!;

    private sealed class ProjectMediaState
    {
        public Attachment? Attachment;
        public Task? Load;
    }

    private readonly Dictionary<string, ProjectMediaState> _projectMedia =
        new(StringComparer.OrdinalIgnoreCase);

    private bool _threeDDialogOpening;

    private static string ProjectOutputIcon(ProjectSource file)
    {
        if (file.FileId.Contains(":n:", StringComparison.Ordinal))
            return "bi-journal-text";
        if (!file.FileId.Contains(":m:", StringComparison.Ordinal))
            return "bi-file-earmark";

        var name = file.Name;
        if (name.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".stl", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".obj", StringComparison.OrdinalIgnoreCase))
            return "bi-box";
        if (name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".webm", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".mov", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase))
            return "bi-camera-video";
        if (name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".flac", StringComparison.OrdinalIgnoreCase))
            return "bi-music-note-beamed";
        return "bi-image";
    }

    private ProjectMediaState GetProjectMedia(ProjectSource file)
    {
        if (!_projectMedia.TryGetValue(file.FileId, out var state))
        {
            state = new ProjectMediaState();
            _projectMedia[file.FileId] = state;
            state.Load = LoadProjectMediaAsync(file.FileId, state);
        }

        return state;
    }

    private async Task LoadProjectMediaAsync(string linkId, ProjectMediaState state)
    {
        try
        {
            var link = await Projects.ReadAsync<ProjectMediaLink>(linkId);
            if (link is null)
                return;

            var item = GalleryConstants.IsMyMediaAlbum(link.AlbumId)
                ? await ChatMedia.LoadImageAsync(link.ImageId)
                : await GalleryStore.LoadImageAsync(link.AlbumId, link.ImageId);

            if (item is null || string.IsNullOrWhiteSpace(item.DataBase64))
                return;

            var mime = string.IsNullOrWhiteSpace(item.ContentType) ? link.Mime : item.ContentType;
            var name = string.IsNullOrWhiteSpace(item.Name) ? link.Title : item.Name;
            state.Attachment = new Attachment(
                name,
                string.IsNullOrWhiteSpace(mime) ? "application/octet-stream" : mime,
                item.DataBase64,
                item.Size > 0 ? item.Size : (long)(item.DataBase64.Length * 3L / 4L));
        }
        catch
        {
            // A missing or unsynced item simply leaves the link unresolved.
        }
    }

    private async Task<Attachment?> ResolveProjectMediaAttachmentAsync(ProjectSource file)
    {
        var state = GetProjectMedia(file);
        if (state.Attachment is null && state.Load is { } load)
        {
            try { await load; } catch { }
        }

        return state.Attachment;
    }

    private static bool IsProjectImageOutput(ProjectSource file)
    {
        if (!file.FileId.Contains(":m:", StringComparison.Ordinal))
            return false;

        var name = file.Name ?? "";
        return name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase);
    }

    private Task Make3DProjectLinkedImageAsync(ProjectSource file) =>
        OpenProjectLinkedImageAsync(file, "3d");

    private Task EditProjectLinkedImageAsync(ProjectSource file) =>
        OpenProjectLinkedImageAsync(file, "edit");

    private Task GenerateVideoProjectLinkedImageAsync(ProjectSource file) =>
        OpenProjectLinkedImageAsync(file, "video");

    /// <summary>
    /// Resolve a project's Creations link on demand and open the shared dialog.
    /// The image stays linked in Creations; nothing is copied into project storage.
    /// </summary>
    private async Task OpenProjectLinkedImageAsync(ProjectSource file, string action)
    {
        var attachment = await ResolveProjectMediaAttachmentAsync(file);
        if (attachment is null || !IsImageAttachment(attachment))
        {
            SetAttachStatus("That linked image is not available on this device yet.", isError: true);
            StateHasChanged();
            return;
        }

        switch (action)
        {
            case "3d":
                Open3DFromImage(attachment);
                break;
            case "edit":
                OpenImageEditPanelFor(attachment);
                break;
            case "video":
                OpenVideoFromAttachment(attachment);
                break;
        }
    }

    // Public entry points used by ProjectsPage's right-side preview pane.
    public bool CanEditImageFromPreview => ShowImageEditActions;
    public bool ShowGenerateVideoFromPreview => ShowImageVideoActions;
    public bool CanGenerateVideoFromPreview => CanGenerateVideoFromImage;
    public string GenerateVideoPreviewTitle => ImageVideoActionTitle;
    public void OpenImageEditForAttachment(Attachment image) => OpenImageEditPanelFor(image);
    public void OpenVideoForAttachment(Attachment image) => OpenVideoFromAttachment(image);

    /// <summary>
    /// Project chats keep generated images in Creations, so a later turn (or a fresh app
    /// session) has no attachment to resolve. Put the newest linked image back in the media
    /// buffer so 3D/video/edit tools can still use "this image".
    /// </summary>
    private async Task HydrateProjectImageAsync()
    {
        if (ProjectId == null)
            return;

        var convoId = activeConvoId ?? "_default";
        if (MediaBuffer.TryGetLatestImage(convoId, out _))
            return;

        for (var i = messages.Count - 1; i >= 0; i--)
        {
            var outputs = messages[i].ProjectOutputs;
            if (outputs is null)
                continue;

            for (var j = outputs.Count - 1; j >= 0; j--)
            {
                if (!outputs[j].FileId.Contains(":m:", StringComparison.Ordinal))
                    continue;

                var attachment = await ResolveProjectMediaAttachmentAsync(outputs[j]);
                if (attachment is null || !IsImageAttachment(attachment))
                    continue;

                try
                {
                    // "chat-image" keeps this out of the turn's new-attachment collection.
                    MediaBuffer.AddImage(
                        convoId, attachment.DataBase64, attachment.ContentType, attachment.Name, "chat-image");
                }
                catch { /* non-fatal */ }

                return;
            }
        }
    }

    // --- Make it 3D dialog-first ---------------------------------------------

    /// <summary>
    /// A chat message that just asks for a 3D model opens the Make it 3D dialog when a source
    /// image is already in the conversation. Returns false to keep the normal model/tool path
    /// (compound requests, no image, or no 3D model installed).
    /// </summary>
    private async Task<bool> TryOpen3DDialogForRequestAsync(string message)
    {
        if (string.IsNullOrWhiteSpace(message)
            || !ContextualRequestRouter.MessageSuggests3DTools(message))
            return false;

        // Compound asks ("…and a video", "…and a song", "generate an image and make it 3D")
        // still run through the model so it can chain the tools. Saying "this image" or
        // "the image" is a reference to an existing image, not a new image request.
        if (ContextualRequestRouter.MessageSuggestsAudioTools(message)
            || ContextualRequestRouter.MessageSuggestsVideoTools(message)
            || RequestsNewImage(message))
            return false;

        // The dialog always writes a GLB; format-specific exports stay on the tool.
        if (System.Text.RegularExpressions.Regex.IsMatch(message, @"\b(stl|obj)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return false;

        if (!Lemonade3D.IsAvailable && KeyStore.LemonadeModels.Count == 0)
            return false;

        if (_threeDDialogOpening)
            return false;

        _threeDDialogOpening = true;
        try
        {
            var source = await Resolve3DSourceAsync();
            if (source is null || string.IsNullOrWhiteSpace(source.DataBase64))
                return false;

            threeDSourceBase64 = source.DataBase64;
            threeDSourceContentType = string.IsNullOrWhiteSpace(source.ContentType) ? "image/png" : source.ContentType;
            threeDSourceName = source.Name;
            show3DDialog = true;

            try { await JS.InvokeVoidAsync("resetChatTextarea", messageTextarea); } catch { }
            SetAttachStatus(
                "Opened Make it 3D for " + (string.IsNullOrWhiteSpace(source.Name) ? "the latest image" : source.Name) + ".",
                isError: false);
            StateHasChanged();
            return true;
        }
        finally
        {
            _threeDDialogOpening = false;
        }
    }

    /// <summary>Newest image in the composer/transcript, then the newest Creations media link.</summary>
    private async Task<Attachment?> Resolve3DSourceAsync()
    {
        var pending = pendingFiles.LastOrDefault(IsImageAttachment);
        if (pending != null)
            return pending;

        for (var i = messages.Count - 1; i >= 0; i--)
        {
            var attachment = messages[i].Attachments?.LastOrDefault(IsImageAttachment);
            if (attachment != null)
                return attachment;
        }

        // Project chats replace generated attachments with Creations links.
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            var outputs = messages[i].ProjectOutputs;
            if (outputs is null)
                continue;

            for (var j = outputs.Count - 1; j >= 0; j--)
            {
                if (!outputs[j].FileId.Contains(":m:", StringComparison.Ordinal))
                    continue;

                var linked = await ResolveProjectMediaAttachmentAsync(outputs[j]);
                if (linked != null && IsImageAttachment(linked))
                    return linked;
            }
        }

        if (MediaBuffer.TryGetLatestImage(activeConvoId ?? "_default", out var buffered) && buffered != null)
        {
            return new Attachment(
                string.IsNullOrWhiteSpace(buffered.Name) ? "generated-image.png" : buffered.Name,
                buffered.ContentType,
                buffered.Base64,
                (long)(buffered.Base64.Length * 3L / 4L));
        }

        return null;
    }

    /// <summary>
    /// True when the prompt asks for a brand-new image, so a 3D request in the same
    /// sentence must stay on the model/tool path. References like "this image" are not.
    /// </summary>
    private static bool RequestsNewImage(string message) =>
        System.Text.RegularExpressions.Regex.IsMatch(
            message, @"\b(draw|paint|illustrate|sketch)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase)
        || System.Text.RegularExpressions.Regex.IsMatch(
            message,
            @"\b(generate|create|make|render)\b[^.\n]{0,24}?\b(a|an|some|new)\s+(image|picture|photo|illustration|drawing|artwork)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// The Make it 3D dialog finished. Add the model to the transcript automatically with
    /// its provenance trace; in a project chat SaveProjectOutputs materializes and links
    /// it from the project's Creations album, otherwise it stays a virtual chat item.
    /// </summary>
    private async Task On3DCompleted(Lemonade3DRunInfo run)
    {
        if (run.Result.Bytes is not { Length: > 0 })
            return;

        if (string.IsNullOrEmpty(activeConvoId))
        {
            activeConvoId = Guid.NewGuid().ToString("N");
            await ConversationStore.SetLastConvoIdAsync(activeConvoId);
        }

        var now = DateTime.UtcNow;
        var contentType = string.IsNullOrWhiteSpace(run.Result.ContentType)
            ? "model/gltf-binary"
            : run.Result.ContentType;
        var attachment = new Attachment(
            run.FileName,
            contentType,
            Convert.ToBase64String(run.Result.Bytes),
            run.Result.Bytes.LongLength,
            run.Saved?.AlbumId,
            run.Saved?.ImageId,
            threeDSourceBase64);

        messages.Add(new ChatMessage(
            Role: "assistant",
            Content: $"3D model created with {run.Result.Model ?? "Lemonade"}. " +
                     "Open it from the preview panel to orbit it, or download the GLB.",
            ModelUsed: run.Result.Model,
            Timestamp: now,
            Attachments: new List<Attachment> { attachment },
            ToolTrace: run.Trace,
            ItemId: Guid.NewGuid().ToString("N"),
            ModifiedAt: now));

        RequestScrollToBottom();
        messages[^1] = await SaveProjectOutputs(messages[^1]);
        await SaveCurrentConvo();
        StateHasChanged();
    }
}
