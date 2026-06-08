# Workflows

The current implemented codebase does not have active workflows.

## Planned Workflows
1. **Plugin Initialization Workflow**:
   - Shoko Server detects `ShokoDenDen.dll`.
   - Shoko calls the plugin registration interfaces.
   - The plugin injects its `IHostedService` and settings provider into the DI container.
2. **Notification Workflow**:
   ```mermaid
   sequenceDiagram
       participant Shoko as Shoko Services
       participant Subscriber as Event Subscriber
       participant Dispatcher as Dispatcher
       participant Discord as Discord API
       
       Shoko->>Subscriber: Event Raised (e.g. VideoFileDetected)
       Subscriber->>Dispatcher: DispatchFileDetectedAsync()
       Dispatcher->>Dispatcher: Check Settings
       Dispatcher->>Dispatcher: Generate Payload
       Dispatcher->>Discord: HTTP POST Payload
   ```
