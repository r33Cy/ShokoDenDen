# ADR-0002: Native Code-First Configuration via `IPluginConfiguration`

- **Status**: Accepted (supersedes custom `SettingsProvider` + embedded Web UI from v5 design; amended by [ADR-0004](0004-embedded-plugin-configuration-view.md) for Shoko Web UI v2.6.0 Settings visibility)
- **Date**: 2026-12-02

## Context

Under Shoko Server v5, plugins managed their own JSON settings files via `IApplicationPaths.ConfigurationsPath` and built custom REST APIs plus embedded HTML/JS pages (`IPluginApplicationRegistration` / `PluginPage`) to expose configuration in the Web UI.

Shoko Server v6 (`Shoko.Abstractions.Config` and `Shoko.Abstractions.UI`) introduces a native, code-first configuration engine: any exported `IPluginConfiguration` class automatically receives JSON persistence under `<ConfigurationsPath>/<plugin-id>/<display-name>.json`, schema validation, secret masking (`[DataType(DataType.Password)]`), a REST API, and an auto-generated Settings UI—including `[CustomAction]` buttons.

## Decision

1. Define `ShokoDenDenConfiguration` implementing `IPluginConfiguration` and `IVisibleConfiguration`, bound to `ShokoDenDenPlugin` via `IPlugin<ShokoDenDenConfiguration>`.
2. Inject `ConfigurationProvider<ShokoDenDenConfiguration>` into plugin services and call `Load()` at the point of use (never caching configuration in constructors).
3. Do **not** place `[Required]` on user-supplied properties such as `DiscordWebhookUrl` (which would cause `Load()` to throw `ConfigurationValidationException` before initial setup); validate presence at point of use instead.
4. Use `[DataType(DataType.Password)]` on `DiscordWebhookUrl` so Shoko masks it over the wire, and expose a `[CustomAction]` method (`TestWebhook`) for testing delivery directly from the native Settings UI.
5. Omit custom `SettingsProvider`, `IPluginApplicationRegistration`, and embedded HTML/JS pages for the MVP. *(Amendment: because Shoko Web UI v2.6.0 only renders `PluginPage` entries in the Settings sidebar, [ADR-0004](0004-embedded-plugin-configuration-view.md) adds a lightweight `IPluginApplicationRegistration` + `PluginPage` HTML shell that talks directly to `/api/v3/Configuration` without duplicating settings storage or custom API endpoints.)*

## Consequences

- Eliminates custom file I/O, settings REST endpoints, and frontend boilerplate.
- Secret masking, validation, backup/purge on uninstall, and Web UI theming work consistently with Shoko Server v6 out of the box.
- If a richer standalone dashboard (e.g., delivery history or multi-target routing rules) is needed post-MVP, `IPluginApplicationRegistration` and `PluginPage` can still be added later without changing the core configuration model.
