#nullable enable
using System;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Attributes;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;

/// <summary>
/// Serializable row binding for entity presenters. Stores a database name and
/// either a row name (primary, case-insensitive DisplayName) or a row
/// <see cref="DataComponent.AssetID"/>; <see cref="Resolve"/> fetches the row
/// from the scene's <see cref="DatabaseManager"/> and caches it. Switching rows
/// via <see cref="SelectRow(string)"/> bumps <see cref="ChangeVersion"/> so
/// sprites/HUD can re-apply when the bound row changes.
/// </summary>
public class DataRowSlotComponent : GameComponent
{
    /// <summary>Name of the database holding the rows (e.g. "Swords").</summary>
    public string DatabaseName { get; set; } = string.Empty;

    /// <summary>Row DisplayName to resolve when RowId is empty.</summary>
    public string RowName { get; set; } = string.Empty;

    /// <summary>Optional explicit row id; takes precedence over RowName when non-empty.</summary>
    public Guid RowId { get; set; } = Guid.Empty;

    [HideInInspector]
    public DataComponent? CurrentRow => _currentRow;

    [HideInInspector]
    public int ChangeVersion => _changeVersion;

    [HideInInspector]
    public bool HasRow => _currentRow != null;

    private DataComponent? _currentRow;
    private int _changeVersion;

    /// <summary>
    /// Resolves the bound row from <paramref name="scene"/> (falling back to the
    /// owning GameObject's scene). Returns null when the database or row is
    /// missing.
    /// </summary>
    public DataComponent? Resolve(GameScene? scene = null)
    {
        scene ??= gameObject?.ContextScene;
        var database = FindDatabase(scene);
        if (database == null)
        {
            _currentRow = null;
            return null;
        }

        DataComponent? row;
        if (RowId != Guid.Empty)
            row = database.GetComponent(RowId);
        else
            row = string.IsNullOrWhiteSpace(RowName) ? null : FindRowByName(database, RowName);

        _currentRow = row;
        return _currentRow;
    }

    /// <summary>Selects a row by DisplayName against the attached scene.</summary>
    public bool SelectRow(string rowName)
    {
        RowName = rowName ?? string.Empty;
        RowId = Guid.Empty;
        var resolved = Resolve();
        _changeVersion++;
        return resolved != null;
    }

    /// <summary>Selects a row by its AssetID against the attached scene.</summary>
    public bool SelectRowById(Guid assetId)
    {
        RowId = assetId;
        var scene = gameObject?.ContextScene;
        var database = FindDatabase(scene);
        var row = database?.GetComponent(assetId);
        if (row != null)
            RowName = row.DisplayName;
        _currentRow = row;
        _changeVersion++;
        return row != null;
    }

    /// <summary>Selects a row by GUID string; returns false when the string is not a GUID or the row is missing.</summary>
    public bool SelectRowById(string assetId)
    {
        if (!Guid.TryParse(assetId, out var parsed))
            return false;
        return SelectRowById(parsed);
    }

    /// <summary>Returns the cached row cast to <typeparamref name="T"/>, resolving first when needed.</summary>
    public T? GetRow<T>() where T : DataComponent
    {
        if (_currentRow == null)
            Resolve();
        return _currentRow as T;
    }

    private Database? FindDatabase(GameScene? scene)
    {
        if (scene?.Database == null || string.IsNullOrWhiteSpace(DatabaseName))
            return null;

        var clean = DatabaseName.Trim();
        var database = scene.Database.GetDatabaseByName(clean);
        if (database != null)
            return database;

        if (clean.EndsWith(".database", StringComparison.OrdinalIgnoreCase))
            clean = clean.Substring(0, clean.Length - ".database".Length);

        return scene.Database.GetDatabaseByName(clean);
    }

    private static DataComponent? FindRowByName(Database database, string rowName)
    {
        var trimmed = rowName.Trim();
        var row = database.GetComponent(trimmed);
        if (row != null)
            return row;

        foreach (var candidate in database.ComponentDatabase.Values)
        {
            if (candidate != null &&
                string.Equals(candidate.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        return null;
    }
}

/// <summary>Typed slot binding the player's sword row from Swords.database.</summary>
public class SwordSlotComponent : DataRowSlotComponent
{
}

/// <summary>Typed slot binding the player's armor row from Armor.database.</summary>
public class ArmorSlotComponent : DataRowSlotComponent
{
}

/// <summary>Typed slot binding the player's spell row from Spells.database.</summary>
public class SpellSlotComponent : DataRowSlotComponent
{
}
