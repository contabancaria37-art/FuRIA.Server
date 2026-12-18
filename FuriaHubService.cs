using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using FuRIA.Server.State;
using FuRIA.Shared.Models;
using FuRIA.Shared.Protocol;

namespace FuRIA.Server.Relay;

public sealed class FuriaHubService
{
    private const int MaxInboundMessageBytes = 8 * 1024 * 1024; // 8 MB max frame (attachments/frames)
    private readonly ConcurrentDictionary<string, ClientSession> _sessions = new();
    private readonly ServerStateStore _store;
    private readonly string _joinToken;
    private readonly ILogger<FuriaHubService> _logger;

    public FuriaHubService(ServerStateStore store, IConfiguration configuration, ILogger<FuriaHubService> logger)
    {
        _store = store;
        _joinToken = configuration.GetValue<string>("FuriaServer:JoinToken") ?? string.Empty;
        _logger = logger;
    }

    public int OnlineCount => _sessions.Count;
    public string ServerName => _store.ServerName;

    public async Task HandleConnectionAsync(WebSocket socket, CancellationToken serverCt)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        ClientSession? session = null;
        Task? sendLoopTask = null;

        try
        {
            var firstFrame = await ReceiveFullMessageAsync(socket, cts.Token);
            if (firstFrame is null || firstFrame.Value.MessageType != WebSocketMessageType.Text)
            {
                await SafeCloseAsync(socket, WebSocketCloseStatus.PolicyViolation, "Handshake inválido");
                return;
            }

            string helloJson = Encoding.UTF8.GetString(firstFrame.Value.Data);
            var envelope = System.Text.Json.JsonSerializer.Deserialize<WsEnvelope>(helloJson, FuriaJson.Options);
            if (envelope is null || envelope.Type != WsMessageTypes.ClientHello)
            {
                await SafeCloseAsync(socket, WebSocketCloseStatus.PolicyViolation, "client_hello esperado");
                return;
            }

            var hello = FuriaJson.Unwrap<ClientHelloPayload>(envelope.Payload);
            if (hello is null || string.IsNullOrWhiteSpace(hello.Username))
            {
                await SafeCloseAsync(socket, WebSocketCloseStatus.PolicyViolation, "Usuário obrigatório");
                return;
            }

            if (!string.IsNullOrWhiteSpace(_joinToken) && !string.Equals(hello.JoinToken, _joinToken, StringComparison.Ordinal))
            {
                string err = FuriaJson.Wrap(WsMessageTypes.ServerError, new ServerErrorPayload
                {
                    Code = "invalid_join_token",
                    Message = "Token do servidor inválido."
                });
                await socket.SendAsync(Encoding.UTF8.GetBytes(err), WebSocketMessageType.Text, true, cts.Token);
                await SafeCloseAsync(socket, WebSocketCloseStatus.PolicyViolation, "Token inválido");
                return;
            }

            string memberId = Guid.NewGuid().ToString("N")[..12];
            var member = new MemberInfo
            {
                Id = memberId,
                Username = hello.Username.Trim(),
                DisplayName = string.IsNullOrWhiteSpace(hello.DisplayName) ? hello.Username.Trim() : hello.DisplayName.Trim(),
                Subscription = string.IsNullOrWhiteSpace(hello.Subscription) ? "Membro" : hello.Subscription.Trim(),
                AvatarColor = string.IsNullOrWhiteSpace(hello.AvatarColor) ? "#5865F2" : hello.AvatarColor.Trim(),
                IsOnline = true
            };

            session = new ClientSession(memberId, socket, member);
            _sessions[memberId] = session;
            sendLoopTask = session.RunSendLoopAsync(cts.Token);

            _logger.LogInformation("Membro conectado: {Username} ({Id})", member.Username, member.Id);

            var onlineList = _sessions.Values.Select(s => ServerStateStore.CloneMember(s.Member)).ToList();
            var welcome = FuriaJson.Wrap(WsMessageTypes.ServerWelcome, new ServerWelcomePayload
            {
                SelfId = memberId,
                Snapshot = _store.CreateSnapshot(onlineList)
            });
            session.EnqueueText(welcome);

            BroadcastText(FuriaJson.Wrap(WsMessageTypes.MemberUpsert, new MemberUpsertPayload
            {
                Member = ServerStateStore.CloneMember(member)
            }), excludeId: memberId);

            while (!cts.Token.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                var frame = await ReceiveFullMessageAsync(socket, cts.Token);
                if (frame is null)
                    break;

                if (frame.Value.MessageType == WebSocketMessageType.Text)
                {
                    await HandleTextMessageAsync(session, Encoding.UTF8.GetString(frame.Value.Data));
                }
                else if (frame.Value.MessageType == WebSocketMessageType.Binary)
                {
                    HandleBinaryPacket(session, frame.Value.Data);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Erro na sessão WebSocket");
        }
        finally
        {
            cts.Cancel();

            if (session is not null)
            {
                _sessions.TryRemove(session.Id, out _);
                session.CompleteQueues();

                if (session.Member.IsStreaming)
                {
                    BroadcastText(FuriaJson.Wrap(WsMessageTypes.StreamStateUpdated, new StreamStateUpdatedPayload
                    {
                        MemberId = session.Id,
                        VoiceChannelId = session.Member.VoiceChannelId,
                        IsStreaming = false
                    }), excludeId: session.Id);
                }

                BroadcastText(FuriaJson.Wrap(WsMessageTypes.MemberRemoved, new MemberRemovedPayload
                {
                    MemberId = session.Id
                }), excludeId: session.Id);

                _logger.LogInformation("Membro desconectado: {Username} ({Id})", session.Member.Username, session.Id);
            }

            if (sendLoopTask is not null)
            {
                try { await sendLoopTask; } catch { }
            }

            await SafeCloseAsync(socket, WebSocketCloseStatus.NormalClosure, "Encerrado");
        }
    }

    private Task HandleTextMessageAsync(ClientSession session, string json)
    {
        WsEnvelope? envelope;
        try
        {
            envelope = System.Text.Json.JsonSerializer.Deserialize<WsEnvelope>(json, FuriaJson.Options);
        }
        catch
        {
            return Task.CompletedTask;
        }

        if (envelope is null)
            return Task.CompletedTask;

        switch (envelope.Type)
        {
            case WsMessageTypes.Ping:
            {
                var ping = FuriaJson.Unwrap<PingPayload>(envelope.Payload);
                session.EnqueueText(FuriaJson.Wrap(WsMessageTypes.Pong, new PongPayload
                {
                    ClientTimestampMs = ping?.ClientTimestampMs ?? 0,
                    ServerTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                }));
                break;
            }

            case WsMessageTypes.SendChat:
            {
                var req = FuriaJson.Unwrap<SendChatPayload>(envelope.Payload);
                if (req is null) break;
                if (string.IsNullOrWhiteSpace(req.Content) && (req.Attachments is null || req.Attachments.Count == 0))
                    break;

                var created = _store.AddMessage(req.ChannelId, session.Member, req.Content ?? string.Empty, req.ReplyToId, req.Attachments);
                if (created is not null)
                {
                    BroadcastText(FuriaJson.Wrap(WsMessageTypes.ChatCreated, new ChatCreatedPayload { Message = created }));
                }
                break;
            }

            case WsMessageTypes.DeleteChat:
            {
                var req = FuriaJson.Unwrap<DeleteChatPayload>(envelope.Payload);
                if (req is null) break;
                if (_store.DeleteMessage(req.ChannelId, req.MessageId, session.Id))
                {
                    BroadcastText(FuriaJson.Wrap(WsMessageTypes.ChatDeleted, new ChatDeletedPayload
                    {
                        ChannelId = req.ChannelId,
                        MessageId = req.MessageId
                    }));
                }
                break;
            }

            case WsMessageTypes.ToggleReaction:
            {
                var req = FuriaJson.Unwrap<ToggleReactionPayload>(envelope.Payload);
                if (req is null) break;
                var updated = _store.ToggleReaction(req.ChannelId, req.MessageId, req.Emoji, session.Id);
                if (updated is not null)
                {
                    BroadcastText(FuriaJson.Wrap(WsMessageTypes.ReactionUpdated, new ReactionUpdatedPayload
                    {
                        ChannelId = req.ChannelId,
                        MessageId = req.MessageId,
                        Reactions = updated
                    }));
                }
                break;
            }

            case WsMessageTypes.CreateChannel:
            {
                var req = FuriaJson.Unwrap<CreateChannelPayload>(envelope.Payload);
                if (req is null || string.IsNullOrWhiteSpace(req.Name)) break;
                var channel = _store.CreateChannel(req.Name, req.Category, req.Kind, req.Topic);
                BroadcastText(FuriaJson.Wrap(WsMessageTypes.ChannelCreated, new ChannelCreatedPayload { Channel = channel }));
                break;
            }

            case WsMessageTypes.DeleteChannel:
            {
                var req = FuriaJson.Unwrap<DeleteChannelPayload>(envelope.Payload);
                if (req is null) break;
                if (_store.DeleteChannel(req.ChannelId))
                {
                    foreach (var s in _sessions.Values)
                    {
                        if (s.Member.VoiceChannelId == req.ChannelId)
                        {
                            LeaveVoiceInternal(s);
                        }
                    }

                    BroadcastText(FuriaJson.Wrap(WsMessageTypes.ChannelDeleted, new ChannelDeletedPayload
                    {
                        ChannelId = req.ChannelId
                    }));
                }
                break;
            }

            case WsMessageTypes.JoinVoice:
            {
                var req = FuriaJson.Unwrap<JoinVoicePayload>(envelope.Payload);
                if (req is null) break;

                var channel = _store.GetChannel(req.ChannelId);
                if (channel is null || channel.Kind != ChannelKind.Voice)
                    break;

                if (session.Member.VoiceChannelId != req.ChannelId && session.Member.IsStreaming)
                {
                    StopStreamInternal(session);
                }

                session.Member.VoiceChannelId = req.ChannelId;
                session.Member.IsSpeaking = false;

                BroadcastVoiceState(session);
                break;
            }

            case WsMessageTypes.LeaveVoice:
            {
                LeaveVoiceInternal(session);
                break;
            }

            case WsMessageTypes.VoiceState:
            {
                var req = FuriaJson.Unwrap<VoiceStatePayload>(envelope.Payload);
                if (req is null) break;
                session.Member.IsMuted = req.IsMuted;
                session.Member.IsDeafened = req.IsDeafened;
                session.Member.IsSpeaking = !req.IsMuted && req.IsSpeaking;
                BroadcastVoiceState(session);
                break;
            }

            case WsMessageTypes.StartStream:
            {
                var req = FuriaJson.Unwrap<StartStreamPayload>(envelope.Payload);
                if (req is null || string.IsNullOrEmpty(session.Member.VoiceChannelId))
                    break;

                session.Member.IsStreaming = true;
                session.Member.StreamTitle = string.IsNullOrWhiteSpace(req.Title) ? "Transmissão ao Vivo" : req.Title.Trim();
                session.Member.StreamFps = Math.Clamp(req.Fps, 5, 60);
                session.Member.StreamWidth = Math.Clamp(req.Width, 320, 3840);
                session.Member.StreamHeight = Math.Clamp(req.Height, 240, 2160);
                session.Member.StreamWithAudio = req.WithAudio;

                BroadcastStreamState(session);
                break;
            }

            case WsMessageTypes.StopStream:
            {
                StopStreamInternal(session);
                break;
            }

            case WsMessageTypes.WatchStream:
            {
                var req = FuriaJson.Unwrap<WatchStreamPayload>(envelope.Payload);
                if (req is null || string.IsNullOrWhiteSpace(req.SharerId))
                    break;

                lock (session.WatchSync)
                {
                    if (req.Watching)
                        session.WatchedSharers.Add(req.SharerId);
                    else
                        session.WatchedSharers.Remove(req.SharerId);
                }
                break;
            }
        }

        return Task.CompletedTask;
    }

    private void HandleBinaryPacket(ClientSession sender, byte[] rawBytes)
    {
        if (!BinaryPacketCodec.TryDecode(rawBytes, out var header, out var payload))
            return;

        string? voiceChannelId = sender.Member.VoiceChannelId;
        if (string.IsNullOrEmpty(voiceChannelId))
            return;

        // Voice packet: relay concurrently to all non-deafened participants in the same voice room.
        // There is intentionally NO speaker lock, NO turn-taking, and NO voice pausing so everyone can speak over each other.
        if (header.Type == BinaryPacketType.VoiceAudio)
        {
            if (sender.Member.IsMuted)
                return;

            byte[] stamped = BinaryPacketCodec.RewriteEnvelope(header, sender.Id, voiceChannelId, payload);
            foreach (var target in _sessions.Values)
            {
                if (target.Id == sender.Id)
                    continue;
                if (target.Member.VoiceChannelId != voiceChannelId || target.Member.IsDeafened)
                    continue;

                target.EnqueueAudio(stamped);
            }
            return;
        }

        // Screen share video / stream system audio: relay to subscribed watchers
        if (!sender.Member.IsStreaming)
            return;

        byte[] stampedStream = BinaryPacketCodec.RewriteEnvelope(header, sender.Id, voiceChannelId, payload);
        foreach (var target in _sessions.Values)
        {
            if (target.Id == sender.Id)
                continue;

            bool watching;
            lock (target.WatchSync)
            {
                watching = target.WatchedSharers.Contains(sender.Id);
            }
            if (!watching)
                continue;

            if (header.Type == BinaryPacketType.ScreenFrame)
            {
                target.EnqueueVideo(stampedStream);
            }
            else if (header.Type == BinaryPacketType.StreamAudio && !target.Member.IsDeafened)
            {
                target.EnqueueAudio(stampedStream);
            }
        }
    }

    private void LeaveVoiceInternal(ClientSession session)
    {
        if (session.Member.IsStreaming)
        {
            StopStreamInternal(session);
        }

        session.Member.VoiceChannelId = null;
        session.Member.IsSpeaking = false;
        BroadcastVoiceState(session);
    }

    private void StopStreamInternal(ClientSession session)
    {
        if (!session.Member.IsStreaming)
            return;

        session.Member.IsStreaming = false;
        session.Member.StreamTitle = null;
        BroadcastStreamState(session);

        foreach (var other in _sessions.Values)
        {
            lock (other.WatchSync)
            {
                other.WatchedSharers.Remove(session.Id);
            }
        }
    }

    private void BroadcastVoiceState(ClientSession session)
    {
        BroadcastText(FuriaJson.Wrap(WsMessageTypes.VoiceStateUpdated, new VoiceStateUpdatedPayload
        {
            MemberId = session.Id,
            VoiceChannelId = session.Member.VoiceChannelId,
            IsMuted = session.Member.IsMuted,
            IsDeafened = session.Member.IsDeafened,
            IsSpeaking = session.Member.IsSpeaking
        }));
    }

    private void BroadcastStreamState(ClientSession session)
    {
        BroadcastText(FuriaJson.Wrap(WsMessageTypes.StreamStateUpdated, new StreamStateUpdatedPayload
        {
            MemberId = session.Id,
            VoiceChannelId = session.Member.VoiceChannelId,
            IsStreaming = session.Member.IsStreaming,
            Title = session.Member.StreamTitle,
            Fps = session.Member.StreamFps,
            Width = session.Member.StreamWidth,
            Height = session.Member.StreamHeight,
            WithAudio = session.Member.StreamWithAudio
        }));
    }

    private void BroadcastText(string json, string? excludeId = null)
    {
        foreach (var target in _sessions.Values)
        {
            if (excludeId is not null && target.Id == excludeId)
                continue;
            target.EnqueueText(json);
        }
    }

    private static async Task<(WebSocketMessageType MessageType, byte[] Data)?> ReceiveFullMessageAsync(
        WebSocket socket,
        CancellationToken ct)
    {
        byte[] buffer = new byte[64 * 1024];
        using var ms = new MemoryStream();

        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;

            if (ms.Length + result.Count > MaxInboundMessageBytes)
                throw new InvalidOperationException("Mensagem excedeu o limite máximo permitido.");

            if (result.Count > 0)
                ms.Write(buffer, 0, result.Count);

            if (result.EndOfMessage)
                return (result.MessageType, ms.ToArray());
        }
    }

    private static async Task SafeCloseAsync(WebSocket socket, WebSocketCloseStatus status, string description)
    {
        try
        {
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await socket.CloseAsync(status, description, closeCts.Token);
            }
        }
        catch
        {
        }
    }
}
