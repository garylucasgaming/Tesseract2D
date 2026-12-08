using Engine.Core.ECS.Components;

namespace Editor.Backend.Databases;

/// <summary>
/// Discovers concrete <see cref="DataComponent"/> row types across loaded
/// assemblies. Shared by the database tool and the dialogue tool so database
/// binding offers exactly the types <c>database.create</c> accepts.
/// </summary>
public static class DataComponentTypeDiscovery
{
    public static IReadOnlyList<Type> DiscoverComponentTypes()
    {
        var types = new List<Type>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                types.AddRange(assembly.GetTypes());
            }
            catch (System.Reflection.ReflectionTypeLoadException ex)
            {
                types.AddRange(ex.Types.Where(type => type is not null)!);
            }
            catch (Exception)
            {
                // Assemblies that cannot be reflected are not valid row-type choices.
            }
        }

        return types
            .Where(type => type.IsClass && !type.IsAbstract && typeof(DataComponent).IsAssignableFrom(type))
            .Where(type => type.GetConstructor(Type.EmptyTypes) is not null)
            .Distinct()
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ThenBy(type => type.FullName, StringComparer.Ordinal)
            .ToArray();
    }

    public static Type? FindType(string typeName)
        => DiscoverComponentTypes().FirstOrDefault(type =>
            string.Equals(type.Name, typeName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(type.FullName, typeName, StringComparison.OrdinalIgnoreCase));
}
