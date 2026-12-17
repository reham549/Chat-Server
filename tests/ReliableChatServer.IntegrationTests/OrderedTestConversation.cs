using System.Threading.Channels;
using ReliableChatServer.DTOs.Messages;

namespace ReliableChatServer.IntegrationTests;

// Test reference for the planned P5 client rules; no production reconnect client is introduced here.
internal sealed class OrderedTestConversation
{
    private readonly object _gate = new();
    private readonly SortedDictionary<long, MessageDto> _buffer = new();
    private readonly List<MessageDto> _messages = [];
    private readonly Channel<bool> _applied = Channel.CreateUnbounded<bool>();
    private long _lastSequence;
    private int _arrivals;

    public IReadOnlyList<MessageDto> Messages { get { lock (_gate) return _messages.ToArray(); } }
    public int Arrivals { get { lock (_gate) return _arrivals; } }

    public void Receive(MessageDto message)
    {
        lock (_gate)
        {
            _arrivals++;
            if (message.SequenceNumber <= _lastSequence)
                return;
            _buffer.TryAdd(message.SequenceNumber, message);
            while (_buffer.Remove(_lastSequence + 1, out var next))
            {
                _messages.Add(next);
                _lastSequence++;
                _applied.Writer.TryWrite(true);
            }
        }
    }

    public async Task WaitForCountAsync(int count)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (Messages.Count < count)
            await _applied.Reader.ReadAsync(deadline.Token);
    }
}
