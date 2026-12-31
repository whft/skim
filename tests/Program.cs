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
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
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
    await timeout.CancelAsync();
    try { await serve; } catch (OperationCanceledException) { }
}
finally { listener.Stop(); temp.Delete(true); }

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
