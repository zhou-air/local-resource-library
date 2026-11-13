using System.Security.Cryptography;
using System.Text.Json;

namespace LocalResourceLibrary.WinUI.Services;

/// <summary>Keeps pairing stable beside the selected library without changing resource metadata.</summary>
internal static class LanPreviewSettingsStore
{
    private sealed record Settings(string PairingToken);

    public static string LoadOrCreateToken(string databasePath, out bool persisted)
    {
        var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(databasePath))!, "lan-preview-settings.json");
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) is { } settings &&
                IsValidToken(settings.PairingToken))
            {
                persisted = true;
                return settings.PairingToken;
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException or NotSupportedException) { }

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var temporaryPath = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(new Settings(token), new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporaryPath, path, true);
            persisted = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            persisted = false;
        }
        return token;
    }

    private static bool IsValidToken(string? token) => token is { Length: 43 } &&
        token.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
