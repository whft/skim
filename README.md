# skim.

Drop in a link, pick a format, hit Download. If the file is already on your PC, drop it in and skim just converts it.

[Download for Windows x64](https://github.com/whft/skim/releases/latest)

![skim on Windows](docs/skim.png)

Extract the whole zip and open **skim.exe**. Keep the tools folder next to it. Everything you need is in there.

- Paste a batch with Ctrl+V. Links copied with Markdown escapes work too. The queue keeps the original order and skips duplicate pending links.
- Pick MP4 for playback or MKV to keep the original video and audio tracks. For audio, there’s MP3, M4A and WAV.
- Files go to `Downloads\Skim`. Click the path to change it. The folder button at the top opens it.
- Esc stops the queue. Hit Download again to retry anything that didn’t finish.

YouTube videos, Shorts, TikTok and other [supported sites](https://github.com/yt-dlp/yt-dlp/blob/master/supportedsites.md) use yt-dlp. Support varies by link. No account sign-in, DRM playback or live capture. Use individual links rather than playlists.

## Build

Windows x64, .NET 10 SDK and PowerShell.

```powershell
.\scripts\build.ps1
dotnet run --project tests -c Release -- dist\skim
.\dist\skim\skim.exe
```

The build checks each tool against the SHA-256 in [engine.json](engine.json). The tests serve a one-second silent clip over loopback, save all five formats, check the tracks and decode each file. They also check duplicate names, failed input and cancellation.

[Manrope](assets/OFL.txt) is bundled with the app. The release includes [yt-dlp](https://github.com/yt-dlp/yt-dlp), [Deno](https://github.com/denoland/deno), [FFmpeg and FFprobe](https://github.com/FFmpeg-Builds/FFmpeg-Builds) and the Windows desktop runtime. See `licenses`, `tools/ffmpeg/LICENSE.txt` and `tools/yt/_internal/THIRD_PARTY_LICENSES.txt` in the zip.
