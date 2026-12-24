using App.Client.Services;
using App.Shared.Services.Mcp;
using App.Core.Auth;
using App.Core.Chat;
using App.Core.Storage;
using App.Core.Sync;
using App.Core.UI;
using App.Core.Update;
using App.Shared.Services;
using App.Core.Browser;
using App.Core.SmartHome;
using App.Core.Tools;
using App.Shared.Services.Tools;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

// Device id before HttpClient so ClientDeviceHeaderHandler can resolve it.
builder.Services.AddSingleton<IClientDeviceId, WasmClientDeviceId>();
// Singleton HttpClient + auth so keystore/settings can share one multi-user storage prefix.
// Device id headers are attached only for this origin (see ClientDeviceHeaderHandler).
builder.Services.AddSingleton(sp =>
{
    var baseAddress = new Uri(builder.HostEnvironment.BaseAddress);
    var handler = new ClientDeviceHeaderHandler(baseAddress, sp.GetService<IClientDeviceId>())
    {
        InnerHandler = new HttpClientHandler()
    };
    return new HttpClient(handler) { BaseAddress = baseAddress };
});
builder.Services.AddSingleton<ThemeService>();
builder.Services.AddSingleton<SidebarState>();
builder.Services.AddSingleton<ISidebarState>(sp => sp.GetRequiredService<SidebarState>());
builder.Services.AddSingleton<BrowserPanelState>();
builder.Services.AddSingleton<IBrowserPanelState>(sp => sp.GetRequiredService<BrowserPanelState>());
builder.Services.AddSingleton<ChatPanelState>();
builder.Services.AddSingleton<IChatPanelState>(sp => sp.GetRequiredService<ChatPanelState>());
builder.Services.AddSingleton<NotesPanelState>();
builder.Services.AddSingleton<INotesPanelState>(sp => sp.GetRequiredService<NotesPanelState>());
builder.Services.AddSingleton<NavLayoutService>();
builder.Services.AddSingleton<INavLayoutState>(sp => sp.GetRequiredService<NavLayoutService>());
builder.Services.AddSingleton<IBrowserAgentService, NullBrowserAgentService>();
builder.Services.AddSingleton<IBrowserTabManager, NullBrowserTabManager>();
builder.Services.AddSingleton<IBrowserOverlaySync, NullBrowserOverlaySync>();
builder.Services.AddSingleton<IBrowserStore, NullBrowserStore>();
builder.Services.AddSingleton<IBrowserSidebarStore, NullBrowserSidebarStore>();
builder.Services.AddSingleton<BrowserSidePanelState>();
builder.Services.AddSingleton<IBrowserSidePanelState>(sp => sp.GetRequiredService<BrowserSidePanelState>());
builder.Services.AddSingleton<IBrowserSideAgentService, NullBrowserSideAgentService>();
builder.Services.AddSingleton<IPwaDetector, NullPwaDetector>();
builder.Services.AddSingleton<IBrowserDownloadService, NullBrowserDownloadService>();
builder.Services.AddSingleton<App.Core.Backup.IBackupFileSystem>(_ => App.Core.Backup.UnsupportedBackupFileSystem.Instance);
builder.Services.AddSingleton<App.Core.Backup.IBackupService>(_ => App.Core.Backup.UnsupportedBackupService.Instance);
// Singleton so settings survive navigation and stay aligned with auth + multi-user prefixes.
builder.Services.AddSingleton<WasmKeyStore>();
builder.Services.AddSingleton<IKeyStore>(sp => sp.GetRequiredService<WasmKeyStore>());
builder.Services.AddScoped<LocalAiCatalogWarmup>();
builder.Services.AddSingleton<App.Shared.Services.Help.HelpCatalogService>(_ => new App.Shared.Services.Help.HelpCatalogService());
builder.Services.AddSingleton<App.Core.Help.IHelpCatalog>(sp => sp.GetRequiredService<App.Shared.Services.Help.HelpCatalogService>());
builder.Services.AddSingleton<App.Shared.Services.Help.HelpOverlay>();
builder.Services.AddSingleton<App.Core.Help.IHelpOverlay>(sp => sp.GetRequiredService<App.Shared.Services.Help.HelpOverlay>());
builder.Services.AddSingleton<App.Core.Help.IHelpIndex, App.Shared.Services.Help.MemoryHelpIndex>();
builder.Services.AddScoped<App.Shared.Services.Help.HelpEmbeddingClient>();
builder.Services.AddScoped<App.Core.Storage.ProjectStore>();
builder.Services.AddSingleton<App.Core.Memory.IMemoryStore, App.Shared.Services.Memory.MemoryStore>();
builder.Services.AddScoped<App.Shared.Services.Memory.MemoryService>();
builder.Services.AddScoped<App.Core.Memory.IMemoryService>(sp => sp.GetRequiredService<App.Shared.Services.Memory.MemoryService>());
builder.Services.AddScoped<App.Shared.Services.Memory.MemoryExtractionService>();
builder.Services.AddScoped<App.Shared.Services.Memory.MemoryConsolidationService>();
builder.Services.AddScoped<App.Core.Memory.IMemoryConsolidationService>(sp => sp.GetRequiredService<App.Shared.Services.Memory.MemoryConsolidationService>());
builder.Services.AddScoped<App.Shared.Services.MediaRenameService>();
builder.Services.AddScoped<App.Shared.Services.MediaDeleteService>();
builder.Services.AddScoped<App.Shared.Services.ProjectRetrieval>();
builder.Services.AddScoped<App.Core.Help.IHelpAskService, App.Shared.Services.Help.HelpAskService>();
builder.Services.AddScoped<ChatModelCatalogService>();
builder.Services.AddScoped<IChatModelCatalog>(sp => sp.GetRequiredService<ChatModelCatalogService>());
builder.Services.AddScoped<ChatCompletionService>();
builder.Services.AddScoped<IChatCompletionService>(sp => sp.GetRequiredService<ChatCompletionService>());
builder.Services.AddScoped<App.Core.Lemonade.ILemonadeImageService, App.Shared.Services.Lemonade.LemonadeImageService>();
builder.Services.AddScoped<App.Core.Lemonade.ILemonadeSpeechService, App.Shared.Services.Lemonade.LemonadeSpeechService>();
builder.Services.AddScoped<App.Core.Lemonade.ILemonadeAudioService, App.Shared.Services.Lemonade.LemonadeAudioService>();
builder.Services.AddScoped<App.Core.Lemonade.ILemonadeVideoService, App.Shared.Services.Lemonade.LemonadeVideoService>();
builder.Services.AddScoped<App.Core.Cloud.ICloudVideoService, App.Shared.Services.Cloud.CloudVideoService>();
builder.Services.AddScoped<App.Core.Video.IVideoModelCatalog, App.Shared.Services.Video.VideoModelCatalog>();
builder.Services.AddScoped<App.Core.Video.IVideoGenerationService, App.Shared.Services.Video.VideoGenerationService>();
builder.Services.AddScoped<App.Core.Lemonade.ILemonade3DService, App.Shared.Services.Lemonade.Lemonade3DService>();
builder.Services.AddScoped<App.Core.Lemonade.ILemonade3DCreationStore, App.Shared.Services.Lemonade.Lemonade3DCreationStore>();
builder.Services.AddScoped<App.Core.Speech.ISpeechSynthesisService, App.Shared.Services.Speech.SpeechSynthesisService>();
builder.Services.AddScoped<App.Core.Speech.IGeneratedAudioStore, App.Shared.Services.Speech.GeneratedAudioStore>();
builder.Services.AddScoped<App.Core.Lemonade.ILemonadeVideoCreationStore, App.Shared.Services.Lemonade.LemonadeVideoCreationStore>();
builder.Services.AddScoped<App.Core.Cloud.ICloudImageService, App.Shared.Services.Cloud.CloudImageService>();
builder.Services.AddScoped<App.Core.Cloud.ICloudSpeechService, App.Shared.Services.Cloud.CloudSpeechService>();
builder.Services.AddScoped<App.Core.Speech.ISpeechTranscriptionService, App.Shared.Services.Speech.SpeechTranscriptionService>();
builder.Services.AddScoped<INotesSearchService, App.Shared.Services.NotesSearchService>();
builder.Services.AddScoped<IChatSearchService, App.Shared.Services.ChatSearchService>();
builder.Services.AddSingleton<INoteAudioStore>(_ => App.Shared.Services.NullNoteAudioStore.Instance);
builder.Services.AddSingleton<JsSyncPreferencesStore>();
builder.Services.AddSingleton<ISyncPreferencesStore>(sp => sp.GetRequiredService<JsSyncPreferencesStore>());
builder.Services.AddSingleton<App.Core.Skills.ISkillStore, App.Shared.Services.Skills.PreferencesSkillStore>();
builder.Services.AddSingleton<App.Core.Skills.ISkillVersionStore, App.Shared.Services.Skills.PreferencesSkillVersionStore>();
builder.Services.AddSingleton<App.Core.Skills.ISkillEditPolicyStore, App.Shared.Services.Skills.PreferencesSkillEditPolicyStore>();
builder.Services.AddSingleton<App.Core.Skills.ISkillDraftStore, App.Shared.Services.Skills.PreferencesSkillDraftStore>();
builder.Services.AddSingleton<App.Shared.Services.Skills.SkillVersionService>();
builder.Services.AddSingleton<App.Shared.Services.Skills.SkillDraftService>();
builder.Services.AddSingleton<App.Shared.Services.Skills.SkillSaveFromChatService>();
builder.Services.AddSingleton<App.Core.SmartHome.ISmartHomeService, App.Shared.Services.Tools.NullSmartHomeService>();
builder.Services.AddSingleton<App.Core.Skills.ISkillRunLogStore, App.Shared.Services.Skills.SkillRunLogStore>();
builder.Services.AddScoped<App.Core.Skills.ISkillRunner, App.Shared.Services.Skills.SkillRunner>();
builder.Services.AddSingleton<App.Shared.Services.Agents.AgentFleetService>();
builder.Services.AddSingleton<App.Core.Workflows.IWorkflowStore, App.Shared.Services.Workflows.PreferencesWorkflowStore>();
builder.Services.AddSingleton<App.Core.Workflows.IWorkflowRunStateStore, App.Shared.Services.Workflows.WorkflowRunStateStore>();
builder.Services.AddScoped<App.Core.Workflows.IWorkflowOrchestrator, App.Shared.Services.Workflows.WorkflowOrchestrator>();
builder.Services.AddScoped<App.Core.Workflows.IProjectSkillRunService, App.Shared.Services.Projects.ProjectSkillRunService>();
builder.Services.AddScoped<App.Shared.Services.Projects.IProjectSearchService, App.Shared.Services.Projects.ProjectSearchService>();
builder.Services.AddSingleton<SettingsSyncStore>();
builder.Services.AddSingleton<ISettingsSyncStore>(sp => sp.GetRequiredService<SettingsSyncStore>());
builder.Services.AddSingleton<IIceServerSource, HttpIceServerSource>();
builder.Services.AddScoped<JsWebRtcTransport>();
builder.Services.AddScoped<IWebRtcTransport>(sp => sp.GetRequiredService<JsWebRtcTransport>());
builder.Services.AddScoped<WasmSyncService>();
builder.Services.AddScoped<ISyncService>(sp => sp.GetRequiredService<WasmSyncService>());
builder.Services.AddScoped<INotesSyncBridge>(sp => sp.GetRequiredService<WasmSyncService>());
builder.Services.AddScoped<WasmConversationStore>();
builder.Services.AddScoped<IConversationStore>(sp => sp.GetRequiredService<WasmConversationStore>());
builder.Services.AddScoped<WasmNoteImageBlobStore>();
builder.Services.AddScoped<INoteImageBlobStore>(sp => sp.GetRequiredService<WasmNoteImageBlobStore>());
builder.Services.AddScoped<WasmNoteStore>();
builder.Services.AddScoped<INoteStore>(sp => sp.GetRequiredService<WasmNoteStore>());
builder.Services.AddScoped<WasmGalleryStore>();
builder.Services.AddScoped<IGalleryStore>(sp => sp.GetRequiredService<WasmGalleryStore>());
builder.Services.AddScoped<WasmDocumentStore>();
builder.Services.AddScoped<App.Core.Storage.IDocumentStore>(sp => sp.GetRequiredService<WasmDocumentStore>());
builder.Services.AddScoped<IGallerySyncBridge>(sp => sp.GetRequiredService<WasmSyncService>());
builder.Services.AddScoped<WasmCalendarStore>();
builder.Services.AddScoped<ICalendarStore>(sp => sp.GetRequiredService<WasmCalendarStore>());
builder.Services.AddScoped<ICalendarSyncBridge>(sp => sp.GetRequiredService<WasmSyncService>());
builder.Services.AddScoped<ICalendarIcsFetcher, App.Shared.Services.CalendarIcsFetcher>();
builder.Services.AddScoped<App.Shared.Services.CalendarSubscriptionService>();
builder.Services.AddScoped<ICalendarBackgroundService, App.Shared.Services.CalendarBackgroundService>();
builder.Services.AddScoped<IChatMediaLibrary, App.Shared.Services.ChatMediaLibrary>();
builder.Services.AddSingleton<App.Core.Storage.IGalleryChatHandoff, App.Shared.Services.GalleryChatHandoff>();
builder.Services.AddSingleton<App.Core.Storage.INotesChatHandoff, App.Shared.Services.NotesChatHandoff>();
builder.Services.AddScoped<WasmStorageQuotaService>();
builder.Services.AddScoped<IStorageQuotaService>(sp => sp.GetRequiredService<WasmStorageQuotaService>());
// Singleton auth so all stores share one identity/prefix (multi-user isolation).
builder.Services.AddSingleton<IAuthProfileCache, WasmAuthProfileCache>();
builder.Services.AddSingleton<ChatAuthService>();
builder.Services.AddSingleton<IAuthService>(sp => sp.GetRequiredService<ChatAuthService>());
builder.Services.AddScoped<WasmCryptoService>();
builder.Services.AddScoped<ICryptoService>(sp => sp.GetRequiredService<WasmCryptoService>());
builder.Services.AddSingleton<IUpdateService>(sp => NullUpdateService.Instance);
builder.Services.AddScoped<App.Core.Support.IExternalUriOpener, JsExternalUriOpener>();
builder.Services.AddScoped<App.Core.Support.IContentReportService, ContentReportService>();
builder.Services.AddSingleton<App.Core.DataCollection.IDataCollectionService, DataCollectionService>();
builder.Services.AddSingleton<App.Core.Homeserver.IHomeserverInstallService>(
    _ => App.Shared.Services.NullHomeserverInstallService.Instance);
builder.Services.AddSingleton<App.Core.Configuration.IAppServerEndpoint>(
    _ => App.Shared.Services.NullAppServerEndpoint.Instance);
builder.Services.AddSingleton<App.Core.UI.IAppRestartService>(
    _ => App.Shared.Services.NullAppRestartService.Instance);
builder.Services.AddSingleton<App.Core.UI.IDesktopShellService>(
    _ => App.Shared.Services.NullDesktopShellService.Instance);
builder.Services.AddSingleton<App.Core.Setup.ISetupWizardHost>(
    _ => App.Shared.Services.NullSetupWizardHost.Instance);
builder.Services.AddSingleton<App.Core.Lemonade.ILemonadeInstallService>(
    _ => App.Shared.Services.NullLemonadeInstallService.Instance);
builder.Services.AddSingleton<App.Core.Ollama.IOllamaInstallService>(
    _ => App.Shared.Services.NullOllamaInstallService.Instance);
builder.Services.AddSingleton<App.Core.UI.IUrlEmbedOverlay>(
    _ => App.Shared.Services.NullUrlEmbedOverlay.Instance);

// Scoped with ChatCompletionService so each completion owns its tool trace
// (ToolExecutionTrace no longer uses AsyncLocal — that type fails on WASM).
builder.Services.AddScoped<IToolExecutionTrace, ToolExecutionTrace>();
builder.Services.AddSingleton<IRoutingSessionStore, InMemoryRoutingSessionStore>();
builder.Services.AddSingleton<BuiltinToolGate>();
builder.Services.AddScoped<ContextualRequestRouter>();
builder.Services.AddScoped<AiRequestRouter>();
builder.Services.AddScoped<IRequestRouter, CompositeRequestRouter>();
builder.Services.AddSingleton<ISmartHomeService, NullSmartHomeService>();
builder.Services.AddSingleton<IBrowserContext, NullBrowserContext>();
builder.Services.AddScoped<McpToolSource>();
builder.Services.AddScoped<IMcpToolRefresher>(sp => sp.GetRequiredService<McpToolSource>());
builder.Services.AddSingleton<App.Core.Connectors.OAuthReturnBridge>();
builder.Services.AddSingleton<App.Core.UI.IAppNavigation, App.Shared.Services.AppNavigation>();
builder.Services.AddScoped<App.Core.Connectors.IUriLauncher, App.Shared.Services.Connectors.NavigationUriLauncher>();
builder.Services.AddScoped<App.Shared.Services.Connectors.ConnectorHttpExecutor>();
builder.Services.AddScoped<App.Shared.Services.Connectors.OpenApiConnectorToolSource>();
builder.Services.AddScoped<App.Core.Connectors.IOpenApiConnectorRefresher>(sp =>
    sp.GetRequiredService<App.Shared.Services.Connectors.OpenApiConnectorToolSource>());
builder.Services.AddSingleton<App.Core.Tools.IConversationMediaBuffer, App.Shared.Services.Tools.ConversationMediaBuffer>();
builder.Services.AddScoped<App.Core.Tools.IToolConversationContext, App.Shared.Services.Tools.ToolConversationContext>();
builder.Services.AddScoped<NativeToolModule>();
builder.Services.AddScoped<App.Shared.Services.Tools.LemonadeToolModule>();
builder.Services.AddScoped<App.Shared.Services.Tools.Lemonade3DToolModule>();
builder.Services.AddScoped<App.Shared.Services.Tools.LemonadeAudioToolModule>();
builder.Services.AddScoped<App.Shared.Services.Tools.SpeechToolModule>();
builder.Services.AddScoped<App.Shared.Services.Tools.LemonadeVideoToolModule>();
builder.Services.AddScoped<App.Shared.Services.Tools.CloudToolModule>();
builder.Services.AddScoped<App.Shared.Services.Tools.GalleryToolModule>();
builder.Services.AddScoped<App.Shared.Services.Tools.CalendarToolModule>();
builder.Services.AddScoped<App.Shared.Services.Tools.NotesToolModule>();
builder.Services.AddScoped<App.Shared.Services.Tools.PdfToolModule>();
builder.Services.AddScoped<App.Shared.Services.Tools.SkillAuthoringToolModule>();
builder.Services.AddScoped<IToolModule>(sp => sp.GetRequiredService<NativeToolModule>());
builder.Services.AddScoped<IToolModule>(sp => sp.GetRequiredService<App.Shared.Services.Tools.LemonadeToolModule>());
builder.Services.AddScoped<IToolModule>(sp => sp.GetRequiredService<App.Shared.Services.Tools.Lemonade3DToolModule>());
builder.Services.AddScoped<IToolModule>(sp => sp.GetRequiredService<App.Shared.Services.Tools.LemonadeAudioToolModule>());
builder.Services.AddScoped<IToolModule>(sp => sp.GetRequiredService<App.Shared.Services.Tools.SpeechToolModule>());
builder.Services.AddScoped<IToolModule>(sp => sp.GetRequiredService<App.Shared.Services.Tools.LemonadeVideoToolModule>());
builder.Services.AddScoped<IToolModule>(sp => sp.GetRequiredService<App.Shared.Services.Tools.CloudToolModule>());
builder.Services.AddScoped<IToolModule>(sp => sp.GetRequiredService<App.Shared.Services.Tools.GalleryToolModule>());
builder.Services.AddScoped<IToolModule>(sp => sp.GetRequiredService<App.Shared.Services.Tools.CalendarToolModule>());
builder.Services.AddScoped<IToolModule>(sp => sp.GetRequiredService<App.Shared.Services.Tools.NotesToolModule>());
builder.Services.AddScoped<IToolModule>(sp => sp.GetRequiredService<App.Shared.Services.Tools.PdfToolModule>());
builder.Services.AddScoped<IToolModule>(sp => sp.GetRequiredService<App.Shared.Services.Tools.SkillAuthoringToolModule>());
builder.Services.AddScoped<IToolProvider, CompositeToolProvider>();

var host = builder.Build();

var authService = host.Services.GetRequiredService<IAuthService>();
var syncService = host.Services.GetRequiredService<ISyncService>();
var keyStore = host.Services.GetRequiredService<IKeyStore>();
await authService.LoadAsync();
await keyStore.LoadAsync();

using (var scope = host.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<ChatModelCatalogService>().RefreshAsync();
}
await syncService.InitializeAsync();

if (authService.IsAuthenticated)
{
    await syncService.EnsureConnectedAndRegisteredAsync();
    if (!string.IsNullOrEmpty(syncService.AiServerDeviceId))
        await syncService.EnsureAiProxyConnectionAsync();
}

await host.RunAsync();
