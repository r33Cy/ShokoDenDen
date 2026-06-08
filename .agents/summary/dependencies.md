# External Dependencies

## Currently Integrated
- **`Shoko.Abstractions`**: Referenced via the `external/ShokoServer` submodule. This provides the primary API and interfaces required to develop a plugin for Shoko Server.

## Planned Dependencies
- **`System.Text.Json`**: Will be used for handling all JSON serialization for reading/writing configuration files and communicating with the Discord API.
- **`System.Net.Http`**: Will be used to manage outbound HTTP requests to Webhooks.
- **`Microsoft.Extensions.DependencyInjection`**: Used for registering services and resolving dependencies.
- **`Microsoft.Extensions.Hosting`**: Used for background services (`IHostedService`).
