# Discord Webhook Integration

## Overview
Discord allows servers to receive incoming messages via Webhooks. A webhook is simply a unique URL that accepts `HTTP POST` requests containing a JSON payload.

## Webhook Payload Structure
Discord supports rich formatting through "Embeds". A typical payload structure for Shoko Den Den would look like:

```json
{
  "content": "A new video file was detected!",
  "embeds": [
    {
      "title": "[SubsPlease] One Piece - 1060 (1080p).mkv",
      "description": "File has been detected and is queued for hashing.",
      "color": 3447003,
      "fields": [
        {
          "name": "Location",
          "value": "F:\\Anime\\[SubsPlease] One Piece - 1060 (1080p).mkv"
        }
      ],
      "footer": {
        "text": "Shoko Den Den"
      },
      "timestamp": "2026-06-08T12:00:00.000Z"
    }
  ]
}
```

## .NET Implementation
In a `.NET` environment like Shoko Server, the integration will utilize:
1. `System.Net.Http.HttpClient`: To send the asynchronous `POST` requests.
2. `System.Text.Json`: To serialize the payload objects into JSON.

The plugin will maintain an `HttpClient` instance (preferably via `IHttpClientFactory` if registered in DI, or as a static/singleton instance to prevent socket exhaustion) and post the serialized data to the webhook URL configured by the user.

## Data Flow
```mermaid
sequenceDiagram
    participant Shoko as Shoko Event Service
    participant DenDen as Shoko Den Den Plugin
    participant Discord as Discord API
    
    Shoko->>DenDen: Event (e.g. VideoFileDetected)
    activate DenDen
    DenDen->>DenDen: Construct Webhook Payload (JSON)
    DenDen->>Discord: HTTP POST (Webhook URL)
    Discord-->>DenDen: 204 No Content
    deactivate DenDen
```
