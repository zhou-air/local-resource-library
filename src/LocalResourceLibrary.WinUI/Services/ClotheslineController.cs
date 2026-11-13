using System.Diagnostics;

namespace LocalResourceLibrary.WinUI.Services;

/// <summary>The companion owns only the transparent desktop surface; Core owns all references.</summary>
internal sealed class ClotheslineController(string databasePath)
{
    private readonly string _directory = Path.GetDirectoryName(databasePath)!;
    private readonly string _executable = Path.Combine(AppContext.BaseDirectory, "clothesline", "LocalResourceLibrary.Clothesline.exe");

    public void Send(string? command = null)
    {
        if (!File.Exists(_executable))
            throw new FileNotFoundException("晾衣绳程序缺失，请使用完整发布目录或重新构建解决方案。", _executable);
        var start = new ProcessStartInfo(_executable) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--data-dir");
        start.ArgumentList.Add(_directory);
        start.ArgumentList.Add("--parent-pid");
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        if (command != null) start.ArgumentList.Add(command);
        using var process = Process.Start(start);
    }
}
