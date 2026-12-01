namespace Chat.Contracts;

/// <summary>
/// Hub method names invoked by clients on the server.
/// Kept as constants so server, load generator, and tests never drift.
/// </summary>
public static class HubMethods
{
    public const string SendDirect = "SendDirect";
    public const string SendToChannel = "SendToChannel";
    public const string JoinChannel = "JoinChannel";
    public const string Resync = "Resync";
    public const string DeliveryAck = "DeliveryAck";
}

/// <summary>
/// Hub event names pushed from the server to clients.
/// </summary>
public static class HubEvents
{
    public const string Message = "message";
    public const string Messages = "messages";
    public const string Delivered = "delivered";
}

public static class ConversationTypes
{
    public const string Direct = "dm";
    public const string Channel = "channel";
}

public enum MemberRole
{
    Member = 0,
    Poster = 1,
    Listener = 2
}