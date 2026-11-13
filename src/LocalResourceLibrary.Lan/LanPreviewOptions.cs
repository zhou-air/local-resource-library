namespace LocalResourceLibrary.Lan;

public sealed class LanPreviewOptions
{
    public int ReceiverPort { get; init; } = 47842;
    public int PreviewPort { get; init; } = 47843;
    public string? PairingToken { get; init; }
}

public sealed record ReceivedResource(string Id, string ItemId, string Name, string Type, string Url, DateTimeOffset SentAt);
public sealed record SendResult(ReceivedResource Entry, bool HasReceiver);
