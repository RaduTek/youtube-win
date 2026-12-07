# YouTube for Windows

YouTube desktop client for recreation backends (tested with my own project [BackTube](https://github.com/RaduTek/BackTube))

![Screenshot of application](docs/overview.png)

[Install with ClickOnce](https://pub.radutek.uk/ClickOnce/YouTube.application) (also updates automatically)

[More screenshots](docs/screenshots.md)

## Why?

On some 2000s low end devices, like UMPCs, the Flash Player is barely able to play videos in yt2009 at normal frame rate. But those same videos play just fine in a desktop video player application, like Windows Media Player with the right codecs installed.

So this .NET Framework 3.5 WPF application offers a native frontend for the server, using the YouTube Data API v2.0, that's also used by mobile applications.

New in version 3.0: Overhauled WPF UI that looks and performs better

## Features

- Search for videos, playlists, channels
- Download videos (even as you watch them)
- Queue videos for playback
- Prioritizes downloaded videos over streaming

## How to use

- Install with ClickOnce, download a pre-built version or build the application yourself.
- Launch it, go to Settings and type in the address of your instance
- Enjoy: search for and watch videos

## Requirements

- .NET Framework 3.5
- K-Lite Codec Pack (Windows XP and Vista only)

### Compatibility

Videos are downloaded and read by the app itself, then decoded and shown with the decoders included in Windows (with hardware acceleration where the decoder supports it): through Media Foundation on Windows 7 and later, and through DirectShow on older versions (or if Media Foundation can't play a video). Windows Media Player is not needed.

- **Windows XP and Vista**: A DirectShow decoder for H.264 and AAC is necessary, for example from K-Lite Codec Pack. No MP4 splitter is needed.

- **Windows 7 and later**: All necessary decoders are already included with Windows (on N editions, the Media Feature Pack is needed).

### Tests

- Samsung Q1 Ultra (Intel A100 and A110): Play videos smoothly in 360p only
- Eee PC 901 (Intel Atom N270): Play videos smoothly in 480p, sometimes 720p (especially with Super Hybrid Engine / overclock)
- Sony VAIO P (Intel Atom Z540 - GMA 500 / Poulsbo US15W): Play videos smoothly in 1080p with hardware acceleration (working in Windows 7 out-of-box) - CPU usage at 20-30%.
- Cheap Atom Windows 8 tablet (Intel Atom z3735G): Play videos smoothly in 1080p with hardware acceleration