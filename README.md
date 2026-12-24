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

ShokoDenDen sends events to one or more named notification targets (`Targets`), each with its own `EnabledEvents` toggles, optional `InstanceName`, and separate Series Title and Episode Title language overrides (defaulting to Follow Shoko Server). Each target gets its own bounded `256`-item background delivery lane, so a slow, offline, or `429 Retry-After` rate-limited target never delays the others.

Matched episodes, matched movies, batched episodes, newly added series, and failed matches (Manual Interaction Needed) each have their own layout in `templates.json`. Poster and backdrop artwork uses Shoko's remote HTTPS image URLs when available (so Discord mobile shows text notifications instead of "Sent an image") and falls back to `multipart/form-data` uploads for local-only artwork, falling back to plain JSON if an upload fails. When you edit card titles, descriptions, colours, artwork toggles, or `{token}` fields in `templates.json`, the plugin reloads them on the next notification with no restart needed.

Batching is off by default. Turn it on and episodes matched for the same series within a short window are rolled into one summary card with the episode range, total size, release groups, and qualities, so a season import doesn't post one embed per file. Video file events (detected, hashed, relocated, deleted), failed matches, and release deletions are rolled up the same way, one card per event type listing the file names in alphabetical order.

You can manage targets inside Shoko Server Web UI, where each target's webhook URL stays masked. Buttons let you send a test card to a single target (saved or unsaved draft), run Test All Targets across every enabled target, or reset templates to defaults. A Templates tab lets you edit every card visually or as raw JSON and shows a live Discord preview as you type.

## 📡 Supported events

Event toggles are configured per target. The Default column shows what a newly created target starts with.

| Setting | Shoko Event | Default | Notification Card |
| --- | --- | --- | --- |
| `ReleaseSaved` | `IVideoReleaseService.SearchCompleted` (match found and file kept), or `ReleaseSaved` for manual links | Enabled | Episode Matched, Movie Matched, or Episodes Batched (templated) |
| `MappingFailed` | `IVideoReleaseService.SearchCompleted` (`!IsSuccessful && !IsCancelled && IsSaved`) | Enabled | Manual Interaction Needed (templated) |
| `SeriesAdded` | `IMetadataService.SeriesAdded` (`IShokoSeries`) | Disabled | Series Added (templated) |
| `SeriesRemoved` | `IMetadataService.SeriesRemoved` (`IShokoSeries`) | Disabled | Compact Series Removed embed |
| `ReleaseDeleted` | `IVideoReleaseService.ReleaseDeleted` (skips re-match replacements) | Disabled | Compact Release Deleted embed |
| `VideoFileDetected` | `IVideoService.VideoFileDetected` | Disabled | Compact file embed |
| `VideoFileHashed` | `IVideoService.VideoFileHashed` (new files only) | Disabled | Compact file embed |
| `VideoFileRelocated` | `IVideoService.VideoFileRelocated` | Disabled | Compact file embed |
| `VideoFileDeleted` | `IVideoService.VideoFileDeleted` | Disabled | Compact file embed (Duplicate File Removed when another copy stays in the library) |

With Episode Batching enabled (see Configuration below), matched episodes arrive as Episodes Batched cards and the four video file events, failed matches, and release deletions arrive as summary cards such as "Video Files Hashed (5)", "Manual Interaction Needed (3)", or "Releases Deleted (10)". A single failed match below Minimum Batch Size still uses your Manual Interaction Needed template; the summary card has a fixed layout. When Shoko deletes a file because another copy of it is already in the library (for example, with automatic duplicate removal on import), the card says Duplicate File Removed and names the copy that was kept. Those are batched apart from real deletes. Deleting a series with its files sends one Releases Deleted card instead of one card per file. Movies and series added or removed are never batched.

ShokoDenDen sends a matched card only after Shoko has decided to keep the file, so a file that Shoko's automatic delete on import removes gets no card. If Shoko saves a release again for a file it already had (for example to fill in missing audio languages), you won't get a second card.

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

### 🗂️ Batched cards

With Episode Batching on, events that arrive close together are rolled into one summary card.

| Video files detected | Video files hashed |
| --- | --- |
| ![Batched video files detected](assets/samples/video-file-detected-batch.png) | ![Batched video files hashed](assets/samples/video-file-hashed-batch.png) |

| Episodes matched |
| --- |
| ![Batched episodes matched](assets/samples/episode-matched-batch.png) |

| Video files relocated | Video files deleted |
| --- | --- |
| ![Batched video files relocated](assets/samples/video-file-relocated-batched.png) | ![Batched video files deleted](assets/samples/video-file-deleted-batch.png) |

| Duplicate files removed |
| --- |
| ![Batched duplicate files removed](assets/samples/duplicate-video-file-deleted-batch.png) |

## 📦 Installation

ShokoDenDen requires Shoko Server 6.0.1 or later. Shoko Server 6.0.0 won't load it or offer it as an update, so update Shoko first. You can install it directly inside Shoko Web UI using the plugin repository manifest, or manually copy the DLL into Shoko Server's `plugins` folder.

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

### 🎯 Targets

Fresh `v2.0` installs start with an empty `Targets` list. Select **+ Add Target** to create a destination, then edit, enable, disable, or delete it inline (deleting asks for confirmation inside the card).

- Name labels the target in the UI and logs. Each target also keeps its own internal ID.
- Type selects the provider (`Discord` is built into `v2.0`).
- Discord Webhook URL accepts an HTTPS webhook URL from `discord.com`, `discordapp.com`, `ptb.discord.com`, or `canary.discord.com`. Shoko Server masks stored URLs in the UI. Enabled targets require a valid URL, while disabled drafts can be left blank. Two targets can share the same webhook URL if you want different event routing or title languages in one channel.
- Series Title Language and Episode Title Language can each override the language for that target independently, such as Romaji series titles paired with English episode titles. Both default to Follow Shoko Server. When an override language is missing for a title, ShokoDenDen falls back to Shoko's default title.
- Instance Name sets an optional per-target author label. Leaving it blank uses the global Instance Name, or `ShokoDenDen` if that is also blank.
- Enabled Events picks which of the 9 Shoko events are sent to that target.
- Test sends a sample Episode Matched card for that target using its title language overrides and instance name, whether the target is already saved or still an unsaved draft. Test All Targets sends a test card to every enabled target at once.

| Notification Targets | Editing a target |
| --- | --- |
| ![Notification Targets list in ShokoDenDen](assets/samples/notification-targets.png) | ![Editing a notification target in ShokoDenDen](assets/samples/notification-targets-edit-target.png) |

### 🔁 Upgrading from `v1.x`

ShokoDenDen migrates `v1.x` configuration files automatically when Shoko Server loads them. If your old file had a non-empty `DiscordWebhookUrl`, it becomes an enabled `Default Discord` target carrying over your previous `EnabledEvents`. If the old webhook URL was blank, `Targets` starts empty.

### 🌐 General

- Shoko Web UI Base URL sets the optional base address of your Shoko Web UI (such as `https://shoko.example.com` or `http://10.0.0.32:8111/webui`) so embed titles link back to Shoko. Non-empty values must be valid HTTP or HTTPS URLs, and trailing `/webui` segments are handled without doubling.
- Instance Name sets an optional global author label at the top of embeds and defaults to `ShokoDenDen`.

### 🗂️ Episode batching

![Episode Batching settings in ShokoDenDen](assets/samples/settings-episode-batching.png)

Batching is global across all targets and off by default. When a batch flushes, each matching target receives a card rendered with its own title language overrides and instance name.

- Debounce Window (`5` to `300` seconds, default `30`) is how long to wait for another episode of the same series, or another file event of the same type. Each new arrival restarts the wait.
- Max Wait (`5` to `600` seconds, default `120`) is the longest a batch can stay open, counted from its first item. It can't be shorter than the debounce window.
- Minimum Batch Size (`2` to `50`, default `2`): batches smaller than this are sent as the normal single cards.
- A batch is sent straight away once it reaches 50 items, and anything still waiting is sent when Shoko Server shuts down.

After saving a target's Discord Webhook URL, use Test (or Test All Targets) to preview your `templates.json` layout in Discord without waiting for a library event.

### 🖌️ Templates tab

The Templates tab edits `templates.json` without leaving Shoko Web UI. You'll need an administrator account.

- Pick any of the five cards and edit it in the Visual editor (title, description, colour picker, poster and backdrop toggles, and a field list you can add to, remove from, and reorder) or switch to Raw JSON. Both views stay in sync. The Manual Interaction Needed card never has artwork, so its poster and backdrop toggles are greyed out.
- The Token Reference lists every `{token}` by category. Click one to insert it at the cursor in the last template input you edited, or to copy it if you haven't picked an input yet.
- The Live Preview redraws the card on every edit using realistic sample values and your Instance Name, and hides fields whose tokens would come out empty, as the real notification does.
- Save Templates checks colours and fields before writing the file, Discard Changes reverts unsaved edits, and Reset Templates to Defaults restores the built-in layouts after you confirm. Resetting overwrites all your custom cards.

| Visual editor | Raw JSON |
| --- | --- |
| ![Visual template editor](assets/samples/setting-template-edit-visual-1.png)<br>![Visual template editor field list](assets/samples/setting-template-edit-visual-2.png) | ![Raw JSON template editor](assets/samples/setting-template-edit-json.png) |

| Token Reference | Live Preview |
| --- | --- |
| ![Token Reference](assets/samples/setting-template-token-reference.png) | ![Live Preview](assets/samples/setting-template-live-preview.png) |

## 🎨 Custom templates

On the first notification or test notification, ShokoDenDen creates a default template file at:

```text
<ConfigurationsPath>/7e4c8d1b-3f5a-4b92-8e61-2d0a9f3c5b74/templates.json
```

You can edit it from the Templates tab or directly on disk. The plugin checks the file's last-modified time and reloads it on the next notification. When the file is unreadable or contains invalid JSON, ShokoDenDen logs a warning and keeps using its last valid templates.

The file configures five cards: `EpisodeMatched`, `MovieMatched`, `EpisodesBatched`, `SeriesAdded`, and `ManualInteractionNeeded`. If your `templates.json` came from an older version without `EpisodesBatched`, the default batch card is added on load and your other cards are left alone. Colours accept `#RRGGBB`, `#RGB`, `0xRRGGBB`, bare 6-digit hex, or decimal RGB integers from `0` to `16777215`. `ShowPoster` and `ShowBackdrop` control thumbnail and main image attachments, and local artwork files larger than 4 MB are skipped. Fields whose `{token}` placeholders all evaluate empty are dropped, and rendered embeds are truncated when needed to fit Discord's character and field limits.

### 🏷️ Available tokens

- Embed: `{embed.title}`, `{embed.status}`, `{embed.url}`
- Series: `{series.title}`, `{series.year}`, `{series.type}`, `{series.overview}`, `{series.rating}`, `{series.genres}`
- Episode and TMDB: `{episode.code}`, `{episode.title}`, `{episode.overview}`, `{episode.air_date}`, `{tmdb.season}`, `{tmdb.episode}`, `{tmdb.season_padded}`, `{tmdb.episode_padded}`
- Batch (`EpisodesBatched` only): `{batch.count}` (such as `12`), `{batch.episodes}` (a compressed range such as `E01–E05, E07, S01`, where `S` marks specials), `{batch.total_size}` (such as `14.8 GB`), `{batch.groups}`, `{batch.qualities}`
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
