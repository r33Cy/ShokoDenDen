# Detailed Design: Shoko Den Den

## 1. Overview
Shoko Den Den is a notification service plugin for Shoko Server. Its primary goal is to hook into Shoko's event ecosystem and dispatch real-time notifications to external services. The initial phase focuses exclusively on Discord Webhook integration, allowing users to receive beautifully formatted "Rich Embed" alerts directly in their Discord servers when specific events occur in Shoko.

## 2. Detailed Requirements
- **Integration**: Natively support Discord Webhooks using standard HTTP POST requests.
- **Configuration UI**: Expose an embedded web configuration page within the Shoko Server Web UI.
- **Configuration Scope**: 
  - A single, global Discord Webhook URL.
  - Toggleable options to opt-in or opt-out of specific notifications.
- **Supported Events**:
  - *File Lifecycle*: Video File Detected, Video File Hashed, Video File Relocated, Video File Deleted.
  - *Metadata Mapping*: Episode Added/Updated, Series Added/Updated, Mapping Failed.
- **Extensibility**: The architecture must be structured in a way that allows easy addition of new notification providers (e.g., Apprise, Gotify) in future phases.

## 3. Architecture
The plugin will be built as a standard `.NET` class library targeting the framework used by Shoko Server. It will heavily utilize Shoko's Dependency Injection (DI) container to register background services (`IHostedService`) that listen to events emitted by Shoko's core services (`IVideoService`, `IMetadataService`).

```mermaid
graph TD
    A[Shoko Event Services] -->|Emits Events| B(EventSubscriberService)
    B -->|Generates Payload| C{NotificationDispatcher}
    C -->|Reads Webhook URL| D[(Settings.json)]
    C -->|Sends HTTP POST| E[Discord Webhook API]
    
    F[Shoko Web UI] -->|Loads iframe| G[Plugin Web UI]
    G <-->|REST API| H(Plugin Web API)
    H <-->|Reads/Writes| D
```

## 4. Components and Interfaces
- **`ShokoDenDenPlugin` (Implements `IPlugin`)**: Provides basic metadata to Shoko Server and exposes the `PluginPage` URL so the Web UI can embed the configuration dashboard.
- **`PluginServiceRegistration` (Implements `IPluginServiceRegistration`)**: Responsible for registering all plugin-specific services into Shoko's DI container (e.g., `EventSubscriberService`, `SettingsProvider`, `HttpClient`).
- **`PluginApplicationRegistration` (Implements `IPluginApplicationRegistration`)**: Responsible for mapping the web API endpoints and static file serving for the embedded configuration UI.
- **`EventSubscriberService` (Implements `IHostedService`)**: Started automatically by the DI container. It requests `IVideoService` and `IMetadataService` via its constructor and attaches event handlers to them.
- **`NotificationDispatcher`**: An abstraction that takes a generic event context and passes it to active providers (e.g., the Discord provider).
- **`DiscordWebhookClient`**: Constructs the Discord-specific JSON payload (Embeds) and sends it using `HttpClient`.
- **`SettingsProvider`**: Handles reading from and writing to the plugin's local JSON configuration file located in `IApplicationPaths.ConfigurationsPath`.

## 5. Data Models
### `ShokoDenDenSettings`
A simple POCO class stored as JSON.
- `DiscordWebhookUrl` (string)
- `EnabledEvents` (Dictionary<string, bool> or a list of enums)

### `DiscordWebhookPayload`
POCO classes that strictly mirror Discord's Webhook API payload structure (e.g., `content`, `embeds`, `title`, `description`, `fields`, `color`).

## 6. Error Handling
- **Non-Blocking Execution**: Event handlers must execute asynchronously and catch all exceptions. A failure in the plugin (e.g., a network timeout to Discord) **MUST NOT** crash or stall Shoko Server's core operations.
- **Logging**: All errors will be logged using `Microsoft.Extensions.Logging.ILogger` provided by the DI container.
- **Rate Limiting**: The `DiscordWebhookClient` should respect HTTP 429 Too Many Requests responses and back off appropriately to prevent the webhook from being banned.

## 7. Testing Strategy
- **Unit Testing**: 
  - Test the generation of `DiscordWebhookPayload` to ensure different events map to the correct Embed colors and descriptions.
  - Test the `SettingsProvider` for successful JSON serialization/deserialization.
- **Integration Testing**: 
  - Manually drop a file into a local Shoko Server test instance and verify the notification is delivered to a test Discord channel.

## 8. Appendices
- **Discord Webhook Docs**: [https://discord.com/developers/docs/resources/webhook](https://discord.com/developers/docs/resources/webhook)
- **Shoko Abstractions**: `external/ShokoServer/Shoko.Abstractions/`
