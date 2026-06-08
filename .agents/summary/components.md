# Components

## Implemented Components
### `ShokoDenDen.Plugin`
- **Path**: `src/ShokoDenDen/Plugin.cs`
- **Responsibility**: The core entry point for the plugin. Currently implements a basic `IPlugin` interface to expose its `Name` ("ShokoDenDen") and provides an empty `Load(IServiceCollection services)` method for Dependency Injection registration.

## Planned Components (from Implementation Plan)
- **`SettingsProvider`**: Handles saving and loading the `shoko-denden.json` configuration file from the plugin config directory.
- **`EventSubscriberService`**: An `IHostedService` that subscribes to `IVideoService` and `IMetadataService` events.
- **`DiscordWebhookClient`**: A dedicated `HttpClient` wrapper for communicating with the Discord API.
- **`NotificationDispatcher`**: Contains the business logic to transform Shoko events into Discord Embeds based on user configuration.
