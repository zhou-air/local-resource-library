using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using LocalResourceLibrary.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LocalResourceLibrary.Lan;

/// <summary>Application-owned, read-only LAN preview. No second database or file scans.</summary>
public sealed class LanPreviewService : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly LibraryService library;
    private readonly LanPreviewOptions options;
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private readonly object gate = new();
    private readonly List<ReceivedResource> entries = [];
    private readonly Dictionary<string, FileGrant> grants = new(StringComparer.Ordinal);
    private readonly HashSet<Channel<bool>> receivers = [];
    private WebApplication? application;
    private IPAddress[] boundAddresses = [];
    private CancellationTokenSource? session;
    private bool disposed;
    public string PairingToken { get; }
    public string? LastError { get; private set; }
    public bool IsRunning { get { lock (gate) return application != null; } }
    public int ConnectedReceivers { get { lock (gate) return receivers.Count; } }
    public IReadOnlyList<string> ReceiverAddresses
    {
        get { lock (gate) return application == null ? [] : boundAddresses.Where(a => !IPAddress.IsLoopback(a))
            .Select(a => $"http://{a}:{options.ReceiverPort}/").ToArray(); }
    }

    public LanPreviewService(LibraryService library, LanPreviewOptions? options = null)
    {
        this.library = library ?? throw new ArgumentNullException(nameof(library));
        this.options = options ?? new LanPreviewOptions();
        if (this.options.ReceiverPort is < 1024 or > 65535 || this.options.PreviewPort is < 1024 or > 65535 ||
            this.options.ReceiverPort == this.options.PreviewPort) throw new ArgumentException("请为接收与预览配置两个不同的有效端口。");
        PairingToken = this.options.PairingToken ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        if (PairingToken.Length < 32 || PairingToken.Length > 256 || PairingToken.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            throw new ArgumentException("配对令牌格式无效。");
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { ObjectDisposedException.ThrowIf(disposed, this); if (!IsRunning) await StartCoreAsync(cancellationToken).ConfigureAwait(false); }
        finally { lifecycle.Release(); }
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        var addresses = LanNetwork.Addresses();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        { Args = [], EnvironmentName = Environments.Production, ContentRootPath = AppContext.BaseDirectory });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders(); // No URLs, tokens, local paths or resource names written to logs.
        builder.Services.AddSingleton<IHostLifetime, ApplicationOwnedLifetime>();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.AddServerHeader = false;
            server.Limits.MaxRequestBodySize = 1024;
            server.Limits.MaxConcurrentConnections = 64;
            foreach (var address in addresses)
            {
                server.Listen(address, options.ReceiverPort);
                server.Listen(address, options.PreviewPort);
            }
        });
        var app = builder.Build();
        var cancellation = new CancellationTokenSource();
        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            var local = context.Connection.LocalIpAddress;
            if (local == null || context.Connection.RemoteIpAddress is not { } remote || !LanNetwork.IsPrivate(remote) ||
                !IPAddress.TryParse(context.Request.Host.Host, out var host) || !host.Equals(local) ||
                !addresses.Contains(local) || context.Request.Host.Port != context.Connection.LocalPort)
            { context.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
            try { await next(context).ConfigureAwait(false); }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested || cancellation.IsCancellationRequested) { }
            catch (Exception exception) when (!context.Response.HasStarted && exception is
                IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException or KeyNotFoundException)
            {
                context.Response.StatusCode = exception is UnauthorizedAccessException ? 403 : 404;
                await context.Response.WriteAsync("资源不可用，请在电脑上检查并重新发送。", context.RequestAborted).ConfigureAwait(false);
            }
            catch (Exception) when (!context.Response.HasStarted)
            {
                context.Response.StatusCode = 503;
                await context.Response.WriteAsync("预览暂时不可用，请稍后重试。", context.RequestAborted).ConfigureAwait(false);
            }
        });
        app.MapGet("/", (HttpContext context) => ReceiverPage(context, "receiver.html", "text/html; charset=utf-8"));
        app.MapGet("/receiver.js", (HttpContext context) => ReceiverPage(context, "receiver.js", "text/javascript; charset=utf-8"));
        app.MapGet("/receiver.css", (HttpContext context) => ReceiverPage(context, "receiver.css", "text/css; charset=utf-8"));
        app.MapGet("/api/resources", (HttpContext context) => Authorized(context)
            ? Results.Json(Snapshot(context), JsonOptions) : Results.Unauthorized());
        app.MapPost("/api/clear", (HttpContext context) =>
        {
            if (!Authorized(context)) return Results.Unauthorized();
            lock (gate) { entries.Clear(); grants.Clear(); Signal(); }
            return Results.NoContent();
        });
        app.MapGet("/api/events", (HttpContext context) => EventsAsync(context, cancellation.Token));
        app.MapMethods("/r/{grant}/{**relativePath}", ["GET", "HEAD"],
            (HttpContext context, string grant, string? relativePath) => Preview(context, grant, relativePath));
        try
        {
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
            lock (gate) { boundAddresses = addresses; session = cancellation; application = app; LastError = null; }
        }
        catch (Exception exception)
        {
            // A late bind failure can occur after Kestrel has bound earlier addresses.
            // Explicitly stop even an unsuccessfully started host before disposing its services.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await cancellation.CancelAsync().ConfigureAwait(false);
            try { await app.StopAsync(cleanup.Token).ConfigureAwait(false); }
            finally { await app.DisposeAsync().ConfigureAwait(false); cancellation.Dispose(); }
            LastError = "局域网服务启动失败。请检查端口是否被占用或网络是否可用。";
            if (exception is OperationCanceledException) throw;
            throw new InvalidOperationException(LastError);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await StopCoreAsync(cancellationToken).ConfigureAwait(false); }
        finally { lifecycle.Release(); }
    }

    private async Task StopCoreAsync(CancellationToken cancellationToken)
    {
        WebApplication? app;
        CancellationTokenSource? cancellation;
        lock (gate)
        {
            app = application; application = null; cancellation = session; session = null;
            entries.Clear(); grants.Clear(); boundAddresses = [];
            foreach (var receiver in receivers) receiver.Writer.TryComplete();
            receivers.Clear();
        }
        if (app == null) return;
        await cancellation!.CancelAsync().ConfigureAwait(false);
        try { await app.StopAsync(cancellationToken).ConfigureAwait(false); }
        finally { await app.DisposeAsync().ConfigureAwait(false); cancellation.Dispose(); }
    }

    public async Task RefreshAddressesAsync(CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!IsRunning) return;
            var addresses = LanNetwork.Addresses();
            if (addresses.ToHashSet().SetEquals(boundAddresses)) return;
            await StopCoreAsync(cancellationToken).ConfigureAwait(false);
            await StartCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { lifecycle.Release(); }
    }

    public Task<SendResult> SendAsync(string itemId, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate) if (application == null) throw new InvalidOperationException("局域网服务未启动，请先打开局域网预览。");
        var item = library.GetResource(itemId, resolvePath: true);
        FileGrant? fileGrant = null;
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var type = "url";
        var url = item.Target;
        if (item.IsUrl) ResourceUrls.Normalize(item.Target);
        else
        {
            fileGrant = PreviewFiles.CreateGrant(item);
            type = PreviewFiles.ResourceType(fileGrant.Target);
            url = $"/r/{id}/{Uri.EscapeDataString(Path.GetFileName(fileGrant.Target))}";
        }
        var entry = new ReceivedResource(id, item.Id, item.DisplayName, type, url, DateTimeOffset.UtcNow);
        lock (gate)
        {
            if (application == null) throw new InvalidOperationException("局域网服务已停止，请重新启动后发送。");
            entries.Add(entry);
            if (fileGrant != null) grants.Add(id, fileGrant);
            Signal();
            return new SendResult(entry, receivers.Count > 0);
        }
    }, cancellationToken);

    private bool Authorized(HttpContext context)
    {
        if (context.Connection.LocalPort != options.ReceiverPort) return false;
        var origin = context.Request.Headers.Origin;
        if (origin.Count > 0 && origin.ToString() != $"http://{context.Request.Host}") return false;
        var supplied = context.Request.Headers.Authorization.ToString();
        var expected = "Bearer " + PairingToken;
        return supplied.Length == expected.Length && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(supplied), Encoding.UTF8.GetBytes(expected));
    }

    private IResult ReceiverPage(HttpContext context, string name, string mime)
    {
        if (context.Connection.LocalPort != options.ReceiverPort) return Results.NotFound();
        context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        context.Response.Headers["X-Frame-Options"] = "DENY";
        var stream = typeof(LanPreviewService).Assembly.GetManifestResourceStream($"LocalResourceLibrary.Lan.Web.{name}")!;
        return Results.File(stream, mime);
    }

    private ReceivedResource[] Snapshot(HttpContext context)
    {
        lock (gate) return entries.Select(e => e.Type == "url" ? e : e with
        { Url = $"http://{context.Request.Host.Host}:{options.PreviewPort}{e.Url}" }).ToArray();
    }

    private void Signal() { foreach (var receiver in receivers) receiver.Writer.TryWrite(true); }

    private async Task EventsAsync(HttpContext context, CancellationToken stopping)
    {
        if (!Authorized(context)) { context.Response.StatusCode = 401; return; }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping);
        var token = linked.Token;
        var channel = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
        lock (gate) { if (application == null) { context.Response.StatusCode = 503; return; } receivers.Add(channel); }
        context.Response.ContentType = "text/event-stream; charset=utf-8";
        context.Response.Headers["X-Accel-Buffering"] = "no";
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        try
        {
            await WriteSnapshotAsync(context, token).ConfigureAwait(false);
            using var heartbeat = new PeriodicTimer(TimeSpan.FromSeconds(10));
            var tick = heartbeat.WaitForNextTickAsync(token).AsTask();
            var changed = channel.Reader.WaitToReadAsync(token).AsTask();
            while (!token.IsCancellationRequested)
            {
                var ready = await Task.WhenAny(tick, changed).ConfigureAwait(false);
                if (ready == changed)
                {
                    if (!await changed.ConfigureAwait(false)) break;
                    while (channel.Reader.TryRead(out _)) { }
                    await WriteSnapshotAsync(context, token).ConfigureAwait(false);
                    changed = channel.Reader.WaitToReadAsync(token).AsTask();
                }
                else
                {
                    if (!await tick.ConfigureAwait(false)) break;
                    await context.Response.WriteAsync(": heartbeat\n\n", token).ConfigureAwait(false);
                    await context.Response.Body.FlushAsync(token).ConfigureAwait(false);
                    tick = heartbeat.WaitForNextTickAsync(token).AsTask();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (IOException) { }
        finally { lock (gate) receivers.Remove(channel); }
    }

    private async Task WriteSnapshotAsync(HttpContext context, CancellationToken token)
    {
        await context.Response.WriteAsync("event: snapshot\ndata: " + JsonSerializer.Serialize(Snapshot(context), JsonOptions) + "\n\n", token).ConfigureAwait(false);
        await context.Response.Body.FlushAsync(token).ConfigureAwait(false);
    }

    private IResult Preview(HttpContext context, string grant, string? relativePath)
    {
        if (context.Connection.LocalPort != options.PreviewPort || string.IsNullOrEmpty(relativePath)) return Results.NotFound();
        FileGrant? file;
        lock (gate) grants.TryGetValue(grant, out file);
        if (file == null) return Results.NotFound();
        var current = library.GetResource(file.ItemId, resolvePath: false);
        var (stream, mime) = PreviewFiles.Open(file, current, relativePath);
        context.Response.Headers["Content-Security-Policy"] = "sandbox allow-scripts allow-same-origin; worker-src 'none'; frame-ancestors 'none'";
        context.Response.Headers["X-Frame-Options"] = "DENY";
        return Results.File(stream, mime, enableRangeProcessing: true);
    }

    public async ValueTask DisposeAsync()
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try { if (disposed) return; disposed = true; await StopCoreAsync(CancellationToken.None).ConfigureAwait(false); }
        finally { lifecycle.Release(); }
    }

    private sealed class ApplicationOwnedLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
