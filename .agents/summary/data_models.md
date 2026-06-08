# Data Models

The codebase is currently in the scaffolding phase and does not have implemented data models.

## Planned Data Models
Based on the detailed design, the following models will be implemented:

1. **`ShokoDenDenSettings`**: 
   - Used for persisting user configuration.
   - Will contain a `string DiscordWebhookUrl` and a map/list of enabled event types.
2. **`DiscordWebhookPayload`**:
   - Matches Discord's API schema.
   - Contains fields like `content`, `embeds`, `title`, `description`, `color`.

```mermaid
classDiagram
    class ShokoDenDenSettings {
        +String DiscordWebhookUrl
        +Dictionary EnabledEvents
    }
    class DiscordWebhookPayload {
        +String content
        +List embeds
    }
    class DiscordEmbed {
        +String title
        +String description
        +Int color
    }
    DiscordWebhookPayload "1" *-- "many" DiscordEmbed
```
