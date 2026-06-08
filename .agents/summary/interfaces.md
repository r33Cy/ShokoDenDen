# Interfaces and Integration Points

## Existing Interfaces
- **`IPlugin`**: Found in `Plugin.cs`. The primary integration point for Shoko Server to recognize and load the plugin.

## External Integrations
- **Shoko Server Submodule**: The project depends on `external/ShokoServer/Shoko.Abstractions` to compile against Shoko's plugin API.

## Planned API Integrations
- **Discord Webhook API**: The plugin will integrate via out-bound `POST` requests to Discord's Webhook endpoint, sending JSON payloads structured as "Rich Embeds".
- **Shoko Web UI API**: The plugin will register custom REST API routes (e.g., `GET /api/shoko-denden/settings`) to serve its configuration dashboard.
