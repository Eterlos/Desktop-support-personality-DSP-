namespace dcp_project.Data.Components;

public sealed class Track
{
    public int Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Artist { get; init; }
    public string FilePath { get; init; } = string.Empty;
    public string OriginalFileName {  get; init; } = string.Empty;
    public long FileSizeBytes { get; init; } //в байтах, должен быть больше 0 байтов
    public TimeSpan Duration { get; init; } //должна быть положительной
    public string Hash { get; init; } = string.Empty; //будет использоваться SHA-256
    public DateTime AddedAtUTC { get; init; }
}