using System.Text.Json.Serialization;

namespace FuRIA.Shared.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ChannelKind
{
    Text,
    Voice
}

public sealed class ChannelInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = "TEXTO";
    public ChannelKind Kind { get; set; } = ChannelKind.Text;
    public string Topic { get; set; } = string.Empty;
    public int BitrateKbps { get; set; } = 64;
    public int UserLimit { get; set; } = 0;
}

public sealed class MemberInfo
{
    public string Id { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Subscription { get; set; } = "Membro";
    public string AvatarColor { get; set; } = "#5865F2";
    public bool IsOnline { get; set; } = true;
    public string? VoiceChannelId { get; set; }
    public bool IsMuted { get; set; }
    public bool IsDeafened { get; set; }
    public bool IsSpeaking { get; set; }
    public bool IsStreaming { get; set; }
    public string? StreamTitle { get; set; }
    public int StreamFps { get; set; }
    public int StreamWidth { get; set; }
    public int StreamHeight { get; set; }
    public bool StreamWithAudio { get; set; }
}

public sealed class ChatAttachment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FileName { get; set; } = string.Empty;
    public string MimeType { get; set; } = "application/octet-stream";
    public string DataUrl { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
}

public sealed class ChatMessage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ChannelId { get; set; } = string.Empty;
    public string AuthorId { get; set; } = string.Empty;
    public string AuthorName { get; set; } = string.Empty;
    public string AuthorColor { get; set; } = "#5865F2";
    public string AuthorBadge { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? ReplyToId { get; set; }
    public string? ReplyToAuthor { get; set; }
    public string? ReplyToPreview { get; set; }
    public List<ChatAttachment> Attachments { get; set; } = [];
    public Dictionary<string, List<string>> Reactions { get; set; } = new();
}

public sealed class ServerSnapshot
{
    public string ServerName { get; set; } = "FuRIA";
    public List<ChannelInfo> Channels { get; set; } = [];
    public List<MemberInfo> Members { get; set; } = [];
    public Dictionary<string, List<ChatMessage>> MessagesByChannel { get; set; } = new();
}
