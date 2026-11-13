using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using LocalResourceLibrary.Core;

namespace LocalResourceLibrary.Clothesline;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var dataDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Value(args, "--data-dir") ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalResourceLibrary")));
        Directory.CreateDirectory(dataDirectory);
        Log.Initialize(dataDirectory);
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataDirectory.ToUpperInvariant())))[..24];
        using var mutex = new Mutex(false, "Local\\LocalResourceLibrary.Clothesline." + identity);
        var ownsMutex = false;
        try
        {
            try { ownsMutex = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { ownsMutex = true; }
            if (!ownsMutex)
            {
                if (!SendCommand(identity, args)) { Log.Write("无法连接已经运行的晾衣绳。"); return 2; }
                return 0;
            }
            if (args.Contains("--quit") || args.Contains("--hide")) return 0;
            var service = new LibraryService(Path.Combine(dataDirectory, "library.db"));
            service.EnsureClotheslineProject();
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += (_, e) =>
            {
                Log.Write(e.Exception.ToString());
                e.Handled = true;
                MessageBox.Show(e.Exception.Message, "晾衣绳", MessageBoxButton.OK, MessageBoxImage.Warning);
            };
            var window = new ShelfWindow(service, dataDirectory);
            app.MainWindow = window;
            using var cancellation = new CancellationTokenSource();
            window.Closed += (_, _) => cancellation.Cancel();
            window.Loaded += (_, _) => window.ProcessCommand(args);
            _ = ServeCommands(identity, window, cancellation.Token);
            Log.Write("启动：" + dataDirectory);
            app.Run(window);
            Log.Write("退出，已释放热键和窗口。");
            return 0;
        }
        catch (Exception error)
        {
            Log.Write(error.ToString());
            MessageBox.Show(error.Message, "晾衣绳启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
        finally { if (ownsMutex) mutex.ReleaseMutex(); }
    }

    internal static string? Value(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static bool SendCommand(string identity, string[] args)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", "LocalResourceLibrary.Clothesline." + identity,
                    PipeDirection.InOut, PipeOptions.CurrentUserOnly);
                client.Connect(600);
                using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                writer.WriteLine(JsonSerializer.Serialize(args));
                // Commands run on the UI thread; connection delivery is enough for nonblocking launchers.
                return true;
            }
            catch (Exception error) when (error is IOException or TimeoutException) { Thread.Sleep(100); }
        }
        return false;
    }

    private static async Task ServeCommands(string identity, ShelfWindow window, CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream("LocalResourceLibrary.Clothesline." + identity,
                    PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(cancellation).ConfigureAwait(false);
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                var line = await reader.ReadLineAsync(cancellation).ConfigureAwait(false);
                if (line is not null && line.Length < 131072)
                {
                    var command = JsonSerializer.Deserialize<string[]>(line);
                    if (command != null) await window.Dispatcher.InvokeAsync(() => window.ProcessCommand(command));
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception error)
            {
                if (!cancellation.IsCancellationRequested) Log.Write("IPC: " + error.Message);
            }
        }
    }
}

internal static class Log
{
    private static string? path;
    private static readonly object gate = new();
    internal static void Initialize(string directory) => path = Path.Combine(directory, "clothesline.log");
    internal static void Write(string text)
    {
        lock (gate)
        {
            try
            {
                if (path == null) return;
                if (File.Exists(path) && new FileInfo(path).Length > 2_000_000) File.WriteAllText(path, "");
                File.AppendAllText(path, $"{DateTimeOffset.Now:O} {text}{Environment.NewLine}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
