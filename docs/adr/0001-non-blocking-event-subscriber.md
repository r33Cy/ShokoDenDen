# ADR-0001: Non-Blocking Event Subscriber with Bounded Serial Delivery Queue

- **Status**: Accepted
- **Date**: 2026-06-08 (updated 2026-12-02 for Shoko v6 and burst rate-limiting)

## Context

ShokoDenDen listens to internal Shoko Server events (`IVideoService`, `IVideoReleaseService`, `IMetadataService`) and sends HTTP `POST` requests to Discord Webhooks. Two failure modes exist in real usage:

1. Running synchronous or unguarded handlers on Shoko's event threads risks stalling file hashing/matching pipelines or crashing Shoko Server when Discord is unreachable.
2. Dropping a 12–24 episode season pack fires bursts of events simultaneously. Firing unqueued concurrent `POST` requests immediately trips Discord's webhook rate limit (~5 requests / 2 seconds), scrambles message ordering, and leaves untracked tasks running during server shutdown.

## Decision

1. Subscribe to Shoko events inside a `BackgroundService` (`EventSubscriberService`), attaching handlers on start and detaching them on stop.
2. Wrap all event handlers in `try-catch` blocks, logging exceptions via `ILogger` rather than propagating them back to Shoko.
3. Have event handlers push formatted notifications non-blockingly (`TryWrite`) into a bounded `System.Threading.Channels.Channel<NotificationEnvelope>` (dropping excess items with a warning if full).
4. Drain the channel sequentially in `ExecuteAsync`, delivering one payload at a time through `DiscordWebhookClient` (which obeys Discord's `Retry-After` header on HTTP `429` and respects the shutdown `CancellationToken`).

## Consequences

- Shoko Server's core pipelines remain isolated from webhook latency and transient network errors.
- Season-pack bursts are delivered in order without hammering Discord's rate limit or exhausting memory.
- Shutdown cancels in-flight waits cleanly and unsubscribes all event handlers.
