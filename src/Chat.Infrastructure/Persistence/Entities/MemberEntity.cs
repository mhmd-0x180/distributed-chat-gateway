namespace Chat.Infrastructure.Persistence.Entities;

public sealed class MemberEntity
{
    public Guid ConversationId { get; set; }
    public Guid UserId { get; set; }
    public string Role { get; set; } = string.Empty;
}
