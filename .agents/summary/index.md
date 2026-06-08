# Codebase Knowledge Base

## Introduction
This directory serves as the primary knowledge base for AI assistants interacting with the Shoko Den Den plugin project. When working on tasks in this repository, you should consult this index to determine which file contains the detailed information you need.

## Table of Contents
- [Codebase Info](codebase_info.md): Basic overview, language stack, directory structure, and key entry points. Consult this to understand where everything is located.
- [Architecture](architecture.md): Overview of the system design and the relationship between major components.
- [Components](components.md): Deep dive into the implemented and planned components and their responsibilities.
- [Interfaces](interfaces.md): Key interfaces the plugin relies on or exposes (e.g., `IPlugin`, Discord API).
- [Data Models](data_models.md): Structures and schemas for the plugin's configuration and webhook payloads.
- [Workflows](workflows.md): Step-by-step logic flows for core processes like event dispatching.
- [Dependencies](dependencies.md): External libraries and internal submodules the project relies on.

## Assistant Guidelines
- **Finding Code**: If you need to know where the plugin entry point is, check `codebase_info.md`.
- **Implementing New Events**: If you need to understand how the plugin subscribes to Shoko Server events, consult `architecture.md` and `components.md`.
- **Adding Configuration**: Check `data_models.md` for the current settings schema before adding new configuration properties.
