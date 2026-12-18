using System.Text.Json;
using FuRIA.Shared.Models;
using FuRIA.Shared.Protocol;

namespace FuRIA.Server.State;

public sealed class PersistedServerData
{
    public string ServerName { get; set; } = "FuRIA";
    public List<ChannelInfo> Channels { get; set; } = [];
    public Dictionary<string, List<ChatMessage>> MessagesByChannel { get; set; } = new();
}

public sealed class ServerStateStore
{
    private readonly object _sync = new();
    private readonly string _dataFilePath;
    private readonly int _maxMessagesPerChannel;
    private readonly PersistedServerData _data;

    public ServerStateStore(string dataFilePath, string defaultServerName, int maxMessagesPerChannel = 250)
    {
        _dataFilePath = Path.GetFullPath(dataFilePath);
        _maxMessagesPerChannel = Math.Max(20, maxMessagesPerChannel);
        _data = LoadOrInitialize(defaultServerName);
    }

    public string ServerName
    {
        get { lock (_sync) return _data.ServerName; }
    }

    public ServerSnapshot CreateSnapshot(IReadOnlyList<MemberInfo> onlineMembers)
    {
        lock (_sync)
        {
            var snapshot = new ServerSnapshot
            {
                ServerName = _data.ServerName,
                Channels = _data.Channels.Select(CloneChannel).ToList(),
                Members = onlineMembers.Select(CloneMember).ToList(),
                MessagesByChannel = new Dictionary<string, List<ChatMessage>>()
            };

            foreach (var channel in _data.Channels)
            {
                if (_data.MessagesByChannel.TryGetValue(channel.Id, out var msgs))
                {
                    snapshot.MessagesByChannel[channel.Id] = msgs.ToList();
                }
                else
                {
                    snapshot.MessagesByChannel[channel.Id] = [];
                }
            }

            return snapshot;
        }
    }

    public ChannelInfo? GetChannel(string channelId)
    {
        lock (_sync)
        {
            var ch = _data.Channels.FirstOrDefault(c => c.Id == channelId);
            return ch is null ? null : CloneChannel(ch);
        }
    }

    public ChannelInfo CreateChannel(string name, string category, ChannelKind kind, string topic)
    {
        lock (_sync)
        {
            string cleanName = SanitizeChannelName(name, kind);
            string cleanCategory = string.IsNullOrWhiteSpace(category)
                ? (kind == ChannelKind.Voice ? "VOZ" : "TEXTO")
                : category.Trim().ToUpperInvariant();

            var channel = new ChannelInfo
            {
                Id = $"{(kind == ChannelKind.Voice ? "voice" : "text")}-{Guid.NewGuid().ToString("N")[..8]}",
                Name = cleanName,
                Category = cleanCategory,
                Kind = kind,
                Topic = topic.Trim(),
                BitrateKbps = 64
            };

            _data.Channels.Add(channel);
            if (kind == ChannelKind.Text && !_data.MessagesByChannel.ContainsKey(channel.Id))
            {
                _data.MessagesByChannel[channel.Id] = [];
            }

            SaveUnsafe();
            return CloneChannel(channel);
        }
    }

    public bool DeleteChannel(string channelId)
    {
        lock (_sync)
        {
            if (_data.Channels.Count <= 1)
                return false;

            int removed = _data.Channels.RemoveAll(c => c.Id == channelId);
            if (removed == 0)
                return false;

            _data.MessagesByChannel.Remove(channelId);
            SaveUnsafe();
            return true;
        }
    }

    public ChatMessage? AddMessage(
        string channelId,
        MemberInfo author,
        string content,
        string? replyToId,
        List<ChatAttachment>? attachments)
    {
        lock (_sync)
        {
            var channel = _data.Channels.FirstOrDefault(c => c.Id == channelId);
            if (channel is null)
                return null;

            if (!_data.MessagesByChannel.TryGetValue(channelId, out var list))
            {
                list = [];
                _data.MessagesByChannel[channelId] = list;
            }

            string? replyAuthor = null;
            string? replyPreview = null;
            if (!string.IsNullOrWhiteSpace(replyToId))
            {
                var target = list.FirstOrDefault(m => m.Id == replyToId);
                if (target is not null)
                {
                    replyAuthor = target.AuthorName;
                    replyPreview = target.Content.Length > 80
                        ? target.Content[..80] + "..."
                        : (string.IsNullOrWhiteSpace(target.Content) ? "[Anexo]" : target.Content);
                }
                else
                {
                    replyToId = null;
                }
            }

            var message = new ChatMessage
            {
                Id = Guid.NewGuid().ToString("N"),
                ChannelId = channelId,
                AuthorId = author.Id,
                AuthorName = string.IsNullOrWhiteSpace(author.DisplayName) ? author.Username : author.DisplayName,
                AuthorColor = author.AvatarColor,
                AuthorBadge = author.Subscription,
                Content = content.Trim(),
                TimestampUtc = DateTimeOffset.UtcNow,
                ReplyToId = replyToId,
                ReplyToAuthor = replyAuthor,
                ReplyToPreview = replyPreview,
                Attachments = attachments ?? [],
                Reactions = new Dictionary<string, List<string>>()
            };

            list.Add(message);
            if (list.Count > _maxMessagesPerChannel)
            {
                list.RemoveRange(0, list.Count - _maxMessagesPerChannel);
            }

            SaveUnsafe();
            return message;
        }
    }

    public bool DeleteMessage(string channelId, string messageId, string requesterId)
    {
        lock (_sync)
        {
            if (!_data.MessagesByChannel.TryGetValue(channelId, out var list))
                return false;

            var msg = list.FirstOrDefault(m => m.Id == messageId);
            if (msg is null || msg.AuthorId != requesterId)
                return false;

            list.Remove(msg);
            SaveUnsafe();
            return true;
        }
    }

    public Dictionary<string, List<string>>? ToggleReaction(string channelId, string messageId, string emoji, string userId)
    {
        lock (_sync)
        {
            if (!_data.MessagesByChannel.TryGetValue(channelId, out var list))
                return null;

            var msg = list.FirstOrDefault(m => m.Id == messageId);
            if (msg is null || string.IsNullOrWhiteSpace(emoji))
                return null;

            if (!msg.Reactions.TryGetValue(emoji, out var users))
            {
                users = [];
                msg.Reactions[emoji] = users;
            }

            if (users.Contains(userId))
            {
                users.Remove(userId);
                if (users.Count == 0)
                    msg.Reactions.Remove(emoji);
            }
            else
            {
                users.Add(userId);
            }

            SaveUnsafe();
            return msg.Reactions.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
        }
    }

    private PersistedServerData LoadOrInitialize(string defaultServerName)
    {
        try
        {
            if (File.Exists(_dataFilePath))
            {
                string json = File.ReadAllText(_dataFilePath);
                var loaded = JsonSerializer.Deserialize<PersistedServerData>(json, FuriaJson.Options);
                if (loaded is not null && loaded.Channels.Count > 0)
                {
                    loaded.ServerName = string.IsNullOrWhiteSpace(loaded.ServerName) ? defaultServerName : loaded.ServerName;
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to default state when state file is unreadable
        }

        var initial = CreateDefaultData(defaultServerName);
        Directory.CreateDirectory(Path.GetDirectoryName(_dataFilePath)!);
        File.WriteAllText(_dataFilePath, JsonSerializer.Serialize(initial, new JsonSerializerOptions(FuriaJson.Options) { WriteIndented = true }));
        return initial;
    }

    private static PersistedServerData CreateDefaultData(string serverName)
    {
        var channels = new List<ChannelInfo>
        {
            new() { Id = "geral", Name = "geral", Category = "TEXTO", Kind = ChannelKind.Text, Topic = "Chat principal da comunidade FuRIA" },
            new() { Id = "avisos", Name = "avisos", Category = "TEXTO", Kind = ChannelKind.Text, Topic = "Comunicados e novidades" },
            new() { Id = "clips-e-prints", Name = "clips-e-prints", Category = "TEXTO", Kind = ChannelKind.Text, Topic = "Compartilhe prints e momentos" },
            new() { Id = "lobby-principal", Name = "Lobby Principal", Category = "VOZ", Kind = ChannelKind.Voice, Topic = "Voz livre simultânea sem pausador", BitrateKbps = 64 },
            new() { Id = "squad-1", Name = "Squad 1", Category = "VOZ", Kind = ChannelKind.Voice, Topic = "Call para partidas", BitrateKbps = 64 },
            new() { Id = "squad-2", Name = "Squad 2", Category = "VOZ", Kind = ChannelKind.Voice, Topic = "Call secundária", BitrateKbps = 64 },
            new() { Id = "sala-de-stream", Name = "Sala de Stream", Category = "VOZ", Kind = ChannelKind.Voice, Topic = "Transmissão de tela ao vivo", BitrateKbps = 96 }
        };

        var welcomeMsg = new ChatMessage
        {
            Id = Guid.NewGuid().ToString("N"),
            ChannelId = "geral",
            AuthorId = "system",
            AuthorName = "Sistema FuRIA",
            AuthorColor = "#ED4245",
            AuthorBadge = "SISTEMA",
            Content = "Bem-vindo ao Discord FuRIA! Entre em um canal de voz para conversar simultaneamente (sem pausador de voz) ou transmitir sua tela.",
            TimestampUtc = DateTimeOffset.UtcNow
        };

        return new PersistedServerData
        {
            ServerName = serverName,
            Channels = channels,
            MessagesByChannel = new Dictionary<string, List<ChatMessage>>
            {
                ["geral"] = [welcomeMsg],
                ["avisos"] = [],
                ["clips-e-prints"] = []
            }
        };
    }

    private void SaveUnsafe()
    {
        try
        {
            string dir = Path.GetDirectoryName(_dataFilePath)!;
            Directory.CreateDirectory(dir);
            string tmp = _dataFilePath + ".tmp";
            string json = JsonSerializer.Serialize(_data, new JsonSerializerOptions(FuriaJson.Options) { WriteIndented = true });
            File.WriteAllText(tmp, json);
            File.Move(tmp, _dataFilePath, overwrite: true);
        }
        catch
        {
            // Keep server operational even if disk persistence fails temporarily
        }
    }

    private static string SanitizeChannelName(string name, ChannelKind kind)
    {
        string trimmed = name.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return kind == ChannelKind.Voice ? "Nova Call" : "novo-canal";

        if (kind == ChannelKind.Text)
        {
            return trimmed.ToLowerInvariant().Replace(' ', '-');
        }
        return trimmed;
    }

    private static ChannelInfo CloneChannel(ChannelInfo c) => new()
    {
        Id = c.Id,
        Name = c.Name,
        Category = c.Category,
        Kind = c.Kind,
        Topic = c.Topic,
        BitrateKbps = c.BitrateKbps,
        UserLimit = c.UserLimit
    };

    public static MemberInfo CloneMember(MemberInfo m) => new()
    {
        Id = m.Id,
        Username = m.Username,
        DisplayName = m.DisplayName,
        Subscription = m.Subscription,
        AvatarColor = m.AvatarColor,
        IsOnline = m.IsOnline,
        VoiceChannelId = m.VoiceChannelId,
        IsMuted = m.IsMuted,
        IsDeafened = m.IsDeafened,
        IsSpeaking = m.IsSpeaking,
        IsStreaming = m.IsStreaming,
        StreamTitle = m.StreamTitle,
        StreamFps = m.StreamFps,
        StreamWidth = m.StreamWidth,
        StreamHeight = m.StreamHeight,
        StreamWithAudio = m.StreamWithAudio
    };
}
