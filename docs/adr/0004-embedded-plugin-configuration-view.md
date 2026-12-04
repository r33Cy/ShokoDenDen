# ADR-0004: Embedded Plugin Configuration View for Shoko Web UI

- **Status**: Accepted (amends [ADR-0002](0002-local-json-settings-via-application-paths.md); amended by [ADR-0005](0005-episode-batching-and-template-editor.md), which adds admin-authorised template endpoints)
- **Date**: 2026-12-02

## Context

Under Shoko Server v6.0.0, `ShokoDenDenConfiguration` (`IPluginConfiguration`, `IVisibleConfiguration`) is registered on `/api/v3/Configuration` with full JSON persistence, schema validation, secret masking, and `[CustomAction]` support ([ADR-0002](0002-local-json-settings-via-application-paths.md)). However, Shoko Web UI v2.6.0 (`SettingsPage.tsx` and `PluginPageEmbed.tsx`) does not list standalone `IVisibleConfiguration` entries in the **Settings** sidebar; its **Plugins** section only renders `PluginPage` entries returned by `IPlugin.GetPages()`, embedded in a sandboxed `<iframe>` (`allow-scripts allow-forms allow-popups allow-same-origin`, without `allow-modals`).

## Decision

1. **Expose an embeddable Settings page via `IPlugin.GetPages()` and `IPluginApplicationRegistration`**: Override `GetPages()` on `ShokoDenDenPlugin` to advertise `Settings` (`Url = "/api/v3/Plugin/ShokoDenDen/Settings"`, `CanEmbed = true`, `Visibility = PluginPageVisibility.Admin`), and implement `IPluginApplicationRegistration` delegating to `ShokoDenDen.Web.SettingsPageEndpoints.Map`.
2. **Use ASP.NET Core endpoint routing**: Register `GET /api/v3/Plugin/ShokoDenDen/Settings` with `endpoints.MapGet(...).ExcludeFromDescription()` inside `application.UseEndpoints(...)` so `WebUIMiddleware` yields (`context.GetEndpoint() is not null`) even when Shoko Web UI is mounted at `/`, literal route precedence wins over `PluginController`'s unconstrained `{pluginID}/{pluginVersion}` route, and Swagger excludes the HTML endpoint.
3. **Serve a single self-contained `EmbeddedResource` anonymously with strict security headers**: Package the Settings UI in `Web/settings.html` (inline CSS and vanilla JS, zero external network calls, zero new NuGet packages) and serve it with `Content-Type: text/html; charset=utf-8`, `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, and `Content-Security-Policy: default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'self'`.
4. **Delegate all data and actions to `/api/v3/Configuration` with zero custom REST endpoints**:
   - Derive `apiBase` dynamically from `window.location.pathname` (stripping `/Plugin/ShokoDenDen/Settings`) so reverse-proxy subpaths work.
   - Read Shoko's `apikey` from `sessionStorage`/`localStorage` (falling back to a memory-only API key prompt on `401`, and showing `"Administrator privileges required."` while clearing any non-admin key on `403`).
   - Talk directly to Shoko Server's admin-authorised `/api/v3/Configuration` API using PascalCase JSON, keeping `***SECRET-UNCHANGED` sentinels out of editable inputs, reloading masked state after saves, and using an inline two-step confirmation for `ResetTemplates` (since the iframe sandbox omits `allow-modals`).
5. **Resize the host iframe seamlessly and enforce save-time URL validation**:
   - Use a `ResizeObserver` in `settings.html` (`html.embedded-autoresize`) to synchronise `window.frameElement.style.height` with the content height on same-origin embeds so Shoko Web UI scrolls natively on the outer window instead of inside the iframe card.
   - Implement `IConfigurationWithCustomValidation<ShokoDenDenConfiguration>` so invalid non-empty `DiscordWebhookUrl` or `ShokoWebUiBaseUrl` values are rejected on `PUT /api/v3/Configuration/{id}` and surfaced in the page's validation banner.

## Consequences

- Provides native-themed Settings integration inside Shoko Web UI v2.6.0 immediately while keeping `ShokoDenDenConfiguration`, `ConfigurationProvider<T>`, secret masking, `TestWebhook`, and `ResetTemplates` intact for future Web UI versions and API consumers.
- Introduces zero custom persistence logic, zero custom API endpoints, and zero new NuGet dependencies.
- Keeps SSRF protection (`DiscordWebhookClient.IsValidWebhookUrl`) and admin authorisation (`[Authorize(Roles = "admin,init")]`) enforced by Shoko Server and existing plugin services.
