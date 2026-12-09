namespace Dsp.Chatbot;

/// <summary>Immutable request snapshot. UI labels are distinct from the model input.</summary>
public sealed record ChatRequest(string Text, string? AttachedText = null,
    IReadOnlyList<string>? Images = null, bool AllowHistoricalImages = true, string? DisplayText = null)
{
    public const string AttachmentMarker = "\n\n--- ВЛОЖЕННЫЕ ФАЙЛЫ (снимок содержимого) ---\n";
    public string StoredText => Text + (AttachedText is null ? "" : AttachmentMarker + AttachedText);
}
