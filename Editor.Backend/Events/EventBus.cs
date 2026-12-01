namespace Editor.Backend.Events;

public sealed class EventBus
{
    private readonly List<Action<EditorEvent>> _handlers = new();

    public IDisposable Subscribe(Action<EditorEvent> handler)
    {
        _handlers.Add(handler);
        return new HandlerSubscription(_handlers, handler);
    }

    public void Publish(EditorEvent editorEvent)
    {
        foreach (var handler in _handlers.ToList())
        {
            handler(editorEvent);
        }
    }

    private sealed class HandlerSubscription(List<Action<EditorEvent>> handlers, Action<EditorEvent> handler) : IDisposable
    {
        private readonly Action _unsubscribe = () => handlers.Remove(handler);

        public void Dispose() => _unsubscribe();
    }
}
