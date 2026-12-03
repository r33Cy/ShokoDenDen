# ShokoDenDen 🐚

<p align="center">
  <img src="assets/logo.png" alt="ShokoDenDen Logo" width="200"/>
  <br>
  <b><i>"Purupurupuru... New anime file detected!"</i></b>
  <br>
  <sub>A Discord Webhook notification plugin for Shoko Server v6.</sub>
</p>

ShokoDenDen is a background notification plugin for Shoko Server v6 (`.NET 10.0`). It listens to Shoko's file, release-matching, and metadata events and sends Discord embeds with poster and backdrop artwork, media details, and Shoko Web UI links without blocking Shoko Server.

## ✨ Features

ShokoDenDen places incoming library events into a bounded `256`-item channel and delivers them sequentially in the background, backing off when Discord returns `429 Retry-After`.

Matched episodes, matched movies, newly added series, and failed matches (Manual Interaction Needed) each have their own layout in `templates.json`. Poster and backdrop artwork uses Shoko's remote HTTPS image URLs when available (so Discord mobile shows text notifications instead of "Sent an image") and falls back to `multipart/form-data` uploads for local-only artwork, falling back to plain JSON if an upload fails. When you edit card titles, descriptions, colours, artwork toggles, or `{token}` fields in `templates.json`, the plugin reloads them on the next notification with no restart needed.

You can configure the plugin inside Shoko Server Web UI, where the webhook URL stays masked and buttons let you send a test card or reset templates to defaults.

## 📡 Supported events

| Setting | Shoko Event | Default | Notification Card |
| --- | --- | --- | --- |
| `ReleaseSaved` | `IVideoReleaseService.ReleaseSaved` | Enabled | Episode Matched or Movie Matched (templated) |
| `MappingFailed` | `IVideoReleaseService.SearchCompleted` (`!IsSuccessful && !IsCancelled`) | Enabled | Manual Interaction Needed (templated) |
| `SeriesAdded` | `IMetadataService.SeriesAdded` (`IShokoSeries`) | Disabled | Series Added (templated) |
| `VideoFileDetected` | `IVideoService.VideoFileDetected` | Disabled | Compact file embed |
| `VideoFileHashed` | `IVideoService.VideoFileHashed` (new files only) | Disabled | Compact file embed |
| `VideoFileRelocated` | `IVideoService.VideoFileRelocated` | Disabled | Compact file embed |
| `VideoFileDeleted` | `IVideoService.VideoFileDeleted` | Disabled | Compact file embed |

## 📸 Notification samples

ShokoDenDen populates whichever fields Shoko has metadata for and omits any empty fields automatically.

| Video file detected | Video file hashed |
| --- | --- |
| ![Video file detected](assets/samples/video-file-detected.png) | ![Video file hashed](assets/samples/video-file-hashed.png) |

| Series added |
| --- |
| ![Series added](assets/samples/series-added.png) |

| Episode matched (minimal metadata) | Episode matched (full metadata) |
| --- | --- |
| ![Episode matched with minimal metadata](assets/samples/episode-matched.png) | ![Episode matched with full metadata](assets/samples/episode-matched-rich.png) |

| Video file relocated | Video file deleted |
| --- | --- |
| ![Video file relocated](assets/samples/video-file-relocated.png) | ![Video file deleted](assets/samples/video-file-deleted.png) |

## 📦 Installation

ShokoDenDen requires Shoko Server v6. You can install it directly inside Shoko Web UI using the plugin repository manifest, or manually copy the DLL into Shoko Server's `plugins` folder.

### Install via Plugin Management (Recommended)

1. In Shoko Web UI, open **Settings → Plugin Management → Repositories** and add the manifest URL:

   ```text
   https://raw.githubusercontent.com/r33Cy/ShokoDenDen/metadata/manifest.json
   ```

2. Open the **Browse** tab and install **ShokoDenDen**.
3. Restart Shoko Server when prompted, then confirm **ShokoDenDen** is enabled under **Installed** before opening its settings (the dedicated **Plugins** sidebar entry only appears once the plugin is enabled). Future releases will appear under **Updates**.

### Manual installation

If you would rather install the DLL by hand or compile it yourself, follow the steps below.

#### Download the pre-built DLL

Most users can grab `ShokoDenDen.dll` (and its matching `ShokoDenDen.dll.sha256` checksum) from [GitHub Releases](https://github.com/r33Cy/ShokoDenDen/releases). The single DLL is self-contained and needs no extra files or dependencies.

#### Build from source

You need the `.NET 10.0 SDK` installed:

```sh
git clone --recurse-submodules https://github.com/r33Cy/ShokoDenDen.git
cd ShokoDenDen
dotnet build src/ShokoDenDen/ShokoDenDen.csproj -c Release
```

The build writes the plugin to `src/ShokoDenDen/bin/Release/net10.0/ShokoDenDen.dll`, leaving `Shoko.Abstractions.dll` out of the output folder.

On Windows, you can run `powershell -ExecutionPolicy Bypass -File scripts\build.ps1`, which accepts `-Clean`, `-Test`, `-Configuration Release|Debug`, and `-InstallPath <plugins-folder>`.

#### Install in Shoko Server

1. Copy `ShokoDenDen.dll` into Shoko Server's `plugins` folder. Placing it in a subfolder such as `<ShokoDataPath>/plugins/ShokoDenDen/ShokoDenDen.dll` keeps the directory tidy, though copying it directly into `plugins/` also works.

   Default `plugins` locations:
   - Windows: `%ProgramData%\ShokoServer\plugins\` (or `%ProgramData%\Shoko.CLI\plugins\`)
   - Linux / macOS: `~/.shoko/Shoko.CLI/plugins/`
   - Docker: `<shoko-config-volume>/plugins/` (typically `/home/shoko/.shoko/Shoko.CLI/plugins/`)
   - Custom home (`SHOKO_HOME` or `--home`): `<SHOKO_HOME>/plugins/`

2. Restart Shoko Server. At startup, Shoko Server v6 scans `plugins/`, registers `ShokoDenDen`, and adds it to **Plugin Management**. Confirm `ShokoDenDen` appears and is enabled there before opening its settings; the dedicated **Plugins** sidebar entry only appears once the plugin is enabled.

   ![ShokoDenDen in Plugin Management](assets/samples/plugin-management.png)

## ⚙️ Configuration

Once ShokoDenDen is enabled in Plugin Management, open Settings in Shoko Server Web UI, look under Plugins for ShokoDenDen, and select Settings (you can also open the embedded page in a new browser tab).

![ShokoDenDen Settings in Shoko Web UI](assets/samples/settings.png)

- Discord Webhook URL accepts an HTTPS webhook URL from `discord.com`, `discordapp.com`, `ptb.discord.com`, or `canary.discord.com`. Shoko Server masks the stored value in the UI, and saves reject non-empty URLs that do not match an HTTPS Discord webhook endpoint while allowing blank values.
- Shoko Web UI Base URL sets the optional base address of your Shoko Web UI (such as `https://shoko.example.com` or `http://10.0.0.32:8111/webui`) so embed titles link back to Shoko. Non-empty values must be valid HTTP or HTTPS URLs, and trailing `/webui` segments are handled without doubling.
- Instance Name sets an optional author label at the top of embeds and defaults to `ShokoDenDen`.
- Enabled Events toggles which Shoko Server events send notifications.
- Test Webhook sends a sample Episode Matched card using your active `templates.json`, Instance Name, and Shoko Web UI Base URL.
- Reset Templates to Defaults restores `templates.json` to the built-in card layouts.

After saving your Discord Webhook URL, use Test Webhook to preview your `templates.json` layout in Discord without waiting for a library event.

## 🎨 Custom templates

On the first notification or Test Webhook click, ShokoDenDen creates a default template file at:

```text
<ConfigurationsPath>/7e4c8d1b-3f5a-4b92-8e61-2d0a9f3c5b74/templates.json
```

The plugin checks the file's last-modified time and reloads it on the next notification. When the file is unreadable or contains invalid JSON, ShokoDenDen logs a warning and keeps using its last valid templates.

The file configures four cards: `EpisodeMatched`, `MovieMatched`, `SeriesAdded`, and `ManualInteractionNeeded`. Colours accept `#RRGGBB`, `#RGB`, `0xRRGGBB`, bare 6-digit hex, or decimal RGB integers from `0` to `16777215`. `ShowPoster` and `ShowBackdrop` control thumbnail and main image attachments, and local artwork files larger than 4 MB are skipped. Fields whose `{token}` placeholders all evaluate empty are dropped, and rendered embeds are truncated when needed to fit Discord's character and field limits.

### 🏷️ Available tokens

- Embed: `{embed.title}`, `{embed.status}`, `{embed.url}`
- Series: `{series.title}`, `{series.year}`, `{series.type}`, `{series.overview}`, `{series.rating}`, `{series.genres}`
- Episode and TMDB: `{episode.code}`, `{episode.title}`, `{episode.overview}`, `{episode.air_date}`, `{tmdb.season}`, `{tmdb.episode}`, `{tmdb.season_padded}`, `{tmdb.episode_padded}`
- Media: `{media.source}`, `{media.resolution}`, `{media.hdr}`, `{media.quality}`, `{media.video_codec}`, `{media.audio_codec}`, `{media.audio_channels}`, `{media.codecs}`, `{media.languages}`, `{media.subtitles}`
- Release and file: `{release.group}`, `{release.provider}`, `{release.filename}`, `{release.code_block}`, `{file.name}`, `{file.path}`, `{file.size}`, `{file.ed2k}`
- Links and errors: `{links}`, `{link.anidb}`, `{link.tmdb}`, `{link.mal}`, `{link.imdb}`, `{error.message}`

## 🛠️ Development and testing

If you cloned the repository without submodules, initialise them first and run both the C# and embedded UI test suites:

```sh
git submodule update --init --recursive
dotnet build
dotnet test
node --test tests/ShokoDenDen.Tests/Web/settings.test.mjs
```
