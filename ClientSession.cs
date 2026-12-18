using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using FuRIA.Shared.Models;

namespace FuRIA.Server.Relay;

public readonly record struct OutboundFrame(WebSocketMessageType MessageType, byte[] Data);

public sealed class ClientSession
{
    private readonly Channel<OutboundFrame> _priorityQueue;
    private readonly Channel<OutboundFrame> _videoQueue;
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private int _wakeSignaled;

    public string Id { get; }
    public WebSocket Socket { get; }
    public MemberInfo Member { get; }
    public object WatchSync { get; } = new();
    public HashSet<string> WatchedSharers { get; } = [];

    public ClientSession(string id, WebSocket socket, MemberInfo member)
    {
        Id = id;
        Socket = socket;
        Member = member;

        _priorityQueue = Channel.CreateBounded<OutboundFrame>(new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        _videoQueue = Channel.CreateBounded<OutboundFrame>(new BoundedChannelOptions(4)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
    }

    public void EnqueueText(string json)
    {
        if (Socket.State != WebSocketState.Open)
            return;

        if (_priorityQueue.Writer.TryWrite(new OutboundFrame(WebSocketMessageType.Text, Encoding.UTF8.GetBytes(json))))
            Pulse();
    }

    public void EnqueueAudio(byte[] binaryPacket)
    {
        if (Socket.State != WebSocketState.Open)
            return;

        if (_priorityQueue.Writer.TryWrite(new OutboundFrame(WebSocketMessageType.Binary, binaryPacket)))
            Pulse();
    }

    public void EnqueueVideo(byte[] binaryPacket)
    {
        if (Socket.State != WebSocketState.Open)
            return;

        if (_videoQueue.Writer.TryWrite(new OutboundFrame(WebSocketMessageType.Binary, binaryPacket)))
            Pulse();
    }

    private void Pulse()
    {
        if (Interlocked.Exchange(ref _wakeSignaled, 1) == 0)
        {
            try
            {
                _wakeSignal.Release();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }

    public async Task RunSendLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && Socket.State == WebSocketState.Open)
            {
                // Drain all pending priority packets (voice & control) before any video packet
                while (_priorityQueue.Reader.TryRead(out var priorityFrame))
                {
                    await Socket.SendAsync(priorityFrame.Data, priorityFrame.MessageType, true, ct);
                }

                if (_videoQueue.Reader.TryRead(out var videoFrame))
                {
                    await Socket.SendAsync(videoFrame.Data, videoFrame.MessageType, true, ct);
                    continue;
                }

                Interlocked.Exchange(ref _wakeSignaled, 0);

                // Double-check after clearing flag to avoid missed wakeups
                if (_priorityQueue.Reader.TryPeek(out _) || _videoQueue.Reader.TryPeek(out _))
                    continue;

                await _wakeSignal.WaitAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void CompleteQueues()
    {
        _priorityQueue.Writer.TryComplete();
        _videoQueue.Writer.TryComplete();
        Pulse();
        _wakeSignal.Dispose();
    }
}
