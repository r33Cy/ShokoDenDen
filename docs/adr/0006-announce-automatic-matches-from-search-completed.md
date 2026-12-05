# ADR-0006: Announce Automatic Matches from SearchCompleted

- **Status**: Accepted (amends [ADR-0005](0005-episode-batching-and-template-editor.md))
- **Date**: 2026-12-05

## Context

`IVideoReleaseService.ReleaseSaved` fires whenever Shoko saves a release, not only when a file is newly matched. Shoko raises it again when it re-saves the same release with new details (for example its daily scan for missing release info), and it raises it before release auto-management, which can then delete the incoming file as a worse copy. Announcing every `ReleaseSaved` posted repeat cards for old files and cards for files Shoko had just deleted.

## Decision

- Automatic matches are announced from `SearchCompleted` when `IsSuccessful && IsSaved`. Shoko raises it after auto-management and sets `IsSaved = false` when it deleted the file.
- `ReleaseSaved` announces only manual links, which no search reports. A link is manual when its `+`-joined `ProviderName` has a `User` part (`User`, or `AniDB+User` from the Web UI's link tool), the same rule as Shoko's `StoredReleaseInfo.HasProviderName`.
- Both paths skip a video whose `ImportedAt` is more than 10 minutes old. Shoko keeps the old import date only when it re-saves the same release, and resets it for a new or different release.
- The `EnabledEvents.ReleaseSaved` setting keeps its name and controls both paths.
- Failed searches post a Manual Interaction Needed card only when `IsSaved` is set. The Web UI's link tool runs a preview search with `saveRelease: false`, which raises `SearchCompleted` with `IsSaved = false`; failures from Shoko's import queue always set it.

## Considered Options

- Hold each `ReleaseSaved` card until that video's `SearchCompleted` arrives, with a timeout for saves no search reports. Correct for every save path, but it needs per-video pending state and timers.
- Send from `ReleaseSaved` unless `ProviderName` names a registered release provider. This also covers releases posted through the API under custom names, but stored names can be composites such as `AniDB+TMDB`, so it needs parsing for little gain.

## Consequences

- A release saved through the API without a `User` part in its provider name gets no card (marked `shortcut:` in `EventSubscriberService`).
- A file re-matched to a different release is still announced, because Shoko resets its import date.
