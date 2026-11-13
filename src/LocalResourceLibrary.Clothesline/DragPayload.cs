using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using LocalResourceLibrary.Core;

namespace LocalResourceLibrary.Clothesline;

/// <summary>Real Windows OLE formats shared with Explorer, desktop apps and browsers.</summary>
internal static class DragPayload
{
    internal static string[] ReadItemIds(IDataObject data, string databasePath)
    {
        const string format = "LocalResourceLibrary.ItemReferences.v1";
        try
        {
            var value = TryReadFormat(data, format);
            if (value == null) return [];
            var text = value switch { string s => s, MemoryStream stream => Encoding.UTF8.GetString(stream.ToArray()).TrimEnd('\0'), _ => "" };
            using var json = JsonDocument.Parse(text);
            var root = json.RootElement;
            if (root.GetProperty("Version").GetInt32() != 1 || !string.Equals(Path.GetFullPath(root.GetProperty("LibraryPath").GetString()!),
                Path.GetFullPath(databasePath), StringComparison.OrdinalIgnoreCase)) return [];
            var ids = root.GetProperty("ItemIds").EnumerateArray().Select(item => item.GetString()).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id!).Distinct(StringComparer.Ordinal).ToArray();
            return ids.Length <= 10000 ? ids : [];
        }
        catch { return []; }
    }

    internal static string[] Read(IDataObject data)
    {
        try { return ReadCore(data); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or IOException or ArgumentException)
        { return []; }
    }

    private static string[] ReadCore(IDataObject data)
    {
        if (TryReadFormat(data, DataFormats.FileDrop) is string[] paths)
            return paths.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var format in new[] { "UniformResourceLocatorW", "UniformResourceLocator", DataFormats.UnicodeText, DataFormats.Text })
        {
            var value = TryReadFormat(data, format);
            if (value == null) continue;
            var text = value switch
            {
                string s => s,
                MemoryStream stream => (format == "UniformResourceLocatorW" ? Encoding.Unicode : Encoding.UTF8).GetString(stream.ToArray()),
                _ => ""
            };
            var urls = text.Trim('\0', ' ', '\r', '\n').Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(IsWebUrl).Distinct(StringComparer.Ordinal).ToArray();
            if (urls.Length > 0) return urls;
        }
        return [];
    }

    private static object? TryReadFormat(IDataObject data, string format)
    {
        try { return data.GetDataPresent(format) ? data.GetData(format) : null; }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or IOException or ArgumentException)
        { return null; } // A delayed-rendering failure in one advertised format must not hide valid alternatives.
    }

    internal static DataObject Create(IReadOnlyList<ResourceItem> items)
    {
        var data = new DataObject();
        var paths = items.Where(item => !item.IsUrl).Select(item => item.Target).ToArray();
        if (paths.Length > 0) data.SetData(DataFormats.FileDrop, paths);
        var text = string.Join(Environment.NewLine, items.Select(item => item.Target));
        data.SetData(DataFormats.UnicodeText, text);
        data.SetData(DataFormats.Text, text);
        if (items.Count == 1 && items[0].IsUrl)
        {
            data.SetData("UniformResourceLocatorW", new MemoryStream(Encoding.Unicode.GetBytes(items[0].Target + "\0")));
            data.SetData("UniformResourceLocator", new MemoryStream(Encoding.UTF8.GetBytes(items[0].Target + "\0")));
        }
        // Do not offer Move. The shelf only stores references and retains them after every drag.
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1)));
        return data;
    }

    private static bool IsWebUrl(string text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http";
}
