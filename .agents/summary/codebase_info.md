# Codebase Information

## Structure Overview
The Shoko Den Den project is currently in the initial scaffolding phase. The root directory contains:
- `src/ShokoDenDen/`: The main C# class library project.
- `external/ShokoServer/`: A Git submodule pointing to the Shoko Server source code, providing the necessary `Shoko.Abstractions` library for plugin development.
- `.agents/planning/`: Contains the Prompt-Driven Development (PDD) artifacts, research, and detailed design documents.
- `.agents/tasks/`: Contains the generated implementation tasks.

## Technology Stack
- **Primary Language**: C# (C# 11+ / .NET 10.0 based on `ShokoDenDen.csproj`)
- **Framework**: .NET Class Library
- **Dependencies**: `Shoko.Abstractions` (via submodule `external/ShokoServer`)

## Key Entry Points
- `src/ShokoDenDen/Plugin.cs`: The main entry point that implements `Shoko.Plugin.Abstractions.IPlugin` (Note: Needs update to `Shoko.Abstractions.Plugin.IPlugin` per latest Shoko API). It registers the plugin with Shoko Server during startup.

## Component Map
```mermaid
graph TD
    A[ShokoDenDen.sln] --> B(src/ShokoDenDen/ShokoDenDen.csproj)
    B --> C[Plugin.cs]
    B -.-> D[external/ShokoServer/Shoko.Abstractions]
```
