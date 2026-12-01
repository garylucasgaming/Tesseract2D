using System.Text.Json;
using Editor.Backend.Events;

namespace Editor.Backend.Session;

public sealed class DirtyState
{
    private readonly EventBus _eventBus;
    private bool _isDirty;

    public DirtyState(EventBus eventBus)
    {
        _eventBus = eventBus;
    }

    public bool IsDirty => _isDirty;

    public EditorEvent MarkDirty(string source)
    {
        _isDirty = true;
        var changed = new EditorEvent(EditorEventTypes.DirtyStateChanged, CreatePayload(source, true), source);
        _eventBus.Publish(changed);
        return changed;
    }

    public EditorEvent MarkClean(string source)
    {
        _isDirty = false;
        var changed = new EditorEvent(EditorEventTypes.DirtyStateChanged, CreatePayload(source, false), source);
        _eventBus.Publish(changed);
        return changed;
    }

    private static JsonElement CreatePayload(string source, bool dirty)
        => JsonSerializer.SerializeToElement(new { source = source, dirty = dirty });
}
