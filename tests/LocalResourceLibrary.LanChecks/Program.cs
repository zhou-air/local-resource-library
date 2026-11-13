using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LocalResourceLibrary.Core;
using LocalResourceLibrary.Lan;

namespace LocalResourceLibrary.LanChecks;

internal static class Program
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO/aDukAAAAASUVORK5CYII=");

    private static async Task<int> Main()
    {
        (string Name, Func<Task> Run)[] checks =
        [
            ("Service starts once, serves receiver and stops HTTP", Lifecycle),
            ("Receiver APIs require pairing token and reject cross-origin requests", Authorization),
            ("Preview grants cannot call receiver management APIs", OriginIsolation),
            ("Pending resources append, retain item IDs and original HTTP URLs", PendingQueue),
            ("SSE sends live snapshots, reconnects and tracks receiver presence", LiveReceivers),
            ("Clear removes temporary queue and revokes grants without deleting resources", ClearSession),
            ("HTML retains nested CSS, scripts, images, fonts and encoded filenames", HtmlAssets),
            ("Images, PDF, text and Markdown have native MIME, HEAD and range behavior", NativeTypes),
            ("Unsupported files, folders and missing items do not enter queue", RejectedSends),
            ("Deleted and missing resources cannot use stale preview grants", DeletedAndMissing),
            ("Moved resources and replacement files never reveal different file contents", MovedAndReplaced),
            ("Traversal, absolute paths and malformed grants cannot read outside HTML root", PathTraversal),
            ("Junctions in HTML roots and assets cannot cross authorization boundary", ReparsePoints),
            ("Other unsent files have no preview access", UnsentResources),
            ("Core concurrent writes coexist with preview list and send requests", CoreConcurrency),
            ("Occupied ports fail cleanly and a stopped service restarts with an empty queue", PortConflictAndRestart)
        ];
        var failures = 0;
        foreach (var (name, run) in checks)
        {
            try { await run(); Console.WriteLine($"PASS {name}"); }
            catch (Exception exception) { failures++; Console.Error.WriteLine($"FAIL {name}: {exception}"); }
        }
        Console.WriteLine($"{checks.Length - failures}/{checks.Length} checks passed.");
        return failures == 0 ? 0 : 1;
    }

    private static async Task Lifecycle()
    {
        using var fixture = new Fixture();
        await using var host = await Host.Start(fixture);
        Require(host.Service.IsRunning, "service is running");
        await host.Service.StartAsync();
        using var page = await host.Client.GetAsync(host.Receiver);
        Equal(HttpStatusCode.OK, page.StatusCode, "receiver page");
        Equal("text/html", page.Content.Headers.ContentType?.MediaType, "receiver MIME");
        var html = await page.Content.ReadAsStringAsync();
        var script = await host.Client.GetStringAsync(new Uri(host.Receiver, "receiver.js"));
        Require(script.Contains("_blank", StringComparison.Ordinal), "receiver opens native browser tabs");
        Require(!(html + script).Contains("window.open(", StringComparison.Ordinal), "receiver does not automatically create tabs");
        Require(host.Service.ReceiverAddresses.Count > 0, "receiver addresses available");
        Equal(0, host.Service.ConnectedReceivers, "no receivers before SSE connection");
        await host.Service.RefreshAddressesAsync();
        await host.Service.StopAsync();
        Require(!host.Service.IsRunning, "service stopped");
        await ConnectionRefused(host.Receiver);
    }

    private static async Task Authorization()
    {
        using var fixture = new Fixture();
        await using var host = await Host.Start(fixture);
        foreach (var path in new[] { "api/resources", "api/events", "api/clear" })
        {
            using var request = new HttpRequestMessage(path.EndsWith("clear", StringComparison.Ordinal) ? HttpMethod.Post : HttpMethod.Get, new Uri(host.Receiver, path));
            using var response = await host.Client.SendAsync(request);
            Denied(response, $"unauthorized {path}");
            Require(!(await response.Content.ReadAsStringAsync()).Contains(fixture.DatabasePath, StringComparison.OrdinalIgnoreCase), "no local paths in error");
        }
        using (var response = await host.Request("api/resources", token: "wrong-token")) Denied(response, "wrong token");
        foreach (var origin in new[] { "http://evil.example", host.Preview.GetLeftPart(UriPartial.Authority), "null" })
        {
            using var response = await host.Request("api/resources", origin: origin);
            Denied(response, $"untrusted Origin {origin}");
            Require(!response.Headers.Contains("Access-Control-Allow-Origin"), "no CORS grant");
        }
        using var sameOrigin = await host.Request("api/resources", origin: host.Receiver.GetLeftPart(UriPartial.Authority));
        Equal(HttpStatusCode.OK, sameOrigin.StatusCode, "same receiver origin allowed");
    }

    private static async Task OriginIsolation()
    {
        using var fixture = new Fixture();
        var file = fixture.Library.AddResource("file", fixture.Write("active/index.html", "<script>fetch('/api/clear',{method:'POST'})</script>")).Item;
        await using var host = await Host.Start(fixture);
        await host.Service.SendAsync(file.Id);
        var url = new Uri((await host.Resources()).Single().Url);
        Require(url.Port == host.Preview.Port && url.Port != host.Receiver.Port, "active preview uses separate HTTP origin");
        using (var response = await host.Client.GetAsync(new Uri(url, "/api/resources"))) Denied(response, "preview cannot list queue");
        using (var response = await host.Client.PostAsync(new Uri(url, "/api/clear"), null)) Denied(response, "preview cannot clear queue");
        using (var request = new HttpRequestMessage(HttpMethod.Post, new Uri(host.Receiver, "api/clear")))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Service.PairingToken);
            request.Headers.Add("Origin", url.GetLeftPart(UriPartial.Authority));
            using var response = await host.Client.SendAsync(request);
            Denied(response, "preview Origin cannot use receiver management token");
        }
        Equal(1, (await host.Resources()).Length, "denied calls keep queue");
        using var preview = await host.Client.GetAsync(url);
        Equal("nosniff", preview.Headers.GetValues("X-Content-Type-Options").Single(), "native content types cannot be sniffed");
        Require(preview.Headers.TryGetValues("Referrer-Policy", out var policy) && policy.Contains("no-referrer"), "grant not leaked by referrer");
    }

    private static async Task PendingQueue()
    {
        using var fixture = new Fixture();
        var text = fixture.Library.AddResource("file", fixture.Write("queue.txt", "queued"), "Named resource").Item;
        const string original = "https://example.test/path?b=2&a=%E4%B8%AD#section";
        var link = fixture.Library.AddResource("url", original, "Original link").Item;
        await using var host = await Host.Start(fixture);
        var first = await host.Service.SendAsync(text.Id);
        var second = await host.Service.SendAsync(text.Id);
        await host.Service.SendAsync(link.Id);
        Require(!first.HasReceiver && !second.HasReceiver, "offline sends queue without a receiver");
        Require(first.Entry.Id != second.Entry.Id, "every send gets a distinct entry");
        var rows = await host.Resources();
        Equal(3, rows.Length, "sends append");
        Equal(text.Id, rows[0].ItemId, "permanent library item ID");
        Equal("Named resource", rows[0].Name, "resource display name");
        Equal("text", rows[0].Type, "browser type");
        Equal(original, rows[2].Url, "original website URL retained");
        Equal("url", rows[2].Type, "website type");
        Require(rows[0].Url.StartsWith(host.Preview.AbsoluteUri, StringComparison.Ordinal), "list resolves preview link to request host");
        Require(!JsonSerializer.Serialize(rows).Contains(fixture.PathFor(""), StringComparison.OrdinalIgnoreCase), "queue never exposes Windows paths");
        Equal(0L, fixture.Library.GetResource(text.Id, false).OpenCount, "send does not count as a desktop open");
    }

    private static async Task LiveReceivers()
    {
        using var fixture = new Fixture();
        var item = fixture.Library.AddResource("file", fixture.Write("live.txt", "live")).Item;
        await using var host = await Host.Start(fixture);
        await host.Service.SendAsync(item.Id);
        using (var stream = await host.Events())
        {
            Equal(1, (await stream.Snapshot()).Length, "initial snapshot restores pending resources");
            await Eventually(() => host.Service.ConnectedReceivers == 1, "receiver count after SSE connect");
            var result = await host.Service.SendAsync(item.Id);
            Require(result.HasReceiver, "send reports connected receiver");
            Equal(2, (await stream.Snapshot()).Length, "live send delivers cumulative snapshot");
        }
        await Eventually(() => host.Service.ConnectedReceivers == 0, "receiver count after disconnect", seconds: 15);
        using var reconnect = await host.Events();
        Equal(2, (await reconnect.Snapshot()).Length, "reconnect preserves current session");
        Equal(2, (await host.Resources()).Length, "refresh/API restores current session");
        await host.Service.StopAsync();
        await Eventually(() => host.Service.ConnectedReceivers == 0, "stop closes receiver connection");
    }

    private static async Task ClearSession()
    {
        using var fixture = new Fixture();
        var path = fixture.Write("clear.txt", "preserve me");
        var item = fixture.Library.AddResource("file", path).Item;
        await using var host = await Host.Start(fixture);
        await host.Service.SendAsync(item.Id);
        var oldUrl = (await host.Resources()).Single().Url;
        using var stream = await host.Events();
        await stream.Snapshot();
        using (var response = await host.Request("api/clear", HttpMethod.Post)) Require(response.IsSuccessStatusCode, "clear succeeds");
        Equal(0, (await stream.Snapshot()).Length, "clear pushed to receiver");
        Equal(0, (await host.Resources()).Length, "queue cleared");
        using (var response = await host.Client.GetAsync(oldUrl)) Denied(response, "cleared grant revoked");
        Equal(item.Id, fixture.Library.GetResource(item.Id, false).Id, "library record retained");
        Equal("preserve me", File.ReadAllText(path), "original file retained");
    }

    private static async Task HtmlAssets()
    {
        using var fixture = new Fixture();
        const string html = "<!doctype html><link rel='stylesheet' href='assets/site.css'><script src='assets/app.js'></script><img src='图片 空格.png'>";
        var item = fixture.Library.AddResource("file", fixture.Write("site/index.html", html)).Item;
        fixture.Write("site/assets/site.css", "@font-face{font-family:local;src:url('font.woff2')}body{background-image:url('../图片 空格.png')}");
        fixture.Write("site/assets/app.js", "document.documentElement.dataset.loaded='true';");
        fixture.Write("site/assets/font.woff2", Encoding.ASCII.GetBytes("wOF2-fixture"));
        fixture.Write("site/图片 空格.png", Png);
        fixture.Write("site/literal%20name.png", Png);
        await using var host = await Host.Start(fixture);
        await host.Service.SendAsync(item.Id);
        var url = new Uri((await host.Resources()).Single().Url);
        using (var response = await host.Client.GetAsync(url))
        {
            Equal(HttpStatusCode.OK, response.StatusCode, "HTML response");
            Equal("text/html", response.Content.Headers.ContentType?.MediaType, "HTML native MIME");
            Equal(html, await response.Content.ReadAsStringAsync(), "HTML remains unmodified");
        }
        foreach (var (path, mime) in new[] { ("assets/site.css", "text/css"), ("assets/app.js", "text/javascript"), ("assets/font.woff2", "font/woff2"), ("图片 空格.png", "image/png"), ("literal%2520name.png", "image/png") })
        {
            using var response = await host.Client.GetAsync(new Uri(url, path));
            Equal(HttpStatusCode.OK, response.StatusCode, $"relative asset {path}");
            var actual = response.Content.Headers.ContentType?.MediaType;
            Require(actual == mime || (mime == "text/javascript" && actual == "application/javascript"), $"correct native MIME for {path}: {actual}");
            Require((await response.Content.ReadAsByteArrayAsync()).Length > 0, "asset bytes read on request");
        }
        var percentName = fixture.Library.AddResource("file", fixture.Write("site/%2e%2e.txt", "literal percent escapes remain a filename")).Item;
        await host.Service.SendAsync(percentName.Id);
        using var percentResponse = await host.Client.GetAsync((await host.Resources()).Last().Url);
        Equal(HttpStatusCode.OK, percentResponse.StatusCode, "registered main filename with literal percent escapes");
        Equal("literal percent escapes remain a filename", await percentResponse.Content.ReadAsStringAsync(), "URL path is decoded only once");
    }

    private static async Task NativeTypes()
    {
        using var fixture = new Fixture();
        (string File, byte[] Bytes, string Type, string Mime)[] files =
        [
            ("image.png", Png, "image", "image/png"),
            ("image.jpg", [255, 216, 255, 217], "image", "image/jpeg"),
            ("image.webp", Encoding.ASCII.GetBytes("RIFF0000WEBPVP8 "), "image", "image/webp"),
            ("image.gif", Encoding.ASCII.GetBytes("GIF89a"), "image", "image/gif"),
            ("document.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n% fixture\n%%EOF"), "pdf", "application/pdf"),
            ("plain.txt", Encoding.UTF8.GetBytes("中文 <script>alert(1)</script>"), "text", "text/plain"),
            ("notes.md", Encoding.UTF8.GetBytes("# Heading\n<script>alert(1)</script>"), "text", "text/plain")
        ];
        await using var host = await Host.Start(fixture);
        foreach (var file in files)
        {
            var item = fixture.Library.AddResource("file", fixture.Write(file.File, file.Bytes)).Item;
            await host.Service.SendAsync(item.Id);
            var row = (await host.Resources()).Last();
            Equal(file.Type, row.Type, $"type {file.File}");
            using var response = await host.Client.GetAsync(row.Url);
            Equal(HttpStatusCode.OK, response.StatusCode, $"native preview {file.File}");
            Equal(file.Mime, response.Content.Headers.ContentType?.MediaType, $"MIME {file.File}");
            Require((await response.Content.ReadAsByteArrayAsync()).SequenceEqual(file.Bytes), $"unchanged bytes {file.File}");
            using var head = new HttpRequestMessage(HttpMethod.Head, row.Url);
            using var headResponse = await host.Client.SendAsync(head);
            Equal(HttpStatusCode.OK, headResponse.StatusCode, "HEAD supports native browser resource probes");
            Equal(0, (await headResponse.Content.ReadAsByteArrayAsync()).Length, "HEAD has no body");
        }
        var pdf = (await host.Resources()).Single(row => row.Type == "pdf");
        using var request = new HttpRequestMessage(HttpMethod.Get, pdf.Url);
        request.Headers.Range = new RangeHeaderValue(0, 3);
        using var partial = await host.Client.SendAsync(request);
        Equal(HttpStatusCode.PartialContent, partial.StatusCode, "PDF byte range");
        Equal("%PDF", await partial.Content.ReadAsStringAsync(), "range bytes");
    }

    private static async Task RejectedSends()
    {
        using var fixture = new Fixture();
        var office = fixture.Library.AddResource("file", fixture.Write("office.docx", "unsupported")).Item;
        Directory.CreateDirectory(fixture.PathFor("folder"));
        var folder = fixture.Library.AddResource("folder", fixture.PathFor("folder")).Item;
        var missing = fixture.Library.AddResource("file", fixture.Write("vanished.txt", "missing")).Item;
        File.Delete(missing.Target);
        await using var host = await Host.Start(fixture);
        foreach (var id in new[] { office.Id, folder.Id, missing.Id, "missing-item" })
            await Throws(() => host.Service.SendAsync(id), $"reject send {id}");
        Equal(0, (await host.Resources()).Length, "failed sends append nothing");
    }

    private static async Task DeletedAndMissing()
    {
        using var fixture = new Fixture();
        var first = fixture.Library.AddResource("file", fixture.Write("deleted.txt", "first")).Item;
        var second = fixture.Library.AddResource("file", fixture.Write("missing.txt", "second")).Item;
        await using var host = await Host.Start(fixture);
        await host.Service.SendAsync(first.Id);
        await host.Service.SendAsync(second.Id);
        var rows = await host.Resources();
        fixture.Library.RemoveFromLibrary(first.Id);
        File.Delete(second.Target);
        foreach (var row in rows)
        {
            using var response = await host.Client.GetAsync(row.Url);
            Denied(response, "deleted record or missing path invalidates old grant");
            Require(!(await response.Content.ReadAsStringAsync()).Contains(fixture.PathFor(""), StringComparison.OrdinalIgnoreCase), "error hides absolute paths");
        }
        Require(File.Exists(first.Target), "removing resource record preserves original file");
    }

    private static async Task MovedAndReplaced()
    {
        using var fixture = new Fixture();
        var path = fixture.Write("identity.txt", "authorized-original");
        var item = fixture.Library.AddResource("file", path).Item;
        await using var host = await Host.Start(fixture);
        await host.Service.SendAsync(item.Id);
        var oldUrl = (await host.Resources()).Single().Url;
        File.Move(path, fixture.PathFor("moved-original.txt"));
        using (var moved = await host.Client.GetAsync(oldUrl))
        {
            var body = await moved.Content.ReadAsStringAsync();
            Require(!moved.IsSuccessStatusCode || body == "authorized-original", "moved path returns original bytes or clear failure");
        }
        // Keep the old file alive elsewhere so an NTFS file ID cannot be reused for the replacement.
        fixture.Write("identity.txt", "private-replacement-do-not-expose");
        using var replaced = await host.Client.GetAsync(oldUrl);
        var replacementBody = await replaced.Content.ReadAsStringAsync();
        Require(!replacementBody.Contains("private-replacement-do-not-expose", StringComparison.Ordinal), "old grant never reads file substituted at its old path");
        Require(!replaced.IsSuccessStatusCode || replacementBody == "authorized-original", "replacement fails or follows verified original identity");
        // Explicit path repair changes resource context and cannot silently redirect an old grant to another file.
        var repaired = fixture.Write("repaired.txt", "different-repaired-file");
        fixture.Library.RepairPath(item.Id, repaired);
        using var changed = await host.Client.GetAsync(oldUrl);
        Denied(changed, "path repair invalidates previously sent capability");
    }

    private static async Task PathTraversal()
    {
        using var fixture = new Fixture();
        const string secret = "outside-root-secret-content";
        fixture.Write("private.txt", secret);
        var item = fixture.Library.AddResource("file", fixture.Write("public/index.html", "public content")).Item;
        await using var host = await Host.Start(fixture);
        await host.Service.SendAsync(item.Id);
        var url = new Uri((await host.Resources()).Single().Url);
        var prefix = url.AbsolutePath[..(url.AbsolutePath.LastIndexOf('/') + 1)];
        foreach (var suffix in new[] { "../private.txt", "%2e%2e/private.txt", "%2E%2E%2fprivate.txt", "..%5cprivate.txt", "%252e%252e%252fprivate.txt", "%2fetc%2fpasswd", "C:%5cWindows%5cwin.ini", "assets/../../private.txt", "%00private.txt" })
        {
            var response = await RawGet(host.Preview.Port, prefix + suffix);
            Require(!response.Contains(secret, StringComparison.Ordinal), $"traversal must not disclose outside bytes: {suffix}");
            var status = int.Parse(response.Split(' ')[1]);
            Require(status >= 400, $"traversal request rejected: {suffix} ({status})");
        }
        foreach (var device in new[] { "NUL.txt", "CON.txt", "PRN.txt", "AUX.txt", "COM1.txt", "LPT9.txt", "CONIN%24.txt", "CONOUT%24.txt", "COM%C2%B9.txt", "NUL%20.txt" })
        {
            var response = await RawGet(host.Preview.Port, prefix + device);
            var status = int.Parse(response.Split(' ')[1]);
            Equal(403, status, $"reserved DOS name is rejected before opening: {device}");
        }
        using var invalid = await host.Client.GetAsync(new Uri(host.Preview, "/r/not-a-grant/private.txt"));
        Denied(invalid, "unguessable grant required");
    }

    private static async Task ReparsePoints()
    {
        using var fixture = new Fixture();
        var outside = fixture.Write("outside/secret.txt", "junction-outside-secret");
        fixture.Write("outside/index.html", "junction-root-secret");
        var html = fixture.Library.AddResource("file", fixture.Write("site/index.html", "safe root")).Item;
        fixture.Write("site/replaceable/secret.txt", "initial safe asset");
        fixture.Junction("site/linked", Path.GetDirectoryName(outside)!);
        fixture.Junction("linked-root", Path.GetDirectoryName(outside)!);
        var linked = fixture.Library.AddResource("file", fixture.PathFor("linked-root/index.html")).Item;
        await using var host = await Host.Start(fixture);
        await host.Service.SendAsync(html.Id);
        var url = new Uri((await host.Resources()).Single().Url);
        using var response = await host.Client.GetAsync(new Uri(url, "linked/secret.txt"));
        Denied(response, "junction asset escape rejected");
        Require(!(await response.Content.ReadAsStringAsync()).Contains("junction-outside-secret", StringComparison.Ordinal), "junction target never read");
        Directory.Move(fixture.PathFor("site/replaceable"), fixture.PathFor("original-assets"));
        fixture.Junction("site/replaceable", Path.GetDirectoryName(outside)!);
        using var swapped = await host.Client.GetAsync(new Uri(url, "replaceable/secret.txt"));
        Denied(swapped, "each request revalidates directory components after send");
        Require(!(await swapped.Content.ReadAsStringAsync()).Contains("junction-outside-secret", StringComparison.Ordinal), "new junction cannot use an existing grant");
        await Throws(() => host.Service.SendAsync(linked.Id), "registered root through a reparse point rejected");
    }

    private static async Task UnsentResources()
    {
        using var fixture = new Fixture();
        var text = fixture.Library.AddResource("file", fixture.Write("shared.txt", "shared")).Item;
        var privateFile = fixture.Library.AddResource("file", fixture.Write("private.txt", "unsent-secret")).Item;
        await using var host = await Host.Start(fixture);
        await host.Service.SendAsync(text.Id);
        var url = new Uri((await host.Resources()).Single().Url);
        using var sameGrant = await host.Client.GetAsync(new Uri(url, "private.txt"));
        Denied(sameGrant, "non-HTML file grant does not expose siblings");
        foreach (var path in new[] { $"/r/{privateFile.Id}/private.txt", $"/files/{privateFile.Id}", $"/api/resources/{privateFile.Id}" })
        {
            using var response = await host.Client.GetAsync(new Uri(host.Preview, path));
            Denied(response, "item ID alone is no read capability");
            Require(!(await response.Content.ReadAsStringAsync()).Contains("unsent-secret", StringComparison.Ordinal), "unsent file remains private");
        }
    }

    private static async Task CoreConcurrency()
    {
        using var fixture = new Fixture();
        var project = fixture.Library.CreateProject("Original collection");
        var item = fixture.Library.AddResource("file", fixture.Write("concurrent.txt", "unchanged content"), projectIds: [project.Id]).Item;
        var other = fixture.Service();
        await using var host = await Host.Start(fixture);
        await Task.WhenAll(
            Task.Run(() => { for (var index = 0; index < 15; index++) other.PatchResourceMetadata(new ResourceMetadataPatch(item.Id, Description: $"Description {index}")); }),
            Task.Run(async () => { for (var index = 0; index < 15; index++) await host.Service.SendAsync(item.Id); }),
            Task.Run(async () => { for (var index = 0; index < 15; index++) await host.Resources(); }));
        Equal(15, (await host.Resources()).Length, "all concurrent sends retained");
        var current = fixture.Library.GetResource(item.Id, false);
        Equal("Description 14", current.Description, "metadata writes preserved");
        Equal(project.Id, current.Projects.Single().Id, "project membership unchanged");
        Equal(0L, current.OpenCount, "preview leaves open counters unchanged");
        Equal("unchanged content", File.ReadAllText(current.Target), "preview does not mutate original");
    }

    private static async Task PortConflictAndRestart()
    {
        using var fixture = new Fixture();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var busy = ((IPEndPoint)listener.LocalEndpoint).Port;
        var free = Fixture.FreePort();
        while (free == busy) free = Fixture.FreePort();
        await using (var conflict = new LanPreviewService(fixture.Library, new LanPreviewOptions { ReceiverPort = busy, PreviewPort = free }))
        {
            try { await conflict.StartAsync(); }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or SocketException) { }
            Require(!conflict.IsRunning, "busy port does not leave partially started service");
            Require(!string.IsNullOrWhiteSpace(conflict.LastError), "busy port reports a useful error");
            await ConnectionRefused(new Uri($"http://127.0.0.1:{free}/"));
        }
        await using var host = await Host.Start(fixture);
        var item = fixture.Library.AddResource("file", fixture.Write("restart.txt", "restart")).Item;
        await host.Service.SendAsync(item.Id);
        var old = (await host.Resources()).Single().Url;
        await host.Service.StopAsync();
        await host.Service.StartAsync();
        Equal(0, (await host.Resources()).Length, "restart clears temporary session");
        using var revoked = await host.Client.GetAsync(old);
        Denied(revoked, "restart revokes old capabilities");
    }

    private static async Task<string> RawGet(int port, string path)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
        await using var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n"), timeout.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(timeout.Token);
    }

    private static async Task ConnectionRefused(Uri uri)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var client = new TcpClient();
        try { await client.ConnectAsync(IPAddress.Parse(uri.Host), uri.Port, timeout.Token); }
        catch (SocketException exception) when (exception.SocketErrorCode == SocketError.ConnectionRefused) { return; }
        throw new InvalidOperationException($"Stopped TCP listener still accepted a fresh connection to {uri}");
    }

    private static async Task Eventually(Func<bool> condition, string message, int seconds = 5)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition() && DateTime.UtcNow < until) await Task.Delay(30);
        Require(condition(), message);
    }

    private static async Task Throws(Func<Task> action, string message)
    {
        try { await action(); }
        catch { return; }
        throw new InvalidOperationException(message);
    }

    private static void Denied(HttpResponseMessage response, string message) => Require((int)response.StatusCode >= 400, $"{message}: got {(int)response.StatusCode}");
    private static void Equal<T>(T expected, T actual, string message) => Require(EqualityComparer<T>.Default.Equals(expected, actual), $"{message}: expected '{expected}', got '{actual}'");
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    private sealed class Host : IAsyncDisposable
    {
        internal LanPreviewService Service { get; }
        internal HttpClient Client { get; } = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };
        internal Uri Receiver { get; }
        internal Uri Preview { get; }

        private Host(Fixture fixture)
        {
            var receiverPort = Fixture.FreePort();
            var previewPort = Fixture.FreePort();
            while (receiverPort == previewPort) previewPort = Fixture.FreePort();
            Service = new LanPreviewService(fixture.Library, new LanPreviewOptions { ReceiverPort = receiverPort, PreviewPort = previewPort });
            Receiver = new Uri($"http://127.0.0.1:{receiverPort}/");
            Preview = new Uri($"http://127.0.0.1:{previewPort}/");
        }

        internal static async Task<Host> Start(Fixture fixture)
        {
            var host = new Host(fixture);
            try
            {
                await host.Service.StartAsync();
                Require(host.Service.IsRunning, $"start succeeds: {host.Service.LastError}");
                return host;
            }
            catch { await host.DisposeAsync(); throw; }
        }

        internal async Task<HttpResponseMessage> Request(string path, HttpMethod? method = null, string? token = null, string? origin = null)
        {
            using var request = new HttpRequestMessage(method ?? HttpMethod.Get, new Uri(Receiver, path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? Service.PairingToken);
            if (origin != null) request.Headers.Add("Origin", origin);
            return await Client.SendAsync(request);
        }

        internal async Task<ReceivedResource[]> Resources()
        {
            using var response = await Request("api/resources");
            response.EnsureSuccessStatusCode();
            return JsonSerializer.Deserialize<ReceivedResource[]>(await response.Content.ReadAsStringAsync(), Json)!;
        }

        internal async Task<EventStream> Events()
        {
            var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, MaxResponseDrainSize = 0 });
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Receiver, "api/events"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Service.PairingToken);
            try
            {
                var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                response.EnsureSuccessStatusCode();
                Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType, "SSE MIME");
                return new EventStream(client, response, new StreamReader(await response.Content.ReadAsStreamAsync()));
            }
            catch { client.Dispose(); throw; }
        }

        public async ValueTask DisposeAsync()
        {
            await Service.DisposeAsync();
            Client.Dispose();
        }
    }

    private sealed class EventStream(HttpClient client, HttpResponseMessage response, StreamReader reader) : IDisposable
    {
        internal async Task<ReceivedResource[]> Snapshot()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            string? eventName = null;
            var data = new StringBuilder();
            while (await reader.ReadLineAsync(timeout.Token) is { } line)
            {
                if (line.StartsWith("event:", StringComparison.Ordinal)) eventName = line[6..].Trim();
                else if (line.StartsWith("data:", StringComparison.Ordinal)) data.Append(line[5..].TrimStart());
                else if (line.Length == 0)
                {
                    if (eventName == "snapshot" && data.Length > 0) return JsonSerializer.Deserialize<ReceivedResource[]>(data.ToString(), Json)!;
                    eventName = null;
                    data.Clear();
                }
            }
            throw new InvalidOperationException("SSE closed before next snapshot.");
        }

        public void Dispose() { response.Dispose(); reader.Dispose(); client.Dispose(); }
    }
}
