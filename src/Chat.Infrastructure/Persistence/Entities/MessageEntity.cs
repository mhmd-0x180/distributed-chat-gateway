namespace Chat.Infrastructure.Persistence.Entities;

public sealed class MessageEntity
{
    public Guid ConversationId { get; set; }
    public long Seq { get; set; }
    public Guid Id { get; set; }
    public Guid SenderId { get; set; }
    public Guid ClientMsgId { get; set; }
    public string Body { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}
