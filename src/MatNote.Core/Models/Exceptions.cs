namespace MatNote.Core.Models;

public enum ExportFormat
{
    Markdown,
    Html,
    PlainText,
}

/// <summary>A rule of the business layer was not met; <see cref="Field"/> names the setting or input it is about (the UI shows the message there).</summary>
public sealed class BusinessException(string message, string? field = null) : Exception(message)
{
    public string? Field { get; } = field;
}
