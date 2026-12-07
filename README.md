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

- Windows computer capable of playing at least 360p H.264
- .NET Framework 3.5

### Video Playback

#### Windows XP and Vista

On these versions DirectShow is used to render the video. Since neither include H.264 nor AAC decoders you need to install ones yourself. Codec packs like K-Lite come with all that's needed.

#### Windows 7 and later

Windows Media Foundation is used to render the video. Hardware acceleration will be used if available. If you're not running the N edition of Windows (who does) you don't need to install anything. It will work out of the box.

## Tests

- Samsung Q1 Ultra (Intel A100 and A110): Play videos smoothly in 360p only
- Eee PC 901 (Intel Atom N270): Play videos smoothly in 480p, sometimes 720p (especially with Super Hybrid Engine / overclock)
- Sony VAIO P (Intel Atom Z540 - GMA 500 / Poulsbo US15W): Play videos smoothly in 1080p with hardware acceleration (working in Windows 7 out-of-box) - CPU usage at 20-30%.
- Cheap Atom Windows 8 tablet (Intel Atom z3735G): Play videos smoothly in 1080p with hardware acceleration