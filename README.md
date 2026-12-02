# ShokoDenDen 🐚

<p align="center">
  <img src="assets/logo.png" alt="ShokoDenDen Logo" width="200"/>
  <br>
  <b><i>"Purupurupuru... New anime file detected!"</i></b>
  <br>
  <sub>A Discord Webhook notification plugin for Shoko Server v6.</sub>
</p>

ShokoDenDen is a background notification plugin for Shoko Server v6 (`.NET 10.0`). It listens to Shoko's file, release-matching, and metadata events and posts Discord embeds with local poster and backdrop artwork, media details, and Shoko Web UI links without blocking Shoko Server.

## ✨ Features

- Queues events into a bounded `256`-item channel and sends them one at a time in the background, backing off when Discord returns `429 Retry-After`.
- Uses separate card layouts for matched episodes, matched movies, new series, and failed matches (Manual Interaction Needed). Uploads local poster and backdrop artwork via `multipart/form-data`, and falls back to plain JSON if an upload fails.
- Reloads `templates.json` live when you edit card titles, descriptions, colours, artwork toggles, or `{token}` fields, with no restart required.
- Configures directly in the Shoko Server Web UI, with masked webhook storage and buttons to test the webhook or reset templates to defaults.

## 📡 Supported Events

| Setting | Shoko Event | Default | Notification Card |
| --- | --- | --- | --- |
| `ReleaseSaved` | `IVideoReleaseService.ReleaseSaved` | Enabled | Episode Matched or Movie Matched (templated) |
| `MappingFailed` | `IVideoReleaseService.SearchCompleted` (`!IsSuccessful && !IsCancelled`) | Enabled | Manual Interaction Needed (templated) |
| `SeriesAdded` | `IMetadataService.SeriesAdded` (`IShokoSeries`) | Disabled | Series Added (templated) |
| `VideoFileDetected` | `IVideoService.VideoFileDetected` | Disabled | Compact file embed |
| `VideoFileHashed` | `IVideoService.VideoFileHashed` (new files only) | Disabled | Compact file embed |
| `VideoFileRelocated` | `IVideoService.VideoFileRelocated` | Disabled | Compact file embed |
| `VideoFileDeleted` | `IVideoService.VideoFileDeleted` | Disabled | Compact file embed |

## 📦 Installation

Requires **Shoko Server v6**. Choose either the pre-built release or build the DLL from source, then copy it into Shoko Server's `plugins/` folder.

### Option 1: Download the Pre-Built DLL (Recommended)

For most users, grab the latest `ShokoDenDen.dll` from [GitHub Releases](https://github.com/r33Cy/ShokoDenDen/releases). No extra files or dependencies are needed.

### Option 2: Build from Source

Requires the **.NET 10.0 SDK**:

```sh
git clone --recurse-submodules https://github.com/r33Cy/ShokoDenDen.git
cd ShokoDenDen
dotnet build src/ShokoDenDen/ShokoDenDen.csproj -c Release
```

The built plugin DLL is output to `src/ShokoDenDen/bin/Release/net10.0/ShokoDenDen.dll` (`Shoko.Abstractions.dll` is intentionally excluded).

On Windows, you can also run `powershell -ExecutionPolicy Bypass -File scripts\build.ps1` (supports `-Clean`, `-Test`, `-Configuration Release|Debug`, and `-InstallPath <plugins-folder>`).

### Install & Register in Shoko Server

1. Copy `ShokoDenDen.dll` into Shoko Server's `plugins` folder. Putting it in its own subfolder (such as `<ShokoDataPath>/plugins/ShokoDenDen/ShokoDenDen.dll`) keeps things tidy, though dropping it straight into `plugins/` works too.

   Default `plugins` locations:
   - Windows: `%ProgramData%\ShokoServer\plugins\` (or `%ProgramData%\Shoko.CLI\plugins\`)
   - Linux / macOS: `~/.shoko/Shoko.CLI/plugins/`
   - Docker: `<shoko-config-volume>/plugins/` (typically `/home/shoko/.shoko/Shoko.CLI/plugins/`)
   - Custom home (`SHOKO_HOME` or `--home`): `<SHOKO_HOME>/plugins/`

2. Restart Shoko Server. On startup, Shoko Server v6 scans the `plugins/` folder, registers `ShokoDenDen`, and enables it automatically with no registration file needed. Confirm `ShokoDenDen` appears under **Plugins** in the Shoko Web UI, then add your webhook URL.

## ⚙️ Configuration

Open the **ShokoDenDen** settings section in the Shoko Server Web UI:

- Discord Webhook URL: HTTPS webhook URL from Discord (`https://discord.com/api/webhooks/...`, `discordapp.com`, `ptb.discord.com`, or `canary.discord.com`). Stored masked as a password field; non-HTTPS and non-Discord URLs are rejected.
- Shoko Web UI Base URL: optional base URL of your Shoko Server Web UI (e.g. `https://shoko.example.com`) so embed titles link back to Shoko.
- Instance Name: optional author label at the top of embeds (defaults to `ShokoDenDen`).
- Enabled Events: per-event toggles for the events listed above.
- Test Webhook: sends a sample Episode Matched card using your current `templates.json`, Instance Name, and Shoko Web UI Base URL.
- Reset Templates to Defaults: overwrites `templates.json` with the built-in default layouts.

> [!TIP]
> After saving your Discord Webhook URL, click **Test Webhook** to preview your active `templates.json` layout in Discord before waiting for a library event.

## 🎨 Custom Templates (`templates.json`)

On the first notification or **Test Webhook** click, ShokoDenDen writes a default template file at:

```text
<ConfigurationsPath>/7e4c8d1b-3f5a-4b92-8e61-2d0a9f3c5b74/templates.json
```

ShokoDenDen watches the file's last-modified time and reloads it on the next notification. If the file is unreadable or has invalid JSON, it logs a warning and keeps using the last valid templates.

The file defines four cards: `EpisodeMatched`, `MovieMatched`, `SeriesAdded`, and `ManualInteractionNeeded`. Colours accept `#RRGGBB`, `#RGB`, `0xRRGGBB`, bare 6-digit hex, or decimal RGB integers (`0` to `16777215`). `ShowPoster` and `ShowBackdrop` toggle the thumbnail and main image, and local artwork files over 4 MB are skipped. Fields whose `{token}` placeholders all resolve empty are dropped, and rendered embeds are trimmed to fit Discord's character and field limits.

### 🏷️ Available Tokens

- Embed: `{embed.title}`, `{embed.status}`, `{embed.url}`
- Series: `{series.title}`, `{series.year}`, `{series.type}`, `{series.overview}`, `{series.rating}`, `{series.genres}`
- Episode & TMDB: `{episode.code}`, `{episode.title}`, `{episode.overview}`, `{episode.air_date}`, `{tmdb.season}`, `{tmdb.episode}`, `{tmdb.season_padded}`, `{tmdb.episode_padded}`
- Media: `{media.source}`, `{media.resolution}`, `{media.hdr}`, `{media.quality}`, `{media.video_codec}`, `{media.audio_codec}`, `{media.audio_channels}`, `{media.codecs}`, `{media.languages}`, `{media.subtitles}`
- Release & File: `{release.group}`, `{release.provider}`, `{release.filename}`, `{release.code_block}`, `{file.name}`, `{file.path}`, `{file.size}`, `{file.ed2k}`
- Links & Errors: `{links}`, `{link.anidb}`, `{link.tmdb}`, `{link.mal}`, `{link.imdb}`, `{error.message}`

## 🛠️ Development & Testing

If you already cloned the repository and need to initialise the `external/ShokoServer` submodule or run the unit tests:

```sh
git submodule update --init --recursive
dotnet build
dotnet test
```
