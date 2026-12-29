namespace GameEngine.Core
{
    public class EntityNotFoundException(string message) : Exception(message) { }

    public class ComponentNotFoundException<T> : Exception where T : Component
    {
        public ComponentNotFoundException(Entity entity) : base(FormatMessage(entity)) { }

        private static string FormatMessage(Entity entity) =>
            $"Entity {entity.Id}:{entity.Tag} does not have component of type {typeof(T)}. "
            + (entity.Components.Count == 0
                ? "It has no components."
                : $"It has {string.Join(", ", entity.Components.Keys.Select(type => type.Name))}.");
    }

    public class AssetNotFoundException(string message) : KeyNotFoundException(message) { }

    public class FailedToLoadTextureException(string message) : Exception(message) { }

    public class FailedToLoadSoundException(string message) : Exception(message) { }

    public class LevelSchemaException(string message, Exception? inner = null) : Exception(message, inner) { }
}
