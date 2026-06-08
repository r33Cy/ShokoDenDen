# Shoko Server Event System

## Overview
Shoko Server utilizes a robust event-driven architecture, exposing strongly-typed events through various core services. Plugins can subscribe to these events by injecting the respective services via Dependency Injection (usually during `IHostedService` initialization or service registration).

## Key Event Services

### 1. `IVideoService`
Handles events relating to physical video files and their discovery or lifecycle.
- `VideoFileDetected`: Dispatched when a video file is first detected (before hashing or mapping).
- `VideoFileHashed`: Dispatched when a file has been successfully hashed and added to the database.
- `VideoFileRelocated`: Dispatched when a file is moved or renamed.
- `VideoFileDeleted`: Dispatched when a file is removed.

### 2. `IMetadataService`
Handles events relating to the mapping and metadata scraping from providers (AniDB, TMDB, etc.).
- `EpisodeAdded` / `EpisodeUpdated` / `EpisodeRemoved`
- `SeriesAdded` / `SeriesUpdated` / `SeriesRemoved`
- `MovieAdded` / `MovieUpdated` / `MovieRemoved`

### 3. `ISystemService`
Handles global lifecycle events.
- `Started`: The server has fully started.
- `Shutdown`: The server is shutting down.
- `DatabaseBlockedChanged`: Useful for knowing when the database is unavailable for operations.

### Mapping Failure Detection
When Shoko attempts to search for a release (metadata mapping), it dispatches a `VideoReleaseSearchCompletedEventArgs` (though not directly on `IVideoService`, it is likely exposed by a Release service or similar). The `IsSuccessful` property indicates if mapping was successful, and `Exception` can contain details on failures. Additionally, if a file triggers `VideoFileHashed` but subsequent mapping searches fail, the system might not trigger `EpisodeAdded`, leaving the file in an "Unrecognized" state.

## Data Flow Diagram

```mermaid
flowchart LR
    A[Video File Dropped] -->|Detected| B(IVideoService.VideoFileDetected)
    B --> C[File Hashed]
    C -->|Hashed| D(IVideoService.VideoFileHashed)
    D --> E{Metadata Search}
    E -->|Success| F(IMetadataService.EpisodeAdded)
    E -->|Failure| G(Mapping Failed Event)
    
    B -.->|Event| H((Shoko Den Den Plugin))
    D -.->|Event| H
    F -.->|Event| H
    G -.->|Event| H
```
