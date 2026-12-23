namespace AllInOne.Domain;

public class ChatAttachment
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string StoredName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/octet-stream";
    public string Kind { get; set; } = "file";
    public long Size { get; set; }
    public DateTime CreatedAt { get; set; }

    public ChatMessage? Message { get; set; }
}
