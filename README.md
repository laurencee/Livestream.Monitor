# Livestream Monitor
A Windows GUI to monitor livestreams from multiple platforms written in .NET.\
Supports **Twitch**, **YouTube** and **Kick**.

Download: [Latest Release](https://github.com/laurencee/Livestream.Monitor/releases/latest)\
[![v](https://img.shields.io/github/v/release/laurencee/Livestream.Monitor?label=)](https://github.com/laurencee/Livestream.Monitor/releases/latest)

Leverages [streamlink](https://streamlink.github.io/) to launch livestreams through your own video player (VLC, MPC-HC, etc.).\
You can install this on Win10/11 via cmd prompt or powershell `winget install Streamlink`

<img width="800" alt="Top Streams" src="https://github.com/user-attachments/assets/a3f6ebb9-0a09-4399-8837-ff14766b4b0f" />

<details>
<summary>More Screenshots</summary>

**Top Streams**\
<img width="800" alt="Top Streams" src="https://github.com/user-attachments/assets/a66e0518-d89f-4299-be6e-ca54a76d6814" />

**VOD Browser**\
<img width="800" alt="VOD Browser" src="https://github.com/user-attachments/assets/144df16b-79a4-42ce-a1d0-faa0fb3ec153" />

</details>

## Pre-requisites
* Windows 10 or later
* For the smaller file version of the app, the [.NET 10 Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/thank-you/runtime-10.0.15-windows-x64-installer). Not required for the standalone version.
* [streamlink](https://github.com/streamlink/streamlink) installed and configured (or you can configure custom commands in settings for launching streams/vods).

Choose the release that fits your setup.

| Version | Release file | Download size | EXE size | Memory (private working set) | Warm startup |
|---|---|---|---|---|---|
| Requires .NET 10 | `Livestream.Monitor.<version>.zip` | about 0.5 MB | 0.55 MB | ~60 MB | ~220 ms |
| Standalone | `Livestream.Monitor.<version>.win-standalone-x64.zip` | about 5 MB | 10.2 MB | ~50 MB | ~165 ms |

Startup is the time from process start to the first frame.\
Private working set is the memory Task Manager's Memory column shows, after the first refresh and after browsing followed streams, top streams, a channel's VODs and settings.\
Figures are approximate for warm launches on one Windows PC monitoring about 380 channels.

The standalone version uses Native AOT and runs without an installed .NET runtime.

## Usage
1. Download the latest release and extract anywhere you want.
2. Run `Livestream.Monitor.exe`.
3. If you already follow channels on Twitch, use Import to import any channels you already follow. (*)
4. Add other channels manually. (*)
5. Double-click on live channels to open the stream

(*) For Twitch, you'll be required to authorize the app the first time you try to import/add/query

### Updates

With version checks enabled, portable releases offer **Update and restart** when a newer release is available.
The application folder must be writable, and versions before 3.3.0 need one manual update first.

## General Features
* Add your favourite livestreams to be monitored from **Twitch**, **YouTube** or **Kick** by their channel names (end part of the url)
  * Import your existing Twitch follow list via the Import button to get up and running quickly.
* View **Top Streams** for Twitch and Kick. Filter streams by language and category on either platform.
* **VOD browser** to see previously recorded broadcasts/uploads for supported platforms, plus the most-viewed Twitch clips from a chosen period.
  * You don't have to be monitoring channels to view their VODs.
  * Click a VOD tile to launch it in your configured player. Right click to copy its URL or open it in your browser.
  * If you changed the Twitch VOD command, add `--player-passthrough=hls,http` to its arguments so you can seek in VODs and clips play to the end.
* Filter your channel list to find and manage streams quickly
* Notifications for streams coming online
* Notifications for popular streams (so you never miss a special event)
* Notifications for game or category changes on followed streams
* Right click context menu for various options on livestream list and top streams tiles

**TIP**: You can configure what is considered a "popular stream" in the settings menu (cog icon on right of titlebar)

### Customizations

Tweak the app to your liking with some of the following settings

* Custom FilePath/Args independently for stream/vod/chat for every platform via `settings.json` (launch app 1 time to create file)
* Disable notifications for individual streams, popular streams or everything
* Define preferred stream qualities and a fallback per platform under Settings → Stream quality. (Replaces `best` with `{qualities}` in Streamlink command args to use these preferences)
* Change your colour theme using the theme buttons in settings
* Copy to clipboard or Open stream URLs directly to your browser from the right click context menu.

#### settings.json details
If you need to see the full FilePath + Args after replacement being launched, set `DebugMode` to true.

The only other settings you may need to manually edit are the various [Platform configurations](#platform-configurations).

##### Platform configurations
All support platforms will have their own configuration sections for configuring their stream/vod/chat commands and any platform specific settings.

The `FilePath` entry allows both full paths and shortened paths, e.g. `C:\Program Files\Streamlink\bin\streamlink.exe` and `streamlink`, and should work with anything you can launch via Win+R (Run).

Args support replacement tokens, all of them have `{url}`. Twitch specifically supports `{auth_token}`.

## Suggested streamlink configuration
1. Edit your streamlink [configuration file](https://streamlink.github.io/cli.html#configuration-file) and set your preferred video player
2. Change the number of threads when streaming HLS/HDS to 4
```
# Number of threads to use when streaming HLS streams
stream-segment-threads=4

twitch-low-latency
hls-live-edge=1
```

### FAQ

#### How do I add YouTube channels for livestream monitoring?

Use the handle.
- Channel urls look like this: `https://www.youtube.com/@handle`

#### How can I watch YouTube vods?

As of `2025-04-25` you can use MPC-HC (such as from [K-Lite Codec Pack](https://codecguide.com/download_kl.htm)) and [yt-dlp](https://github.com/yt-dlp/yt-dlp/releases).\
`yt-dlp` just needs to be available from your `PATH` or dropped in the MPC-HC executable directory. You may also need `ffmpeg.exe` available for highest quality [according to the MPC-HC readme](https://github.com/clsid2/mpc-hc?tab=readme-ov-file#overview-of-features).

In Livestream Monitor go to Settings > YouTube > VOD Command. Set the filepath to `mpc-hc64` (fullpath usually not required) and you should be good to go!

After setting this up, your `settings.json` YouTube -> VodCommand section should look similar to this:
```json
"VodCommand": {
  "FilePath": "mpc-hc64",
  "Args": "{url}",
  "CaptureStandardOutput": true,
  "CaptureErrorOutput": true
},
```

Now you should be able to use the VOD browser screen in the app to launch any YouTube channel vods.

*VLC is unable to play YouTube vods out of the box as of `2025-04-25`. There maybe addons to fix this but I don't follow them*

#### My <platform> auth token is invalid, how can I fix this?

Open `settings.json` (located in the app’s directory), delete your token, and relaunch the app to reauthorize.
