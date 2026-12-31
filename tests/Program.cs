using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Skim;

var root = Path.GetFullPath(args.Single());
var temp = Directory.CreateTempSubdirectory("skim-test-");
var folder = Path.Combine(temp.FullName, "save with spaces");
var media = new Media(root);
var bin = Path.Combine(root, "tools", "ffmpeg", "bin");
Environment.SetEnvironmentVariable("PATH", Environment.SystemDirectory);
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(180));
var token = timeout.Token;
using var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start();
var host = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
try
{
    var file = Path.Combine(temp.FullName, "local clip.webm");
    await Run("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=c=orange:s=160x120:d=1",
        "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo:d=1", "-c:v", "libvpx-vp9", "-c:a", "libopus", file);
    var bytes = await File.ReadAllBytesAsync(file);
    var serve = Serve(bytes);
    var parsed = Source.FromText($"a {host}/clip.webm?x=1&b=c\r\n{host}/two.webm file:///C:/not-media").ToArray();
    Check(parsed.Length == 2 && parsed[0].Value.EndsWith("?x=1&b=c"), "batch paste");
    var escaped = """
        https\://www\.youtube.com/shorts/-abcdef1234\
        https\://www\.youtube.com/watch?v=abc12345678\
        https\://www\.youtube.com/watch?v=abc12345679
        """;
    var links = Source.FromText(escaped).ToArray();
    Check(links.Length == 3 && links[0].Value == "https://www.youtube.com/shorts/-abcdef1234" &&
        links[1].Value == "https://www.youtube.com/watch?v=abc12345678" &&
        links.Select(link => link.Label).Distinct().Count() == 3, "escaped batch");
    Check(!Source.FromText(@"https://user:password@example.com/ https://example.com/path\invalid").Any(),
        "invalid links");
    Check(Source.FromText("https://example.com/path?key=secret").Single().Label == "https://example.com/path",
        "private query in label");
    Console.WriteLine("Escaped URLs, unique labels, invalid URLs, query privacy OK");
    foreach (var (format, codecs) in new (string, string[])[] {
        ("MP4", ["h264", "aac"]), ("MKV", ["vp9", "opus"]), ("MP3", ["mp3"]),
        ("M4A", ["aac"]), ("WAV", ["pcm_s16le"]) })
    {
        var path = await media.Save(parsed[0], format, folder, _ => { }, token);
        var tracks = await Run("ffprobe", "-v", "error", "-show_entries", "stream=codec_name", "-of", "csv=p=0", path);
        Check(tracks.Split(new[]{'\r','\n'}, StringSplitOptions.RemoveEmptyEntries).SequenceEqual(codecs), format + " tracks: " + tracks);
        await Run("ffmpeg", "-v", "error", "-xerror", "-i", path, "-f", "null", "-");
        Console.WriteLine(format + " " + string.Join("+", codecs) + " OK");
    }
    var local = new Source(file, true);
    var first = await media.Save(local, "MP4", folder, _ => { }, token);
    var second = await media.Save(local, "MP4", folder, _ => { }, token);
    Check(first != second && File.Exists(first) && second.EndsWith(" (2).mp4"), "overwrite");
    var bad = Path.Combine(temp.FullName, "broken.mkv");
    await File.WriteAllTextAsync(bad, "not a video", token);
    try { await media.Save(new Source(bad, true), "WAV", folder, _ => { }, token); throw new Exception("Invalid media accepted"); }
    catch (IOException) { }
    using var cancel = new CancellationTokenSource(600);
    try { await media.Save(new Source(host + "/slow.webm", false), "MP3", folder, _ => { }, cancel.Token); throw new Exception("Cancel ignored"); }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    Check(!Directory.EnumerateDirectories(folder).Any() && Directory.GetFiles(folder).Length == 7, "cleanup");
    Console.WriteLine("Batch, local conversion, duplicate, bad input, cancel, cleanup OK");
    await TestVideoOptions();
    await timeout.CancelAsync();
    try { await serve; } catch (OperationCanceledException) { }
}
finally { listener.Stop(); temp.Delete(true); }

async Task TestVideoOptions()
{
    string Clip(string name) => Path.Combine(temp.FullName, name);
    var original = Clip("vertical.mp4");
    await Run("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc2=s=720x1280:r=12:d=1",
        "-c:v", "libx264", "-preset", "ultrafast", original);
    var portrait = new Source(original, true);
    foreach (int cap in new[] { 0, 4320, 2160, 1440, 1080, 720, 480, 360 })
    {
        var options = new VideoOptions(cap);
        var expected = cap == 0 ? "hasvid,res,fps,quality" : $"hasvid,res:{cap},fps,quality";
        Check(options.Sort == expected, "sort");
        var path = await media.Save(portrait, cap == 480 ? "MKV" : "MP4", folder, _ => { }, token, options);
        var size = await Run("ffprobe", "-v", "error", "-select_streams", "v:0",
            "-show_entries", "stream=width,height", "-of", "csv=p=0", path);
        Check(size.Trim() == (cap switch { 360 => "360,640", 480 => "480,854", _ => "720,1280" }), "portrait " + size);
    }
    Console.WriteLine("Best and 7 resolution caps, portrait, no upscaling OK");
    var source = Clip("horizontal.mkv");
    await Run("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc2=s=1280x720:r=24:d=12,noise=alls=13:allf=t+u",
        "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo:d=12", "-c:v", "libx264", "-preset", "ultrafast",
        "-crf", "14", "-c:a", "aac", source);
    var before = new FileInfo(source).Length;
    Check(before > 20_000_000, "compression fixture too small");
    foreach (var limit in new[] { 20, 10 })
    {
        var steps = new List<string>();
        var path = await media.Save(new Source(source, true), "MP4", folder, steps.Add, token,
            new VideoOptions(limit == 20 ? 0 : 360, limit));
        var bytes = new FileInfo(path).Length;
        Check(steps.Contains("Analyzing") && steps.Contains("Compressing") && bytes < limit * 1_000_000L, "compression");
        var result = await Run("ffprobe", "-v", "error", "-show_entries", "stream=codec_name,width,height:format=duration",
            "-of", "json", path);
        using var probe = System.Text.Json.JsonDocument.Parse(result);
        var streams = probe.RootElement.GetProperty("streams");
        var duration = double.Parse(probe.RootElement.GetProperty("format").GetProperty("duration").GetString()!,
            System.Globalization.CultureInfo.InvariantCulture);
        Check(streams[0].GetProperty("codec_name").GetString() == "h264" &&
            streams[1].GetProperty("codec_name").GetString() == "aac" &&
            streams[0].GetProperty("height").GetInt32() == (limit == 20 ? 720 : 360) &&
            Math.Abs(duration - 12) < .15, "compressed output tracks or duration");
        await Run("ffmpeg", "-v", "error", "-xerror", "-i", path, "-f", "null", "-");
        Console.WriteLine($"{limit} MB: {before} -> {bytes} bytes, H.264/AAC, full decode OK");
    }
    var updates = new List<string>();
    await media.Save(portrait, "MP4", folder, updates.Add, token, new VideoOptions(0, 20));
    Check(!updates.Contains("Analyzing"), "unneeded recompression");
    using var stop = new CancellationTokenSource();
    try
    {
        await media.Save(new Source(source, true), "MP4", folder, step =>
        {
            if (step.StartsWith("Analyzing  ")) stop.Cancel();
        }, stop.Token, new VideoOptions(0, 10));
        throw new Exception("Compression cancel ignored");
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    Check(!Directory.EnumerateDirectories(folder).Any() && new FileInfo(source).Length == before,
        "source preserved and compression cleanup");
    Console.WriteLine("Small file, original preservation, cancellation and cleanup OK");
}

async Task Serve(byte[] bytes)
{
    while (!token.IsCancellationRequested)
    {
        using var client = await listener.AcceptTcpClientAsync(token);
        using var stream = client.GetStream();
        using var input = new StreamReader(stream);
        var request = await input.ReadLineAsync(token);
        if (request == null) continue;
        while (await input.ReadLineAsync(token) is { Length: > 0 }) { }
        if (request.Contains("/slow")) await Task.Delay(3000, token);
        var head = $"HTTP/1.1 200 OK\r\nContent-Type: video/webm\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
        try
        {
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(head), token);
            if (!request.StartsWith("HEAD")) await stream.WriteAsync(bytes, token);
        }
        catch (IOException) { }
    }
}

async Task<string> Run(string tool, params string[] args)
{
    var info = new ProcessStartInfo(Path.Combine(bin, tool + ".exe")) { RedirectStandardOutput = true, UseShellExecute = false };
    foreach (var arg in args) info.ArgumentList.Add(arg);
    using var p = Process.Start(info)!;
    var result = await p.StandardOutput.ReadToEndAsync(token);
    await p.WaitForExitAsync(token);
    Check(p.ExitCode == 0, tool);
    return result;
}

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception("Failed: " + name);
}
