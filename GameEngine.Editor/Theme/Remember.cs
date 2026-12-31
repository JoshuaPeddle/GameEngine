using System;
using Avalonia;
using Avalonia.Controls;
using GameEngine.Editor.Services;

namespace GameEngine.Editor.Theme
{
    /// <summary>
    /// Keeps the size a person gives a pane: theme:Remember.Size="code.files" on the column or row.
    /// A size in pixels is kept as it is, a share of the space as a share.
    /// </summary>
    public static class Remember
    {
        public static readonly AttachedProperty<string?> SizeProperty =
            AvaloniaProperty.RegisterAttached<DefinitionBase, string?>("Size", typeof(Remember));

        static Remember()
        {
            SizeProperty.Changed.AddClassHandler<ColumnDefinition>((column, _) => Watch(column, ColumnDefinition.WidthProperty, column.MinWidth, column.MaxWidth));
            SizeProperty.Changed.AddClassHandler<RowDefinition>((row, _) => Watch(row, RowDefinition.HeightProperty, row.MinHeight, row.MaxHeight));
        }

        public static string? GetSize(DefinitionBase definition) => definition.GetValue(SizeProperty);

        public static void SetSize(DefinitionBase definition, string? value) => definition.SetValue(SizeProperty, value);

        private static void Watch(DefinitionBase definition, StyledProperty<GridLength> size, double least, double most)
        {
            if (GetSize(definition) is not { } key)
                return;

            var unit = definition.GetValue(size).GridUnitType;
            if (EditorSettings.Current.Get(key) is { } kept && kept > 0)
                definition.SetValue(size, new GridLength(unit == GridUnitType.Pixel ? Math.Clamp(kept, least, most) : kept, unit));

            definition.PropertyChanged += (_, change) =>
            {
                // A pane that is folded away has no size of its own.
                if (change.Property == size && change.NewValue is GridLength now && now.GridUnitType == unit && now.Value > 1)
                    EditorSettings.Current.Set(key, now.Value);
            };
        }
    }
}
