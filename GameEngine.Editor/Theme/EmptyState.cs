using Avalonia;
using Avalonia.Controls.Primitives;

namespace GameEngine.Editor.Theme
{
    /// <summary>What a place says when there is nothing in it: what belongs here and how to get it.</summary>
    public sealed class EmptyState : TemplatedControl
    {
        public static readonly StyledProperty<IconKind> IconProperty = AvaloniaProperty.Register<EmptyState, IconKind>(nameof(Icon));
        public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<EmptyState, string?>(nameof(Title));
        public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<EmptyState, string?>(nameof(Text));

        public IconKind Icon
        {
            get => GetValue(IconProperty);
            set => SetValue(IconProperty, value);
        }

        public string? Title
        {
            get => GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        public string? Text
        {
            get => GetValue(TextProperty);
            set => SetValue(TextProperty, value);
        }
    }
}
