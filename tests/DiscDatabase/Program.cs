using System.IO.Compression;
using System.Net;
using System.Text;
using Reel;

// dotnet run --project tests/DiscDatabase
// Generated title metadata only. Every HTTP response is supplied in memory.
int count = 0, failed = 0;
void Expect(bool condition, string name)
{
    if (!condition) failed++;
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} {++count}: {name}");
}

static byte[] Zip(params (string Name, byte[] Body)[] entries)
{
    using var bytes = new MemoryStream();
    using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        foreach (var (name, body) in entries)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(body);
        }
    return bytes.ToArray();
}

static HttpResponseMessage Download(byte[] body, DateTimeOffset? modified)
{
    var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
    response.Content.Headers.LastModified = modified;
    return response;
}

using var server = new OfflineServer();
var clock = new Clock();
var version = clock.GetUtcNow().AddDays(-1);
var newer = version.AddHours(1);
byte[] title = Encoding.UTF8.GetBytes("0x" + new string('0', 40) + " = Generated title | D | 2024-01-01\n");
byte[] update = [.. title, (byte)'\n'];
var zip = Zip(("keYDb.Cfg", title));
var root = Directory.CreateTempSubdirectory("Reel-DiscDatabase-");
DiscDatabase Open(string name = "main") => new(Path.Combine(root.FullName, name), server, clock);

async Task Reject(DiscDatabase db, HttpResponseMessage response, string name)
{
    var oldPath = db.ActivePath;
    var oldBytes = oldPath == null ? null : File.ReadAllBytes(oldPath);
    var oldDate = db.InstalledUtc;
    int before = server.Requests.Count;
    server.Reply(response);
    try { await db.RefreshAsync(false, null, CancellationToken.None, acknowledged: db.Choice == DatabaseChoice.Undecided); }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        Expect(server.Requests.Count == before + 1 && db.ActivePath == oldPath &&
            db.InstalledUtc == oldDate && !string.IsNullOrWhiteSpace(db.LastIssue) &&
            (oldPath == null || File.ReadAllBytes(oldPath).SequenceEqual(oldBytes!)), name);
        return;
    }
    throw new Exception($"FAILED {name}, invalid response accepted");
}

async Task Cancel(DiscDatabase db, string name)
{
    using var stop = new CancellationTokenSource();
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    server.Next = async token =>
    {
        started.SetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        throw new Exception("Unreachable");
    };
    var pending = db.RefreshAsync(true, null, stop.Token, acknowledged: db.Choice is DatabaseChoice.Undecided or DatabaseChoice.Skipped);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    stop.Cancel();
    try { await pending.WaitAsync(TimeSpan.FromSeconds(5)); }
    catch (OperationCanceledException) { Expect(true, name); return; }
    throw new Exception($"FAILED {name}, cancellation ignored");
}

try
{
    var db = Open();
    await db.CheckOnStartupAsync(CancellationToken.None);
    Expect(db.Choice == DatabaseChoice.Undecided && db.ActivePath == null && !db.HasInstall &&
        server.Requests.Count == 0, "No request or install before consent");
    try { await db.RefreshAsync(true, null, CancellationToken.None); }
    catch (IOException) { }
    Expect(server.Requests.Count == 0 && Open().Choice == DatabaseChoice.Undecided,
        "Check now cannot enroll a new user");
    db.Disable();
    db = Open();
    await db.CheckOnStartupAsync(CancellationToken.None);
    Expect(db.Choice == DatabaseChoice.Skipped && server.Requests.Count == 0, "Skip survives restart");
    try { db.SetAutomatic(true); }
    catch (InvalidOperationException) { }
    Expect(Open().Choice == DatabaseChoice.Skipped, "Enabling automatic checks cannot bypass initial consent");

    await Reject(Open("missing"), new(HttpStatusCode.NotModified), "304 requires a prior installation");
    var missing = Open("missing");
    Expect(missing.Choice == DatabaseChoice.Manual && !missing.HasInstall && missing.ActivePath == null,
        "A failed first download keeps consent without advertising an install");
    server.Reply(Download(zip, version));
    await db.RefreshAsync(false, null, CancellationToken.None, acknowledged: true);
    string file = db.ActivePath ?? throw new Exception("Missing private install");
    var installed = db.InstalledUtc;
    Expect(db.HasInstall && installed != null && File.ReadAllBytes(file).SequenceEqual(title) &&
        Path.GetFullPath(file).StartsWith(Path.Combine(root.FullName, "main") + Path.DirectorySeparatorChar) &&
        server.Requests[^1].Since == null, "Manual install accepts a single mixed-case entry in the private folder");

    db = Open();
    var sent = server.Requests.Count;
    clock.Advance(TimeSpan.FromDays(2));
    await db.CheckOnStartupAsync(CancellationToken.None);
    Expect(db.Choice == DatabaseChoice.Manual && db.ActivePath == file && db.InstalledUtc == installed &&
        server.Requests.Count == sent, "Manual mode never checks on startup");
    db.SetAutomatic(true);
    db = Open();
    server.Reply(new(HttpStatusCode.NotModified));
    await db.CheckOnStartupAsync(CancellationToken.None);
    sent++;
    Expect(db.Choice == DatabaseChoice.Automatic && server.Requests.Count == sent &&
        server.Requests[^1].Since == version && db.LastIssue == null && File.ReadAllBytes(file).SequenceEqual(title),
        "Automatic update uses the saved Last-Modified and accepts 304");
    clock.Advance(TimeSpan.FromMinutes(1439));
    db = Open();
    await db.CheckOnStartupAsync(CancellationToken.None);
    Expect(server.Requests.Count == sent, "A 304 counts toward the 24-hour limit across restarts");
    clock.Advance(TimeSpan.FromMinutes(1));
    server.Reply(new(HttpStatusCode.ServiceUnavailable));
    await db.CheckOnStartupAsync(CancellationToken.None);
    sent++;
    Expect(server.Requests.Count == sent && !string.IsNullOrWhiteSpace(db.LastIssue) &&
        db.ActivePath == file && File.ReadAllBytes(file).SequenceEqual(title),
        "An update error after 24 hours leaves the working install usable without throwing");
    db = Open();
    await db.CheckOnStartupAsync(CancellationToken.None);
    Expect(server.Requests.Count == sent, "Restart after a failed automatic update avoids a retry loop");

    await Reject(db, Download(zip, null), "Reject a missing Last-Modified");
    await Reject(db, Download(zip, version.AddDays(-1)), "Reject an older response");
    await Reject(db, Download([1, 2, 3], newer), "Reject invalid ZIP bytes");
    await Reject(db, Download(Zip(("../KEYDB.cfg", title)), newer), "Reject archive traversal");
    await Reject(db, Download(Zip(("KEYDB.cfg", title), ("extra.txt", title)), newer), "Reject extra entries");
    await Reject(db, Download(Zip(("KEYDB.cfg", "No title"u8.ToArray())), newer), "Require a title identifier");
    await Reject(db, Download(Zip(("KEYDB.cfg", [.. title, 0])), newer), "Reject embedded NUL");
    byte[] corrupt = [.. zip];
    int central = corrupt.AsSpan().LastIndexOf("PK\x01\x02"u8);
    corrupt[central + 16] ^= 1; // Central directory CRC-32
    await Reject(db, Download(corrupt, newer), "Reject damaged contents on CRC mismatch");
    var truncated = Download(zip, newer);
    truncated.Content.Headers.ContentLength = zip.Length + 1;
    await Reject(db, truncated, "Reject truncated network body");
    foreach (var target in new[] { "https://other.invalid/file", "http://fvonline-db.bplaced.net/file" })
    {
        var redirect = new HttpResponseMessage(HttpStatusCode.Found);
        redirect.Headers.Location = new Uri(target);
        await Reject(db, redirect, $"Refuse redirect to {redirect.Headers.Location.GetLeftPart(UriPartial.Authority)}");
    }

    await Cancel(db, "Cancel pending refresh");
    Expect(Open().ActivePath == file && File.ReadAllBytes(file).SequenceEqual(title),
        "Cancellation preserves the existing copy on disk");
    await Cancel(Open("cancel"), "Cancel initial download");
    var canceled = Open("cancel");
    Expect(!canceled.HasInstall && canceled.ActivePath == null && canceled.Choice != DatabaseChoice.Automatic,
        "Canceling first setup leaves no active copy or automatic retries");

    server.Reply(Download(Zip(("KEYDB.cfg", update)), newer));
    await db.RefreshAsync(true, null, CancellationToken.None);
    db = Open();
    string latest = db.ActivePath ?? throw new Exception("Missing updated install");
    Expect(db.Choice == DatabaseChoice.Automatic && db.LastIssue == null &&
        File.ReadAllBytes(latest).SequenceEqual(update), "Successful retry replaces prior data and clears errors");
    db.SetAutomatic(false);
    db = Open();
    Expect(db.Choice == DatabaseChoice.Manual && db.ActivePath == latest, "Turning off updates retains playback");
    db.Disable();
    db = Open();
    sent = server.Requests.Count;
    clock.Advance(TimeSpan.FromDays(2));
    await db.CheckOnStartupAsync(CancellationToken.None);
    Expect(db.Choice == DatabaseChoice.Skipped && db.ActivePath == null && server.Requests.Count == sent &&
        File.ReadAllBytes(latest).SequenceEqual(update), "Disable stops use and checks without deleting the file");

    await Cancel(db,"Cancel re-enabling a disabled database");
    Expect(Open().Choice == DatabaseChoice.Skipped && Open().ActivePath == null,
        "Canceled setup must leave an earlier disabled copy inactive");

    var pending = Open("race");
    server.Reply(Download(zip, version));
    await pending.RefreshAsync(true, null, CancellationToken.None, acknowledged: true);
    clock.Advance(TimeSpan.FromDays(2));
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    server.Next = async token =>
    {
        started.SetResult();
        await finish.Task.WaitAsync(token);
        return Download(Zip(("KEYDB.cfg", update)), newer);
    };
    var background = pending.CheckOnStartupAsync(CancellationToken.None);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    var second = Open("race");
    sent = server.Requests.Count;
    await second.CheckOnStartupAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
    Expect(server.Requests.Count == sent, "Concurrent startup checks share one automatic request");
    second.Disable();
    finish.SetResult();
    await background.WaitAsync(TimeSpan.FromSeconds(5));
    var reopened = Open("race");
    Expect(reopened.Choice == DatabaseChoice.Skipped && reopened.ActivePath == null &&
        pending.Choice == DatabaseChoice.Skipped && pending.ActivePath == null,
        "An in-flight startup update cannot undo Disable from another window");

    var owner = Open("disabled");
    server.Reply(Download(zip, version));
    await owner.RefreshAsync(true, null, CancellationToken.None, acknowledged: true);
    var player = Open("disabled");
    var settings = Open("disabled");
    owner.Disable();
    Expect(player.ActivePath == null, "Another player stops using the disabled copy on the next open");
    sent = server.Requests.Count;
    server.Reply(new(HttpStatusCode.NotModified));
    try { await settings.RefreshAsync(true, null, CancellationToken.None); }
    catch (IOException) { }
    Expect(server.Requests.Count == sent && settings.Choice == DatabaseChoice.Skipped &&
        Open("disabled").Choice == DatabaseChoice.Skipped,
        "A stale Check now cannot contact the provider or undo Disable");
    player.Reload();
    Expect(player.Choice == DatabaseChoice.Skipped, "Reopening settings reflects Disable in another player");
    server.Reply(new(HttpStatusCode.NotModified));
    await settings.RefreshAsync(false, null, CancellationToken.None, acknowledged: true);
    Expect(server.Requests.Count == sent + 1 && Open("disabled").Choice == DatabaseChoice.Manual &&
        player.ActivePath != null, "A fresh acknowledgement can re-enable a validated copy");

    var autorun = Open("automatic");
    server.Reply(Download(zip, version));
    await autorun.RefreshAsync(true, null, CancellationToken.None, acknowledged: true);
    var oldDialog = Open("automatic");
    autorun.SetAutomatic(false);
    server.Reply(new(HttpStatusCode.NotModified));
    await oldDialog.RefreshAsync(true, null, CancellationToken.None);
    Expect(Open("automatic").Choice == DatabaseChoice.Manual,
        "Check now preserves another window's decision to stop automatic checks");

    var fullSize = new byte[67_201_160];
    for (int position = 0; position < fullSize.Length; position += title.Length)
        title.AsSpan(0, Math.Min(fullSize.Length - position, title.Length)).CopyTo(fullSize.AsSpan(position));
    var large = Open("full-size");
    server.Reply(Download(Zip(("keydb.cfg", fullSize)), version));
    await large.RefreshAsync(true, null, CancellationToken.None, acknowledged: true);
    Expect(large.ActivePath != null && new FileInfo(large.ActivePath).Length == fullSize.Length,
        "Install a generated file matching the live English archive's uncompressed size");
    Expect(server.Requests.All(r => r.Method == HttpMethod.Get &&
        r.Address == "https://fvonline-db.bplaced.net/export/keydb_eng.zip"), "Only GET at the fixed HTTPS endpoint");
}
finally { root.Delete(true); }
Console.WriteLine($"{count - failed}/{count} checks passed");
return failed == 0 ? 0 : 1;

sealed class Clock : TimeProvider
{
    private DateTimeOffset now = new(2026, 1, 5, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => now;
    internal void Advance(TimeSpan by) => now += by;
}

sealed class OfflineServer : HttpMessageHandler
{
    internal readonly List<(HttpMethod Method, string? Address, DateTimeOffset? Since)> Requests = [];
    internal Func<CancellationToken, Task<HttpResponseMessage>>? Next;
    internal void Reply(HttpResponseMessage response) => Next = _ => Task.FromResult(response);
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Requests.Add((request.Method, request.RequestUri?.AbsoluteUri, request.Headers.IfModifiedSince));
        var reply = Next ?? throw new InvalidOperationException("Unexpected request");
        Next = null;
        return reply(token);
    }
}
