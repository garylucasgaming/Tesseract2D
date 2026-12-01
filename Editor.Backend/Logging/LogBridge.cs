using System.Text.Json;
using Editor.Backend.Events;
using Engine.Core.Utilities;

namespace Editor.Backend.Logging;

public sealed class LogBridge : IDisposable
{
    private const int DefaultCapacity = 500;

    private readonly EventBus _eventBus;
    private readonly int _capacity;
    private readonly List<EditorEvent> _buffer = new();
    private readonly object _bufferLock = new();
    private readonly Action<LogEntry> _onLogEntry;

    public LogBridge(EventBus eventBus, int capacity = DefaultCapacity)
    {
        if (capacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Capacity must be a non-negative number of buffered events.");
        }

        _eventBus = eventBus;
        _capacity = capacity;
        _onLogEntry = Publish;
        Log.OnLogEntry += _onLogEntry;
    }

    public IDisposable Subscribe(Action<EditorEvent> handler, bool replayBuffered = false)
    {
        if (replayBuffered)
        {
            lock (_bufferLock)
            {
                foreach (var buffered in _buffer.ToList())
                {
                    handler(buffered);
                }
            }
        }

        return _eventBus.Subscribe(handler);
    }

    public IReadOnlyList<EditorEvent> Snapshot()
    {
        lock (_bufferLock)
        {
            return new List<EditorEvent>(_buffer);
        }
    }

    public void Dispose()
    {
        Log.OnLogEntry -= _onLogEntry;
    }

    private void Publish(LogEntry entry)
    {
        var logEntryReceived = new EditorEvent(EditorEventTypes.LogEntryReceived, Serialize(entry), entry.Source);
        lock (_bufferLock)
        {
            _buffer.Add(logEntryReceived);
            while (_buffer.Count > _capacity)
            {
                _buffer.RemoveAt(0);
            }
        }

        _eventBus.Publish(logEntryReceived);
    }

    private static JsonElement Serialize(LogEntry entry)
    {
        var payload = new Dictionary<string, object?>
        {
            ["timestamp"] = entry.Timestamp,
            ["severity"] = entry.Severity.ToString(),
            ["source"] = entry.Source,
            ["category"] = entry.Category,
            ["message"] = entry.Message,
            ["data"] = entry.Data,
        };
        return JsonSerializer.SerializeToElement(payload);
    }
}
