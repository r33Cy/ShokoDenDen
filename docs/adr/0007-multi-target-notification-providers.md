# ADR-0007: Multi-Target Notification Providers and Per-Target Title Language Overrides

- **Status**: Accepted (extends [ADR-0001](0001-non-blocking-event-subscriber.md), [ADR-0002](0002-local-json-settings-via-application-paths.md), [ADR-0003](0003-declarative-notification-templates-and-local-artwork.md), [ADR-0005](0005-episode-batching-and-template-editor.md); amends [ADR-0004](0004-embedded-plugin-configuration-view.md))
- **Date**: 2026-12-09

## Context

In `v1.x`, `ShokoDenDenConfiguration` stores a single `DiscordWebhookUrl` and a single `EnabledEvents` object, `EventSubscriberService` formats notifications directly into `DiscordWebhookPayload` on a single sequential `Channel<NotificationEnvelope>`, and all titles follow Shoko Server's global preferred language. Users need to route different events to separate channels (for example, media updates to `#new-anime` and matching/file alerts to `#shoko-admin`), send different anime title languages to different channels (such as Romaji series titles with English episode titles), and establish a clean provider seam for additional notification platforms in `v2.1+` without breaking existing `v1.x` configurations or Shoko Server v6's secret masking.

## Decision

1. **Multi-platform core with Discord as the sole `v2.0` provider**: Introduce `RenderedNotification`, `INotificationProvider`, and `NotificationTargetConfiguration` (`Targets` list in `ShokoDenDenConfiguration`) in `v2.0`, shipping `Discord` as the built-in provider and deferring Tier 1 platforms (Gotify, ntfy, Pushbullet, Generic Webhook, Apprise) to `v2.1+`.
2. **Typed provider sub-objects inside `ShokoDenDenConfiguration` + `IConfigurationWithMigrations`**: Store `Targets` directly in `ShokoDenDenConfiguration` with typed provider sub-objects (for example, `Discord: DiscordTargetSettings` carrying `[DataType(DataType.Password)] WebhookUrl`), because Shoko Server's `ConfigurationSecrets` inspects static C# property types to apply fingerprinted secret masking (`***SECRET-UNCHANGED:<fingerprint>***`) inside `List<T>` collections. Remove the legacy top-level `DiscordWebhookUrl` and `EnabledEvents` properties, guard migrations with `SchemaVersion`, and implement `IConfigurationWithMigrations.ApplyMigrations` to auto-migrate non-empty `v1.x` configurations into one enabled `"Default Discord"` target.
3. **Per-target bounded delivery lanes**: Give each target its own bounded FIFO delivery queue and worker so slow, offline, or rate-limited (`429 Retry-After`) targets never block or delay delivery to other targets.
4. **Global batching with title snapshots + per-target rendering**: Keep `ShokoWebUiBaseUrl`, `Batching`, and `Templates` global; capture lightweight `ITitle` candidate snapshots synchronously on the Shoko event thread so the global `NotificationBatcher` instances batch once and render one `RenderedNotification` per matching target at dispatch or flush time with that target's `SeriesTitleLanguageOverride`, `EpisodeTitleLanguageOverride`, and `InstanceName`. Short-circuit token extraction and batching completely when no enabled target subscribes to an event.
5. **Separate series and episode title language overrides**: Resolve `SeriesTitleLanguageOverride` and `EpisodeTitleLanguageOverride` independently (`Official`/`Main`/untyped → `Synonym`/`Short` in the requested language → Shoko's default `Title`, ranking synthesized/generic episode titles last and overriding Shoko's per-series language preference when set).
6. **Admin-authorised target API + `TestAllTargets`**: Add `POST /api/v3/Plugin/ShokoDenDen/Targets/Test` (using `ConfigurationSecrets.Resolve` so masked saved secrets and unsaved drafts can both be tested) and `GET /api/v3/Plugin/ShokoDenDen/Targets/Metadata` (returning registered `INotificationProvider` descriptors and curated `TitleLanguage` options), and replace the legacy `TestWebhook` `[CustomAction]` with `TestAllTargets`.

## Considered Options

- **`Dictionary<string, string>` provider settings**: Rejected because `ConfigurationSecrets` only masks properties statically typed and annotated with `[DataType(DataType.Password)]` (not arbitrary dictionary values), and typed sub-objects also give Shoko's JSON schema generator clean validation.
- **`Task.WhenAll` fan-out on a single shared queue**: Rejected because a 30-second Discord `429 Retry-After` backoff on one target would stall all subsequent events for every other target until that `Task.WhenAll` completes.
- **Per-target `NotificationBatcher` instances**: Rejected because multiplying debounce timers and in-memory batch state per target adds complexity with little benefit; global batching with title snapshots already allows per-target rendering on flush.
- **Single combined title language override**: Rejected because many anime libraries intentionally pair Romaji series titles with English episode titles (mirroring Shoko Server's own separation of series and episode language preferences).

## Consequences

- `ShokoDenDen` gains multi-channel routing, per-target title language customisation, and a tested `INotificationProvider` seam for `v2.1+` platforms with zero new NuGet dependencies.
- Existing `v1.x` `ShokoDenDen.json` files migrate automatically on load without user intervention; fresh `v2.0` installs start with an empty `Targets` list.
- [ADR-0004](0004-embedded-plugin-configuration-view.md)'s constraint on custom REST endpoints is further relaxed for `POST /api/v3/Plugin/ShokoDenDen/Targets/Test` and `GET /api/v3/Plugin/ShokoDenDen/Targets/Metadata` (both require the `admin` or `init` role, send `no-store` and `nosniff`, and are excluded from Swagger), while configuration persistence and secret masking remain in Shoko Server's `/api/v3/Configuration` pipeline.
