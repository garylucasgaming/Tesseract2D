namespace Editor.Backend.Maps;

/// <summary>
/// Non-catalog route from the native viewport to <see cref="MapToolService.Paint"/>.
/// The user-facing "map.tile.paint" command was removed in the tilemap trim, but
/// viewport click-painting still needs the retained paint primitive, so the host
/// entry (Program.cs) calls the service directly instead of dispatching a command.
/// RegisterCore installs the live service instance.
/// </summary>
internal static class MapPaintRoute
{
    internal static MapToolService? Service { get; set; }
}
