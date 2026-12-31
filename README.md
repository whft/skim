# skim.

Drop in a link, pick a format, hit Download. If the file is already on your PC, drop it in and skim just converts it.

[Download for Windows x64](https://github.com/whft/skim/releases/latest)

![skim on Windows](docs/skim.png)

Extract the whole zip and open **skim.exe**. Keep the tools folder next to it. Everything you need is in there.

- Paste a batch with Ctrl+V. Links copied with Markdown escapes work too. The queue keeps the original order and skips duplicate pending links.
- Pick MP4 for playback or MKV to keep the original tracks at full size. For audio, there’s MP3, M4A and WAV.
- Files go to `Downloads\Skim`. Click the path to change it. The folder button at the top opens it.
- Esc stops the queue. Hit Download again to retry anything that didn’t finish.

YouTube videos, Shorts, TikTok and other [supported sites](https://github.com/yt-dlp/yt-dlp/blob/master/supportedsites.md) use yt-dlp. Support varies by link. No account sign-in, DRM playback or live capture. Use individual links rather than playlists.

## Quality and file size

**Best available** is the default. To set a maximum, choose 8K, 4K, 1440p, 1080p, 720p, 480p or 360p. The cap applies to the shorter side, so 1080p works for both 1920×1080 and 1080×1920. Lower-resolution clips stay at their original size.

For Discord, drop a video in, choose **MP4**, set **Compress** to your upload limit and click **Compress**. Links work too. Already downloaded it in skim? Pick a limit below the saved size and click **Compress copies**. The original stays where it is.

Compression is off by default. Each file gets its own budget. For large clips, skim uses two passes and may reduce resolution to meet the limit. If the result is too big, skim retries at a lower bitrate or asks for a larger limit. It never trims the clip to make it fit.

## Build

Windows x64, .NET 10 SDK and PowerShell.

```powershell
.\scripts\build.ps1
dotnet run --project tests -c Release -- dist\skim
.\dist\skim\skim.exe
```

The build checks each tool against the SHA-256 in [engine.json](engine.json). The tests serve a one-second silent clip over loopback, save all five formats, check the tracks and decode each file. They also check portrait scaling, file size, duration, duplicate names, failed input and cancellation.

[Manrope](assets/OFL.txt) is bundled with the app. The release includes [yt-dlp](https://github.com/yt-dlp/yt-dlp), [Deno](https://github.com/denoland/deno), [FFmpeg and FFprobe](https://github.com/FFmpeg-Builds/FFmpeg-Builds) and the Windows desktop runtime. See `licenses`, `tools/ffmpeg/LICENSE.txt` and `tools/yt/_internal/THIRD_PARTY_LICENSES.txt` in the zip.
