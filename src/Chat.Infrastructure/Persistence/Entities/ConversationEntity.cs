namespace Chat.Infrastructure.Persistence.Entities;

public sealed class ConversationEntity
{
    public Guid Id { get; set; }
    public string Type { get; set; } = string.Empty;
    public string? Name { get; set; }
    public DateTime CreatedAt { get; set; }
}
