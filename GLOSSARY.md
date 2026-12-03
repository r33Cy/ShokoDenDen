# Domain Glossary

Canonical terms used across ShokoDenDen code, specifications, and issues (targeting Shoko Server v6).

## Shoko Server Integration

- **`IPlugin` / `IPlugin<TConfiguration>`**: Primary Shoko Server v6 plugin interface (`Shoko.Abstractions.Plugin`) providing stable `Guid ID`, `Name`, `Description`, lifecycle hooks (`Setup`, `Ready`), and optional binding to the plugin's main `IPluginConfiguration`. Must have a `public` parameterless constructor.
- **`IPluginServiceRegistration`**: Optional Shoko interface (`Shoko.Abstractions.Plugin`) declaring `static abstract void RegisterServices(IServiceCollection, IApplicationPaths)` to register services and `IHostedService` implementations before the DI container is built.
- **`IPluginApplicationRegistration`**: Optional Shoko interface (`Shoko.Abstractions.Plugin`) declaring `static abstract void RegisterServices(IApplicationBuilder, IApplicationPaths)` to map HTTP endpoints on the ASP.NET Core request pipeline (used to serve `ShokoDenDen`'s embedded Settings HTML page).
- **`IPluginConfiguration` / `IVisibleConfiguration`**: Marker interfaces (`Shoko.Abstractions.Config`) for code-first configuration classes. Shoko automatically generates a JSON schema, persists to `<ConfigurationsPath>/<plugin-id>/<display-name>.json`, masks secrets, and exposes the configuration over `/api/v3/Configuration`.
- **`IConfigurationWithCustomValidation<TConfig>`**: Optional configuration interface (`Shoko.Abstractions.Config`) declaring `static abstract` `Validate(...)` to run custom server-side validation after JSON schema validation when saving settings.
- **`ConfigurationProvider<TConfig>`**: Open generic singleton provided by Shoko (`Shoko.Abstractions.Config`) for loading (`Load()`), saving (`Save()`), validating, and observing (`Saved`) a plugin's configuration. Always call `Load()` at point of use rather than caching in constructors.
- **`CustomAction`**: Attribute (`Shoko.Abstractions.UI.Attributes`) placed on an instance method of a configuration class to render an action button (e.g., "Test Webhook") directly in Shoko's native Settings UI.
- **`IVideoService`**: Shoko core service (`Shoko.Abstractions.Video.Services`) emitting physical video file lifecycle events (`VideoFileDetected`, `VideoFileHashed`, `VideoFileRelocated`, `VideoFileDeleted`).
- **`IVideoReleaseService`**: Shoko core service (`Shoko.Abstractions.Video.Services`) emitting release matching events (`ReleaseSaved`, `ReleaseDeleted`, `SearchCompleted`).
- **`IMetadataService`**: Shoko core service (`Shoko.Abstractions.Metadata.Services`) emitting metadata events (`SeriesAdded`, etc.).
- **`ReleaseSaved`**: Event on `IVideoReleaseService` raised when a video file is matched to a release/episode (the primary "new episode recognised" trigger).
- **`MappingFailed`**: Logical notification event triggered when `IVideoReleaseService.SearchCompleted` fires with `!IsSuccessful && !IsCancelled`; surfaced in Discord as **"Manual Interaction Needed"** (amber indicator) for unrecognised files awaiting manual linking in Shoko, while preserving the `MappingFailed` configuration key.

## ShokoDenDen Components

- **`ShokoDenDenPlugin`**: Main plugin class implementing `IPlugin<ShokoDenDenConfiguration>`, `IPluginServiceRegistration`, and `IPluginApplicationRegistration`, advertising an embeddable admin `Settings` `PluginPage` via `GetPages()` and embedding `ShokoDenDen.assets.logo.png`.
- **`ShokoDenDenConfiguration`**: Code-first configuration model implementing `IPluginConfiguration`, `IVisibleConfiguration`, and `IConfigurationWithCustomValidation<ShokoDenDenConfiguration>`, holding `DiscordWebhookUrl`, `ShokoWebUiBaseUrl`, `InstanceName`, `EnabledEvents`, and the `TestWebhook` / `ResetTemplates` custom actions.
- **`SettingsPageEndpoints`**: Static endpoint registrar mapping `GET /api/v3/Plugin/ShokoDenDen/Settings` to serve the embedded self-contained `Web/settings.html` page with `no-store`, `nosniff`, and strict Content Security Policy headers.
- **`EventSubscriberService`**: `BackgroundService` (`IHostedService`) that attaches to `IVideoService`, `IVideoReleaseService`, and `IMetadataService`, enqueues formatted `NotificationEnvelope` items into a bounded `Channel<NotificationEnvelope>`, and drains them sequentially through `DiscordWebhookClient`.
- **`DiscordEmbedFormatter`**: Pure static mapper converting Shoko event arguments and templates into `NotificationEnvelope` objects.
- **`DiscordWebhookClient`**: HTTP client wrapper responsible for validating Discord webhook URLs, serialising `DiscordWebhookPayload` objects, attaching local artwork via `multipart/form-data` (with plain-JSON fallback), handling `429 Retry-After` backoff, and posting without propagating HTTP errors.
- **`DiscordWebhookPayload`**: POCO hierarchy (`DiscordWebhookPayload`, `DiscordEmbed`, fields, footer) matching Discord's Webhook JSON schema.
- **`NotificationTemplate`**: Declarative JSON layout definition for a primary notification card (`EpisodeMatched`, `MovieMatched`, `SeriesAdded`, `ManualInteractionNeeded`), specifying title, description, colour, artwork flags, and ordered `{token}` fields where empty-token fields are omitted automatically.
- **`TokenMap`**: Resolved dictionary of pre-composed smart tokens and atomic metadata/media tokens derived from a Shoko event and evaluated against a `NotificationTemplate`.
- **`EmbedAttachment`**: Locally cached Shoko artwork descriptor (`poster` thumbnail or `backdrop` image) resolved lazily at delivery time and uploaded to Discord via `multipart/form-data` (`attachment://`) with plain-JSON fallback.
