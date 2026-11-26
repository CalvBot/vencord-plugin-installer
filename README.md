# Vencord Plugin Installer

A small Windows program that adds plugins to [Vencord](https://vencord.dev/) which aren't part of
Vencord itself.

Vencord can't load a plugin from a file: every plugin is compiled into it. This program does that
on your own PC, so nobody hands you a modified Vencord build. You tick the plugins you want and
click Install.

## Use

1. Install [Vencord](https://vencord.dev/download/) and open Discord once.
2. Download `VencordPluginInstaller.exe` from the
   [latest release](https://github.com/CalvBot/vencord-plugin-installer/releases/latest) and run it.
   Windows may warn that it doesn't know the publisher (the program isn't signed): choose
   **More info**, then **Run anyway**.
3. Tick the plugins and click **Install**. It takes a minute or two.

Run it again to get new versions of the plugins or of Vencord, or to change which plugins you
have. Vencord's own installer (Repair) puts plain Vencord back.

## What it does on your PC

- Downloads Node.js from nodejs.org into its own folder and checks the file against its published
  SHA-256. Nothing is installed system-wide.
- Downloads Vencord's source from [Vendicated/Vencord](https://github.com/Vendicated/Vencord) and
  the source of the plugins you ticked, each from the repository listed in
  [plugins.json](plugins.json).
- Builds Vencord with those plugins, with Vencord's updater turned off so it doesn't replace the
  build with plain Vencord.
- Copies the result into `%APPDATA%\Vencord\dist`, where your installed Vencord loads from, after
  saving the files that were there.
- If you leave the box ticked: closes Discord, switches the plugins on in Vencord's settings (a
  copy of the settings file is saved first) and opens Discord again.

Everything it keeps is in `%LOCALAPPDATA%\VencordPluginInstaller`: Node.js, a download cache,
the backups and `install.log`. It needs no administrator rights. Delete that folder to remove it.

## Plugins

| Plugin | What it does |
| --- | --- |
| [XMedia](https://github.com/CalvBot/vencord-x-media) | `/x <link>` posts the video, GIF or images of a post on X as files |
| [VoiceStreams](https://github.com/CalvBot/vencord-voicestreams) | Each person in a voice call gets their own app in the volume mixer |

A plugin is a repository with the plugin's files in `src`. The program reads the list from
`plugins.json` in this repository each time it starts.

## Build

`dotnet build -c Release` with the .NET SDK. The result is one exe for .NET Framework 4.8, which
is part of Windows 10 and 11.
