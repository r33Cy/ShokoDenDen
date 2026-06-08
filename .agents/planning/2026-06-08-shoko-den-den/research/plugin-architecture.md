# Shoko Server Plugin Architecture

## Overview
Shoko Server plugins are standard `.NET` class libraries that integrate into Shoko Server's core functionality through a series of specific interfaces exposed in the `Shoko.Abstractions` library.

## Core Interfaces
- **`IPlugin`**: The primary interface for any plugin. It defines basic metadata such as `ID`, `Name`, `Description`, `EmbeddedThumbnailResourceName`, and a method `GetPages()` for UI integration.
- **`IPluginServiceRegistration`**: Optional. If a plugin needs to register custom services or background tasks (`IHostedService`) within the Dependency Injection (DI) container, it can implement this interface which exposes `RegisterServices(IServiceCollection serviceCollection, IApplicationPaths applicationPaths)`.
- **`IPluginApplicationRegistration`**: Optional. If a plugin needs to hook into the Application Builder lifecycle, it implements this interface.
- **`IApplicationPaths`**: Provides the paths to standard directories, including `PluginsPath`, `ConfigurationsPath`, and `DataPath`.

## Web UI Integration
The `IPlugin` interface provides a `GetPages()` method that returns a list of `PluginPage` objects. A `PluginPage` contains a `Name`, a `Url` (relative or absolute), and a `CanEmbed` boolean. This means our plugin can expose its own API endpoints and serve its own configuration HTML/JS page. The main Shoko Server UI will then display our plugin's page embedded directly within its own web interface.

## Configuration
Plugins must manage their own specific settings. The `IApplicationPaths.ConfigurationsPath` provides the standard directory for plugins to store their JSON configuration files. The plugin can use `System.Text.Json` to read and write its settings here during initialization or operation.

## Architecture Diagram

```mermaid
graph TD
    A[Shoko Server Core] -->|Loads| B[PluginAssembly.dll]
    B --> C{Implements}
    C -->|Metadata & Basic Info| D[IPlugin]
    C -->|Optional| E[IPluginServiceRegistration]
    C -->|Optional| F[IPluginApplicationRegistration]
    E -.->|Registers Services in| G[IServiceCollection]
    G -.->|Exposes| H[Event Subscribers / Background Tasks]
```
