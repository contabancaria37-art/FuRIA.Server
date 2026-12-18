using System.Text.Json;
using FuRIA.Shared.Models;

namespace FuRIA.Shared.Protocol;

public static class FuriaJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static string Wrap<T>(string type, T payload)
    {
        var element = JsonSerializer.SerializeToElement(payload, Options);
        return JsonSerializer.Serialize(new WsEnvelope { Type = type, Payload = element }, Options);
    }

    public static T? Unwrap<T>(JsonElement element)
        => element.Deserialize<T>(Options);
}

public sealed class WsEnvelope
{
    public string Type { get; set; } = string.Empty;
    public JsonElement Payload { get; set; }
}

public static class WsMessageTypes
{
    // Client -> Server
    public const string ClientHello = "client_hello";
    public const string SendChat = "send_chat";
    public const string DeleteChat = "delete_chat";
    public const string ToggleReaction = "toggle_reaction";
    public const string CreateChannel = "create_channel";
    public const string DeleteChannel = "delete_channel";
    public const string JoinVoice = "join_voice";
    public const string LeaveVoice = "leave_voice";
    public const string VoiceState = "voice_state";
    public const string StartStream = "start_stream";
    public const string StopStream = "stop_stream";
    public const string WatchStream = "watch_stream";
    public const string Ping = "ping";

    // Server -> Client
    public const string ServerWelcome = "server_welcome";
    public const string MemberUpsert = "member_upsert";
    public const string MemberRemoved = "member_removed";
    public const string ChatCreated = "chat_created";
    public const string ChatDeleted = "chat_deleted";
    public const string ReactionUpdated = "reaction_updated";
    public const string ChannelCreated = "channel_created";
    public const string ChannelDeleted = "channel_deleted";
    public const string VoiceStateUpdated = "voice_state_updated";
    public const string StreamStateUpdated = "stream_state_updated";
    public const string Pong = "pong";
    public const string ServerError = "server_error";
}

// Client -> Server Payloads
public sealed class ClientHelloPayload
{
    public string Username { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Subscription { get; set; } = "Membro";
    public string AvatarColor { get; set; } = "#5865F2";
    public string? KeyAuthSessionId { get; set; }
    public string? JoinToken { get; set; }
}

public sealed class SendChatPayload
{
    public string ChannelId { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string? ReplyToId { get; set; }
    public List<ChatAttachment> Attachments { get; set; } = [];
}

public sealed class DeleteChatPayload
{
    public string ChannelId { get; set; } = string.Empty;
    public string MessageId { get; set; } = string.Empty;
}

public sealed class ToggleReactionPayload
{
    public string ChannelId { get; set; } = string.Empty;
    public string MessageId { get; set; } = string.Empty;
    public string Emoji { get; set; } = string.Empty;
}

public sealed class CreateChannelPayload
{
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = "TEXTO";
    public ChannelKind Kind { get; set; } = ChannelKind.Text;
    public string Topic { get; set; } = string.Empty;
}

public sealed class DeleteChannelPayload
{
    public string ChannelId { get; set; } = string.Empty;
}

public sealed class JoinVoicePayload
{
    public string ChannelId { get; set; } = string.Empty;
}

public sealed class VoiceStatePayload
{
    public bool IsMuted { get; set; }
    public bool IsDeafened { get; set; }
    public bool IsSpeaking { get; set; }
}

public sealed class StartStreamPayload
{
    public string ChannelId { get; set; } = string.Empty;
    public string Title { get; set; } = "Transmissão ao Vivo";
    public int Fps { get; set; } = 30;
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public bool WithAudio { get; set; } = true;
}

public sealed class WatchStreamPayload
{
    public string SharerId { get; set; } = string.Empty;
    public bool Watching { get; set; }
}

public sealed class PingPayload
{
    public long ClientTimestampMs { get; set; }
}

// Server -> Client Payloads
public sealed class ServerWelcomePayload
{
    public string SelfId { get; set; } = string.Empty;
    public ServerSnapshot Snapshot { get; set; } = new();
}

public sealed class MemberUpsertPayload
{
    public MemberInfo Member { get; set; } = new();
}

public sealed class MemberRemovedPayload
{
    public string MemberId { get; set; } = string.Empty;
}

public sealed class ChatCreatedPayload
{
    public ChatMessage Message { get; set; } = new();
}

public sealed class ChatDeletedPayload
{
    public string ChannelId { get; set; } = string.Empty;
    public string MessageId { get; set; } = string.Empty;
}

public sealed class ReactionUpdatedPayload
{
    public string ChannelId { get; set; } = string.Empty;
    public string MessageId { get; set; } = string.Empty;
    public Dictionary<string, List<string>> Reactions { get; set; } = new();
}

public sealed class ChannelCreatedPayload
{
    public ChannelInfo Channel { get; set; } = new();
}

public sealed class ChannelDeletedPayload
{
    public string ChannelId { get; set; } = string.Empty;
}

public sealed class VoiceStateUpdatedPayload
{
    public string MemberId { get; set; } = string.Empty;
    public string? VoiceChannelId { get; set; }
    public bool IsMuted { get; set; }
    public bool IsDeafened { get; set; }
    public bool IsSpeaking { get; set; }
}

public sealed class StreamStateUpdatedPayload
{
    public string MemberId { get; set; } = string.Empty;
    public string? VoiceChannelId { get; set; }
    public bool IsStreaming { get; set; }
    public string? Title { get; set; }
    public int Fps { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool WithAudio { get; set; }
}

public sealed class PongPayload
{
    public long ClientTimestampMs { get; set; }
    public long ServerTimestampMs { get; set; }
}

public sealed class ServerErrorPayload
{
    public string Code { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}
