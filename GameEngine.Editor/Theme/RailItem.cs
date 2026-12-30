using System;
using Avalonia;
using Avalonia.Controls;

namespace GameEngine.Editor.Theme
{
    /// <summary>A tab with a drawing above its name, for the column of views on the left.</summary>
    public sealed class RailItem : TabItem
    {
        public static readonly StyledProperty<IconKind> KindProperty = AvaloniaProperty.Register<RailItem, IconKind>(nameof(Kind));

        public IconKind Kind
        {
            get => GetValue(KindProperty);
            set => SetValue(KindProperty, value);
        }

        protected override Type StyleKeyOverride => typeof(RailItem);
    }
}
