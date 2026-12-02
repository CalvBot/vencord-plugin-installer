# Vencord Plugin Installer

Adds extra plugins to [Vencord](https://vencord.dev/) on Windows.

## Install

1. Install [Vencord](https://vencord.dev/download/) and open Discord once.
2. Download `VencordPluginInstaller.exe` from the
   [latest release](https://github.com/CalvBot/vencord-plugin-installer/releases/latest) and run it.
   If Windows says it doesn't know the publisher, choose **More info**, then **Run anyway**.
3. Tick the plugins you want and click **Install**. It takes a minute or two.

Run it again to update, or to change which plugins you have. To go back to plain Vencord, run
Vencord's own installer and choose Repair.

## Plugins

| Plugin | What it does |
| --- | --- |
| [ShareMedia](https://github.com/CalvBot/vencord-share-media) | `/share <link>` posts the video, GIF or images of a post on X or a pin on Pinterest as files |
| [VoiceStreams](https://github.com/CalvBot/vencord-voicestreams) | Each person in a voice call gets their own app in the volume mixer |
| [VideoCompressor](https://github.com/CalvBot/vencord-video-compressor) | Trims and compresses videos that are too big to upload |

## How it works

Vencord can't load a plugin from a file: plugins are built into it. So the installer builds Vencord
with your plugins on your own PC:

- It downloads Node.js, Vencord's source and the plugins' source. The plugins come from the
  repositories listed in [plugins.json](plugins.json).
- It builds Vencord and copies the result into `%APPDATA%\Vencord\dist`, where Vencord loads from.
- It closes Discord, switches the plugins on and opens Discord again, unless you untick that box.

It needs no administrator rights and installs nothing system-wide. Everything it keeps, including
backups of the files it replaced, is in `%LOCALAPPDATA%\VencordPluginInstaller`.

To build the installer yourself: `dotnet build -c Release`.
