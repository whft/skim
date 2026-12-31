using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Skim;

public sealed record Source(string Value, bool Local)
{
    public string Label
    {
        get
        {
            if (Local) return Path.GetFileName(Value);
            var uri = new Uri(Value);
            if (uri.Host is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtu.be")
            {
                var shortForm = uri.AbsolutePath.StartsWith("/shorts/", StringComparison.Ordinal);
                var id = uri.Host == "youtu.be" || shortForm
                    ? uri.Segments.Last().TrimEnd('/')
                    : Regex.Match(uri.Query, @"[?&]v=([^&]+)").Groups[1].Value;
                if (Regex.IsMatch(id, @"^[a-zA-Z0-9_-]{11}$"))
                    return (shortForm ? "YouTube Short" : "YouTube") + "  ·  " + id;
            }
            return uri.GetLeftPart(UriPartial.Path);
        }
    }

    public static IEnumerable<Source> FromText(string text)
    {
        text = Regex.Replace(text, @"\\(?=[:./?&=_#-])", "");
        text = Regex.Replace(text, @"\\(?=\s|$)", " ");
        foreach (Match match in Regex.Matches(text, @"https?://[^\s<>""\u0000]+", RegexOptions.IgnoreCase))
        {
            var value = match.Value.TrimEnd('.', ',', ';', '!', '?');
            if (value.EndsWith(')') && value.Count(c => c == '(') < value.Count(c => c == ')'))
                value = value[..^1];
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Host.Length > 0 &&
                uri.UserInfo.Length == 0 && !value.Contains('\\'))
                yield return new Source(value, false);
        }
    }
}

public sealed class Media(string root)
{
    readonly string ytdlp = Path.Combine(root, "tools", "yt", "yt-dlp.exe");
    readonly string deno = Path.Combine(root, "tools", "deno", "deno.exe");
    readonly string bin = Path.Combine(root, "tools", "ffmpeg", "bin");

    public async Task<string> Save(Source source, string format, string destination, Action<string> update, CancellationToken token)
    {
        var video = format is "MP4" or "MKV";
        Directory.CreateDirectory(destination);
        var temp = Path.Combine(destination, ".skim-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            token.ThrowIfCancellationRequested();
            var input = source.Value;
            var title = source.Local ? Path.GetFileNameWithoutExtension(input) : "download";
            if (!source.Local)
            {
                update("Reading link");
                var args = new List<string> {
                    "--ignore-config", "--no-plugin-dirs", "--no-playlist", "--playlist-items", "1",
                    "--no-cache-dir", "--no-remote-components", "--no-js-runtimes", "--js-runtimes", "deno:" + deno,
                    "--ffmpeg-location", bin, "--socket-timeout", "20", "--retries", "2", "--fragment-retries", "2",
                    "--match-filters", "!is_live", "--windows-filenames", "--no-simulate", "--newline", "--progress",
                    "--progress-delta", "0.4", "--progress-template", "download:percent:%(progress._percent_str)s",
                    "--print", "before_dl:name:%(title)j", "--print", "after_move:file:%(filepath)j",
                    "-P", temp, "-o", "source.%(ext)s", "-f", video ? "bv+ba/b/bv" : "ba/b"
                };
                if (format == "MP4") args.AddRange(["-S", "res,vcodec:h264,acodec:aac"]);
                args.AddRange(["--", input]);
                string? path = null;
                await Run(ytdlp, args, line =>
                {
                    if (line.StartsWith("name:")) title = JsonSerializer.Deserialize<string>(line[5..]) ?? "download";
                    if (line.StartsWith("file:")) path = JsonSerializer.Deserialize<string>(line[5..]);
                    if (line.StartsWith("percent:")) update("Downloading  " + line[8..].Trim());
                }, token);
                if (path == null || !File.Exists(path) || !string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), temp, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("No file returned. Try a single, non-live video link.");
                input = path;
            }

            update("Checking tracks");
            var tracks = await Probe(input, token);
            if (video && tracks.Video == null) throw new IOException("No video track. Pick an audio format.");
            if (!video && tracks.Audio == null) throw new IOException("No audio track. Try MP4 or MKV.");
            var extension = "." + format.ToLowerInvariant();
            var result = Path.Combine(temp, "out" + extension);
            var convert = new List<string> {
                "-nostdin", "-v", "error", "-xerror", "-n", "-protocol_whitelist", "file", "-i", input,
                "-map_metadata", "-1", "-map_chapters", "-1"
            };
            if (video) convert.AddRange(["-map", "0:V:0", "-map", "0:a:0?"]);
            else convert.AddRange(["-map", "0:a:0", "-vn"]);
            switch (format)
            {
                case "MP4":
                    if (tracks.Video == "h264") convert.AddRange(["-c:v", "copy"]);
                    else convert.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "19",
                        "-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2", "-pix_fmt", "yuv420p"]);
                    if (tracks.Audio == "aac") convert.AddRange(["-c:a", "copy"]);
                    else convert.AddRange(["-c:a", "aac", "-b:a", "192k"]);
                    convert.AddRange(["-movflags", "+faststart"]);
                    break;
                case "MKV": convert.AddRange(["-c", "copy"]); break;
                case "M4A": convert.AddRange(tracks.Audio == "aac" ? ["-c:a", "copy"] : ["-c:a", "aac", "-b:a", "192k"]); break;
                case "MP3": convert.AddRange(["-c:a", "libmp3lame", "-q:a", "0", "-ac", "2"]); break;
                case "WAV": convert.AddRange(["-c:a", "pcm_s16le", "-rf64", "auto"]); break;
                default: throw new ArgumentException("Choose a format.");
            }
            convert.AddRange(["-progress", "pipe:1", result]);
            update("Saving " + format);
            await Run(Path.Combine(bin, "ffmpeg.exe"), convert, line =>
            {
                if (line.StartsWith("out_time=") && line.Length >= 17)
                    update("Saving " + format + "  " + line.Substring(9, 8));
            }, token);
            var check = await Probe(result, token);
            if ((video && check.Video == null) || ((!video || tracks.Audio != null) && check.Audio == null))
                throw new IOException("The output is missing a track.");
            token.ThrowIfCancellationRequested();
            return Place(result, destination, CleanTitle(title), extension);
        }
        finally
        {
            for (var i = 0; i < 3; i++)
            {
                try { Directory.Delete(temp, true); break; }
                catch (IOException) { await Task.Delay(100); }
                catch (UnauthorizedAccessException) { break; }
            }
        }
    }

    static string CleanTitle(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string(title.Where(c => !invalid.Contains(c) && !char.IsControl(c) &&
            c is not (>= '\u202A' and <= '\u202E') and not (>= '\u2066' and <= '\u2069')).ToArray());
        if (name.Length > 120) name = name[..(char.IsHighSurrogate(name[119]) ? 119 : 120)];
        name = name.Trim().TrimEnd('.', ' ');
        if (name.Length == 0) return "download";
        return Regex.IsMatch(name, @"^(CON|AUX|PRN|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(\.|$)", RegexOptions.IgnoreCase)
            ? "_" + name : name;
    }

    static string Place(string file, string folder, string title, string ext)
    {
        for (var n = 1; n <= 10000; n++)
        {
            var path = Path.Combine(folder, title + (n == 1 ? "" : $" ({n})") + ext);
            try { File.Move(file, path); return path; }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { }
        }
        throw new IOException("Too many copies in this folder.");
    }

    async Task<(string? Video, string? Audio)> Probe(string input, CancellationToken token)
    {
        var json = new StringBuilder();
        await Run(Path.Combine(bin, "ffprobe.exe"), ["-v", "error", "-protocol_whitelist", "file",
            "-show_entries", "stream=codec_type,codec_name:stream_disposition=attached_pic", "-of", "json", input],
            line => json.AppendLine(line), token);
        using var data = JsonDocument.Parse(json.ToString());
        string? video = null, audio = null;
        foreach (var stream in data.RootElement.GetProperty("streams").EnumerateArray())
        {
            if (!stream.TryGetProperty("codec_name", out var name)) continue;
            var type = stream.GetProperty("codec_type").GetString();
            if (type == "video" && stream.GetProperty("disposition").GetProperty("attached_pic").GetInt32() == 0)
                video ??= name.GetString();
            if (type == "audio") audio ??= name.GetString();
        }
        return (video, audio);
    }

    static async Task Run(string exe, IEnumerable<string> args, Action<string> read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(exe)) throw new FileNotFoundException("Extract the whole skim ZIP, including tools.");
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(exe)!
        };
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("Could not start " + Path.GetFileName(exe));
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
        }
        using var cancel = token.Register(Stop);
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is string line) read(line);
            await process.WaitForExitAsync();
            token.ThrowIfCancellationRequested();
            var stderr = await errors;
            if (process.ExitCode == 0) return;
            var lines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var message = lines.LastOrDefault(l => l.StartsWith("ERROR:")) ?? lines.LastOrDefault() ?? "Could not read media.";
            message = Regex.Replace(message, @"https?://\S+", "link", RegexOptions.IgnoreCase);
            throw new IOException(message.Length <= 400 ? message : message[..400]);
        }
        finally
        {
            Stop();
            await process.WaitForExitAsync();
            await errors;
        }
    }
}
