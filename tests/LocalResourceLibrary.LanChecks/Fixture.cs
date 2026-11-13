using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using LocalResourceLibrary.Core;
using Microsoft.Data.Sqlite;

namespace LocalResourceLibrary.LanChecks;

internal sealed class Fixture : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "LocalResourceLibrary.LanChecks", Guid.NewGuid().ToString("N"));
    internal string DatabasePath { get; }
    internal NoShellPlatform Platform { get; } = new();
    internal LibraryService Library { get; }
    private readonly List<string> links = [];

    internal Fixture()
    {
        Directory.CreateDirectory(root);
        DatabasePath = Path.Combine(root, "library.db");
        Library = Service();
    }

    internal LibraryService Service() => new(DatabasePath, Platform);
    internal string PathFor(string name) => Path.GetFullPath(Path.Combine(root, name));

    internal string Write(string name, string contents)
    {
        var path = PathFor(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    internal string Write(string name, byte[] contents)
    {
        var path = PathFor(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, contents);
        return path;
    }

    internal static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    internal void Junction(string name, string target)
    {
        var path = PathFor(name);
        if (OperatingSystem.IsWindows())
        {
            var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { "/d", "/c", "mklink", "/J", path, target }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException($"Could not create fixture junction: {output}");
        }
        else Directory.CreateSymbolicLink(path, target);
        links.Add(path);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        var expectedParent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "LocalResourceLibrary.LanChecks"));
        var resolved = Path.GetFullPath(root);
        if (!string.Equals(Path.GetDirectoryName(resolved), expectedParent, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Refusing to clean up outside this fixture's temporary directory.");
        foreach (var link in links)
        {
            if (!Path.GetFullPath(link).StartsWith(resolved + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Refusing to unlink outside this fixture's temporary directory.");
            if (Directory.Exists(link)) Directory.Delete(link);
        }
        Directory.Delete(resolved, recursive: true);
    }
}

internal sealed class NoShellPlatform : IResourcePlatform
{
    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public void Open(string path, string type) => throw new InvalidOperationException("Preview must not launch the shell.");
    public void OpenLocation(string path, string type) => throw new InvalidOperationException("Preview must not launch Explorer.");
    public void Move(string oldPath, string newPath, string type) => throw new InvalidOperationException("Preview must not mutate files.");
}
