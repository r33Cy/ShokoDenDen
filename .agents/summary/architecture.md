# System Architecture

## Overview
Shoko Den Den is designed as a dynamically loaded plugin for Shoko Server. Its architecture relies on implementing specific interfaces defined by `Shoko.Abstractions`. 

Currently, the implementation contains a single skeleton file (`Plugin.cs`). The planned architecture (detailed in `.agents/planning/`) involves a background service that listens to Shoko's event bus and dispatches webhook payloads via an HTTP client.

## Planned Architecture Flow
```mermaid
graph TD
    A[Shoko Server Event Bus] -->|VideoFileDetected, EpisodeAdded| B(Event Subscriber Service)
    B --> C[Notification Dispatcher]
    C -->|Read settings| D[(shoko-denden.json)]
    C -->|Generate Payload| E[Discord Webhook Client]
    E --> F((Discord API))
```
