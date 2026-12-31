using System.Diagnostics;
using System.Globalization;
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

public readonly record struct VideoOptions(int ShortEdge = 0, int LimitMB = 0)
{
    public long LimitBytes => LimitMB * 1_000_000L;
    public string Sort => ShortEdge == 0 ? "hasvid,res,fps,quality" : $"hasvid,res:{ShortEdge},fps,quality";
}

public sealed class Media(string root)
{
    readonly string ytdlp = Path.Combine(root, "tools", "yt", "yt-dlp.exe");
    readonly string deno = Path.Combine(root, "tools", "deno", "deno.exe");
    readonly string bin = Path.Combine(root, "tools", "ffmpeg", "bin");

    public async Task<string> Save(Source source, string format, string destination, Action<string> update,
        CancellationToken token, VideoOptions options = default)
    {
        var video = format is "MP4" or "MKV";
        if (!video) options = default;
        if (options.ShortEdge is < 0 or > 16384 || options.ShortEdge % 2 != 0 || options.LimitMB is < 0 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(options));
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
                    "-P", temp, "-o", "source.%(ext)s", "-f", video ? "bv*+ba/b/bv" : "ba/b"
                };
                if (video) args.AddRange(["--format-sort-force", "-S", options.Sort]);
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
            var limit = options.LimitBytes;
            var fit = limit > 0 && new FileInfo(input).Length >= limit;
            if (!fit)
            {
                var convert = Input(input);
                if (video)
                {
                    convert.AddRange(["-map", "0:V:0", "-map", "0:a:0?"]);
                    if (ShouldScale(tracks, options.ShortEdge) || (format == "MP4" && tracks.Video != "h264"))
                    {
                        convert.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "19",
                            "-vf", Scale(tracks, options.ShortEdge), "-pix_fmt", "yuv420p"]);
                    }
                    else convert.AddRange(["-c:v", "copy"]);
                    if (format == "MKV" || tracks.Audio == "aac") convert.AddRange(["-c:a", "copy"]);
                    else convert.AddRange(["-c:a", "aac", "-b:a", "192k"]);
                    if (format == "MP4") convert.AddRange(["-movflags", "+faststart"]);
                }
                else
                {
                    convert.AddRange(["-map", "0:a:0", "-vn"]);
                    switch (format)
                    {
                        case "M4A": convert.AddRange(tracks.Audio == "aac" ? ["-c:a", "copy"] : ["-c:a", "aac", "-b:a", "192k"]); break;
                        case "MP3": convert.AddRange(["-c:a", "libmp3lame", "-q:a", "0", "-ac", "2"]); break;
                        case "WAV": convert.AddRange(["-c:a", "pcm_s16le", "-rf64", "auto"]); break;
                        default: throw new ArgumentException("Choose a format.");
                    }
                }
                convert.Add(result);
                await Encode(convert, "Saving " + format, update, token);
                fit = limit > 0 && new FileInfo(result).Length >= limit;
            }
            if (fit)
            {
                File.Delete(result);
                await Compress(input, result, tracks, options, update, token);
            }
            if (limit > 0 && new FileInfo(result).Length >= limit)
                throw new IOException("Video is over the limit. Choose a larger size.");
            var check = await Probe(result, token);
            if ((video && check.Video == null) || ((!video || tracks.Audio != null) && check.Audio == null))
                throw new IOException("The output is missing a track.");
            if (ShouldScale(check, options.ShortEdge))
                throw new IOException("Output exceeded the selected resolution.");
            if (fit && tracks.Duration > 0 && check.Duration + 0.5 < tracks.Duration)
                throw new IOException("Compressed video ended early. Try a larger size.");
            if (limit > 0) title += $" - {options.LimitMB} MB";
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

    sealed record Tracks(string? Video, string? Audio, int Width, int Height, double Duration)
    {
        public int ShortEdge => Math.Min(Width, Height);
    }

    static bool ShouldScale(Tracks info, int cap) => cap > 0 && info.ShortEdge > cap;

    static string Scale(Tracks info, int cap) => ShouldScale(info, cap)
        ? $"scale='if(lte(iw,ih),{cap},-2)':'if(lte(iw,ih),-2,{cap})':flags=lanczos"
        : "pad=ceil(iw/2)*2:ceil(ih/2)*2";

    static List<string> Input(string input) =>
    [
        "-nostdin", "-v", "error", "-xerror", "-n", "-progress", "pipe:1",
        "-protocol_whitelist", "file", "-i", input, "-map_metadata", "-1", "-map_chapters", "-1"
    ];

    async Task Encode(List<string> args, string label, Action<string> update, CancellationToken token)
    {
        update(label);
        await Run(Path.Combine(bin, "ffmpeg.exe"), args, line =>
        {
            if (line.StartsWith("out_time=") && line.Length >= 17)
                update(label + "  " + line.Substring(9, 8));
        }, token);
    }

    async Task Compress(string input, string result, Tracks info, VideoOptions options,
        Action<string> update, CancellationToken token)
    {
        if (!double.IsFinite(info.Duration) || info.Duration <= 0)
            throw new IOException("No reliable duration. Choose Off under Compress.");
        var limit = options.LimitBytes;
        var budget = Math.Min(100_000, (limit - 32_000) * 0.95 * 8 / info.Duration / 1000);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            int audioRate = info.Audio == null ? 0 : budget switch
            {
                < 250 => 40, < 600 => 64, < 1500 => 96, < 3000 => 128, _ => 192
            };
            int rate = (int)budget - audioRate;
            if (rate < 70) break;
            int edge = rate switch
            {
                < 200 => 240, < 450 => 360, < 950 => 480, < 2100 => 720,
                < 5000 => 1080, < 9500 => 1440, _ => int.MaxValue
            };
            if (options.ShortEdge > 0) edge = Math.Min(edge, options.ShortEdge);
            var args = Input(input);
            args.AddRange(["-map", "0:V:0", "-c:v", "libx264", "-pix_fmt", "yuv420p",
                "-vf", Scale(info, edge), "-preset", "fast", "-b:v", $"{rate}k",
                "-passlogfile", Path.Combine(Path.GetDirectoryName(result)!, $"encode-{attempt}")]);
            var passOne = new List<string>(args) { "-pass", "1", "-an", "-f", "null", "-" };
            await Encode(passOne, "Analyzing", update, token);
            args.AddRange(["-pass", "2"]);
            if (audioRate > 0)
                args.AddRange(["-map", "0:a:0", "-c:a", "aac", "-b:a", $"{audioRate}k", "-ac", "2"]);
            if (Path.GetExtension(result) == ".mp4") args.AddRange(["-movflags", "+faststart"]);
            args.Add(result);
            await Encode(args, "Compressing", update, token);
            var bytes = new FileInfo(result).Length;
            if (bytes < limit) return;
            File.Delete(result);
            budget *= 0.92 * limit / bytes;
        }
        throw new IOException("Too long for this size. Choose a larger limit or a shorter clip.");
    }

    async Task<Tracks> Probe(string input, CancellationToken token)
    {
        var json = new StringBuilder();
        await Run(Path.Combine(bin, "ffprobe.exe"), ["-v", "error", "-protocol_whitelist", "file",
            "-show_entries", "format=duration:stream=codec_type,codec_name,width,height:stream_disposition=attached_pic",
            "-of", "json", input], line => json.AppendLine(line), token);
        using var data = JsonDocument.Parse(json.ToString());
        string? video = null, audio = null;
        int width = 0, height = 0;
        double duration = 0;
        if (data.RootElement.TryGetProperty("format", out var format) && format.TryGetProperty("duration", out var time))
            double.TryParse(time.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
        foreach (var stream in data.RootElement.GetProperty("streams").EnumerateArray())
        {
            if (!stream.TryGetProperty("codec_name", out var name)) continue;
            var type = stream.GetProperty("codec_type").GetString();
            if (video == null && type == "video" && stream.GetProperty("disposition").GetProperty("attached_pic").GetInt32() == 0)
            {
                video = name.GetString();
                width = stream.GetProperty("width").GetInt32();
                height = stream.GetProperty("height").GetInt32();
            }
            if (type == "audio") audio ??= name.GetString();
        }
        return new Tracks(video, audio, width, height, duration);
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
