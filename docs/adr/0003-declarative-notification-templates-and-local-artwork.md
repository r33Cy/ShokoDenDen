# ADR-0003: Declarative Notification Templates and Local Artwork Delivery

- **Status**: Accepted
- **Date**: 2026-12-02

## Context

Expanding ShokoDenDen from basic MVP text embeds to Sonarr/Radarr-style rich Discord cards requires separate Series and Movie layouts, an amber "Manual interaction needed" state for unrecognised files, rich technical media metadata, locally cached poster/backdrop artwork, clickable Shoko Web UI links, and straightforward user customisation—all while preserving Shoko Server's non-blocking event pipeline (ADR-0001) and clean native Settings UI (ADR-0002).

## Decision

1. **Declarative `{token}` templates in `templates.json`**: Store user-editable JSON templates for the four primary notification cards (`EpisodeMatched`, `MovieMatched`, `SeriesAdded`, `ManualInteractionNeeded`) in `<ConfigurationsPath>/<plugin-id>/templates.json`, auto-seeded with built-in defaults on first run and accompanied by a `"Reset Templates to Defaults"` `[CustomAction]` in `ShokoDenDenConfiguration`. Keep the four opt-in compact file events (`VideoFileDetected`, `VideoFileHashed`, `VideoFileRelocated`, `VideoFileDeleted`) hardcoded to avoid unnecessary file bloat. Reject full scripting engines (such as Scriban or Liquid) so the plugin ships zero extra NuGet dependencies and automatically omits fields whose tokens all resolve to empty.
2. **Safe live-reloading**: Cache parsed templates in memory keyed by `File.GetLastWriteTimeUtc`, open `templates.json` with `FileShare.ReadWrite`, and retain the last valid cached templates on transient read or parse errors (logging a warning and falling back to built-in defaults if no valid cache exists).
3. **Local `attachment://` artwork with lazy disk reads**: Upload locally cached Shoko artwork (`IImage`) via Discord `multipart/form-data` (`attachment://poster.*` for `thumbnail` and `attachment://backdrop.*` for `image`) rather than relying on external image URLs. Enqueue only lightweight image descriptors in `EventSubscriberService`'s bounded `Channel`, and read image bytes (skipping unavailable images and capping at 4 MB per image) in the background consumer right before posting so Shoko's event threads remain non-blocking and memory usage stays bounded during library imports.
4. **Distinct rate-limit retry vs. plain-JSON fallback**: In `DiscordWebhookClient`, handle `429 TooManyRequests` by waiting for `Retry-After` and retrying the identical multipart request; only strip `thumbnail`/`image` and fall back to plain JSON on non-429 failures (excluding `401`, `403`, and `404`) when attachments were present.
5. **Strict Discord payload and URL validation**: Validate the optional `ShokoWebUiBaseUrl` as an absolute `http`/`https` URI (with no external-link fallback on embed titles when unset; external links belong in the `Links` field) and clamp embed title, description, field names/values, field count, and total 6,000-character embed length before delivery.

## Consequences

- Keeps the plugin dependency-free (`System.Text.Json` and `HttpClient` only) while giving users editable layouts without rebuilding or restarting Shoko Server.
- Commits to a stable, documented `templates.json` schema and token catalogue for the four primary notification cards.
- Prevents import-time memory spikes and scanner stalls by deferring artwork disk reads to the single-reader background delivery loop.
- Avoids silent HTTP `400` webhook failures caused by malformed base URLs or oversized custom templates, and ensures artwork is preserved across `429` rate limits while still delivering text notifications if attachment upload fails.
