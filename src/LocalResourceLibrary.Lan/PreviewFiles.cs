using System.Runtime.InteropServices;
using System.Text;
using LocalResourceLibrary.Core;
using Microsoft.Win32.SafeHandles;

namespace LocalResourceLibrary.Lan;

internal sealed record FileGrant(string ItemId, string Target, string Root, FileIdentity? Identity, long CreatedTicks, bool IsHtml);

/// <summary>Only sent targets and portable web assets below their directory are readable.</summary>
internal static class PreviewFiles
{
    private static readonly Dictionary<string, (string Mime, string Type)> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = ("text/html", "html"), [".htm"] = ("text/html", "html"),
        [".png"] = ("image/png", "image"), [".jpg"] = ("image/jpeg", "image"), [".jpeg"] = ("image/jpeg", "image"),
        [".webp"] = ("image/webp", "image"), [".gif"] = ("image/gif", "image"), [".bmp"] = ("image/bmp", "image"),
        [".avif"] = ("image/avif", "image"), [".svg"] = ("image/svg+xml", "image"), [".ico"] = ("image/x-icon", "image"),
        [".pdf"] = ("application/pdf", "pdf"), [".txt"] = ("text/plain", "text"), [".md"] = ("text/plain", "text"),
        [".markdown"] = ("text/plain", "text"), [".log"] = ("text/plain", "text"), [".csv"] = ("text/plain", "text"),
        [".json"] = ("text/plain", "text"), [".xml"] = ("text/plain", "text")
    };
    private static readonly Dictionary<string, string> Assets = new(StringComparer.OrdinalIgnoreCase)
    {
        [".css"] = "text/css", [".js"] = "text/javascript", [".mjs"] = "text/javascript",
        [".json"] = "application/json", [".xml"] = "application/xml", [".wasm"] = "application/wasm",
        [".woff"] = "font/woff", [".woff2"] = "font/woff2", [".ttf"] = "font/ttf", [".otf"] = "font/otf",
        [".mp3"] = "audio/mpeg", [".ogg"] = "audio/ogg", [".wav"] = "audio/wav", [".mp4"] = "video/mp4", [".webm"] = "video/webm"
    };

    public static string ResourceType(string target) => Types.TryGetValue(Path.GetExtension(target), out var value)
        ? value.Type : throw new NotSupportedException("此文件类型暂不支持浏览器预览。支持 HTML、图片、PDF、文本和网址。");

    public static FileGrant CreateGrant(ResourceItem item)
    {
        if (item.Type != "file") throw new NotSupportedException("文件夹暂不支持发送，请选择文件或网址。");
        var target = Path.GetFullPath(item.Target);
        ValidateComponents(target);
        if (!File.Exists(target)) throw new FileNotFoundException("资源已缺失或暂时无法访问。");
        var identity = new WindowsFileIdentityProvider().GetIdentity(target);
        if (OperatingSystem.IsWindows() && identity == null)
            throw new NotSupportedException("此文件无法取得可靠的文件身份。局域网预览暂仅支持本机 NTFS/ReFS 文件。");
        if (item.FileIdentity is { } expected && !SameIdentity(identity, expected))
            throw new FileNotFoundException("原路径的文件身份已变化，请重新检查资源。");
        var type = ResourceType(target);
        return new FileGrant(item.Id, target, Path.GetDirectoryName(target)!, identity,
            File.GetCreationTimeUtc(target).Ticks, type == "html");
    }

    public static (FileStream Stream, string Mime) Open(FileGrant grant, ResourceItem current, string relative)
    {
        if (current.Type != "file" || !Path.GetFullPath(current.Target).Equals(grant.Target, StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException("资源路径已变化，请在电脑上重新发送。");
        // Reject decoded separators/ADS/device paths and dot segments before combining.
        var segments = relative.Split('/');
        if (segments.Length == 0 || segments.Any(p => p.Length == 0 || p is "." or ".." ||
                p.IndexOfAny(['\\', ':', '\0']) >= 0 || p.EndsWith('.') || p.EndsWith(' ') ||
                p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || IsDeviceName(p)))
            throw new UnauthorizedAccessException();
        var candidate = Path.GetFullPath(Path.Combine(grant.Root, Path.Combine(segments)));
        if (!candidate.StartsWith(Path.TrimEndingDirectorySeparator(grant.Root) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException();
        var main = candidate.Equals(grant.Target, StringComparison.OrdinalIgnoreCase);
        if (!main && !grant.IsHtml) throw new UnauthorizedAccessException();
        var extension = Path.GetExtension(candidate);
        var mime = !main && Assets.TryGetValue(extension, out var assetMime) ? assetMime :
            Types.TryGetValue(extension, out var value) ? value.Mime : throw new UnauthorizedAccessException();
        if (mime == "text/plain") mime += "; charset=utf-8";

        // Pin the registered main file while validating/opening the response stream; the returned stream pins its own file.
        using var mainHandle = OpenChecked(grant.Target);
        VerifyMain(grant, current);
        var stream = OpenChecked(candidate);
        try
        {
            VerifyMain(grant, current);
            return (stream, mime);
        }
        catch { stream.Dispose(); throw; }
    }

    private static void VerifyMain(FileGrant grant, ResourceItem current)
    {
        var actual = new WindowsFileIdentityProvider().GetIdentity(grant.Target);
        if (grant.Identity != null && !SameIdentity(actual, grant.Identity) ||
            current.FileIdentity != null && !SameIdentity(actual, current.FileIdentity) ||
            grant.Identity == null && File.GetCreationTimeUtc(grant.Target).Ticks != grant.CreatedTicks)
            throw new FileNotFoundException("原文件已被替换，请在电脑上重新发送。");
    }

    private static bool SameIdentity(FileIdentity? actual, FileIdentity expected) => actual != null &&
        actual.VolumeId.Equals(expected.VolumeId, StringComparison.OrdinalIgnoreCase) &&
        actual.FileId.Equals(expected.FileId, StringComparison.OrdinalIgnoreCase);

    private static bool IsDeviceName(string segment)
    {
        var name = segment.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal)) &&
            (name[3] is >= '0' and <= '9' or '¹' or '²' or '³');
    }

    private static FileStream OpenChecked(string path)
    {
        ValidateComponents(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            ValidateComponents(path);
            if (OperatingSystem.IsWindows())
            {
                var buffer = new StringBuilder(32768);
                var length = GetFinalPathNameByHandleW(stream.SafeFileHandle, buffer, (uint)buffer.Capacity, 0);
                if (length == 0 || length >= buffer.Capacity) throw new UnauthorizedAccessException();
                var final = buffer.ToString();
                if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) final = @"\\" + final[8..];
                else if (final.StartsWith(@"\\?\", StringComparison.Ordinal)) final = final[4..];
                if (!Path.GetFullPath(final).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                    throw new UnauthorizedAccessException();
            }
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    private static void ValidateComponents(string path)
    {
        // Only drive-letter local files. UNC/device namespaces could contact another host and have weaker identity semantics.
        if (OperatingSystem.IsWindows() && (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'))
            throw new NotSupportedException("局域网预览仅支持本机磁盘文件。");
        for (var part = path; !string.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
            if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) throw new UnauthorizedAccessException();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);
}
