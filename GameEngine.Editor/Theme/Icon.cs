using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace GameEngine.Editor.Theme
{
    public enum IconKind
    {
        None, Mark, Game, Level, Code, Texture, Animation, Generate, Play, Pause, Stop, Build, Undo, Redo, Save, Add, Remove,
        Up, Down, Next, Folder, File, Open, Copy, Check, Failed, Assistant, Follow, Sound, Refresh, Clock, Edit
    }

    // Line drawings on a field of 16 by 16, in the colour of the text beside them. Drawn for this
    // editor, so there is no licence to carry.
    public sealed class Icon : Control
    {
        public static readonly StyledProperty<IconKind> KindProperty = AvaloniaProperty.Register<Icon, IconKind>(nameof(Kind));
        public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<Icon>();

        private static readonly Dictionary<IconKind, (string Lines, string Fill)> Drawings = new()
        {
            [IconKind.Mark] = ("M3.2,4.4 V11.6 M3.2,8 H6.4 M10.9,8 L6.4,4.9 V11.1 Z M10.9,8 H12.8", "M3.2,1.8 A1.5,1.5 0 1 1 3.19,1.8 Z M3.2,11.2 A1.5,1.5 0 1 1 3.19,11.2 Z M14,6.5 A1.5,1.5 0 1 1 13.99,6.5 Z"),
            [IconKind.Game] = ("M2,7.6 L8,2.4 L14,7.6 M3.8,6.4 V13.4 H12.2 V6.4 M6.6,13.4 V9.6 H9.4 V13.4", ""),
            [IconKind.Level] = ("M2,13.6 H14 M2.6,10.4 H6.4 V7.6 H2.6 Z M8.6,6.4 H13.4 V3.6 H8.6 Z M9.6,13.4 V10.6 H12.4 V13.4", ""),
            [IconKind.Code] = ("M5.2,4 L1.6,8 L5.2,12 M10.8,4 L14.4,8 L10.8,12 M9.2,2.8 L6.8,13.2", ""),
            [IconKind.Texture] = ("M2.2,3 H13.8 V13 H2.2 Z M2.4,11.4 L6,7.6 L9,10.8 L10.8,9 L13.6,11.8", "M10.6,5 A1.2,1.2 0 1 1 10.59,5 Z"),
            [IconKind.Animation] = ("M1.8,4 H6.6 V12 H1.8 M9,4 H14.2 V12 H9 Z M6.6,8 H9", ""),
            [IconKind.Generate] = ("M2.4,13.6 L9.4,6.6 M11.6,1.8 V5 M10,3.4 H13.2 M13,8 V10.4 M11.8,9.2 H14.2 M5.2,2.6 V5 M4,3.8 H6.4", ""),
            [IconKind.Play] = ("", "M4.4,2.6 L13.2,8 L4.4,13.4 Z"),
            [IconKind.Pause] = ("", "M3.8,3 H6.8 V13 H3.8 Z M9.2,3 H12.2 V13 H9.2 Z"),
            [IconKind.Stop] = ("", "M3.6,3.6 H12.4 V12.4 H3.6 Z"),
            [IconKind.Build] = ("M2.4,13.6 L8.2,7.8 M6.2,4.2 L9,1.8 L14,6.8 L11.6,9.4 Z", ""),
            [IconKind.Undo] = ("M5.6,2.8 L2.4,6 L5.6,9.2 M2.4,6 H9.4 A3.6,3.6 0 0 1 9.4,13.2 H6", ""),
            [IconKind.Redo] = ("M10.4,2.8 L13.6,6 L10.4,9.2 M13.6,6 H6.6 A3.6,3.6 0 0 0 6.6,13.2 H10", ""),
            [IconKind.Save] = ("M8,2 V9.8 M4.8,6.8 L8,10 L11.2,6.8 M2.4,10.6 V13.6 H13.6 V10.6", ""),
            [IconKind.Add] = ("M8,3 V13 M3,8 H13", ""),
            [IconKind.Remove] = ("M3,4.6 H13 M6.2,4.4 V2.6 H9.8 V4.4 M4.4,4.8 L5,13.4 H11 L11.6,4.8", ""),
            [IconKind.Up] = ("M3.6,10 L8,5.6 L12.4,10", ""),
            [IconKind.Down] = ("M3.6,6 L8,10.4 L12.4,6", ""),
            [IconKind.Next] = ("M6,3.6 L10.4,8 L6,12.4", ""),
            [IconKind.Folder] = ("M1.8,12.8 V3.4 H6.2 L7.8,5.2 H14.2 V12.8 Z", ""),
            [IconKind.File] = ("M3.6,1.8 H9.4 L12.4,4.8 V14.2 H3.6 Z M9.2,2 V5 H12.2", ""),
            [IconKind.Open] = ("M1.8,12.8 V3.4 H6 L7.6,5.2 H12.4 V7 M1.8,12.8 L4.2,7.2 H14.8 L12.4,12.8 Z", ""),
            [IconKind.Copy] = ("M5.4,5.4 H13.6 V13.8 H5.4 Z M10.6,5.2 V2.2 H2.4 V10.6 H5.2", ""),
            [IconKind.Check] = ("M3,8.6 L6.4,12 L13.2,4.4", ""),
            [IconKind.Failed] = ("M8,1.8 A6.2,6.2 0 1 1 7.99,1.8 Z M5.8,5.8 L10.2,10.2 M10.2,5.8 L5.8,10.2", ""),
            [IconKind.Assistant] = ("M2.2,3 H13.8 V11 H8.2 L5,13.8 V11 H2.2 Z", "M5.4,6 A1,1 0 1 1 5.39,6 Z M8,6 A1,1 0 1 1 7.99,6 Z M10.6,6 A1,1 0 1 1 10.59,6 Z"),
            [IconKind.Follow] = ("M1.4,8 C4.4,3 11.6,3 14.6,8 C11.6,13 4.4,13 1.4,8 Z M8,6 A2,2 0 1 1 7.99,6 Z", ""),
            [IconKind.Sound] = ("M2.2,6 H4.8 L8,3.2 V12.8 L4.8,10 H2.2 Z M10.6,5.6 A3.4,3.4 0 0 1 10.6,10.4 M12.4,3.8 A6,6 0 0 1 12.4,12.2", ""),
            [IconKind.Refresh] = ("M13.2,8 A5.2,5.2 0 1 1 11.4,4 M11.8,1.4 V4.4 H8.8", ""),
            [IconKind.Clock] = ("M8,1.8 A6.2,6.2 0 1 1 7.99,1.8 Z M8,4.6 V8 L10.4,9.6", ""),
            [IconKind.Edit] = ("M2.4,13.6 L3.2,10.4 L10.8,2.8 L13.2,5.2 L5.6,12.8 Z M9.2,4.4 L11.6,6.8", "")
        };

        private static readonly Dictionary<IconKind, (Geometry Lines, Geometry Fill)> Parsed = new();

        static Icon()
        {
            AffectsRender<Icon>(KindProperty, ForegroundProperty);
            WidthProperty.OverrideDefaultValue<Icon>(16);
            HeightProperty.OverrideDefaultValue<Icon>(16);
            IsHitTestVisibleProperty.OverrideDefaultValue<Icon>(false);
        }

        public IconKind Kind
        {
            get => GetValue(KindProperty);
            set => SetValue(KindProperty, value);
        }

        public IBrush? Foreground
        {
            get => GetValue(ForegroundProperty);
            set => SetValue(ForegroundProperty, value);
        }

        public static bool Has(IconKind kind) => kind == IconKind.None || Drawings.ContainsKey(kind);

        public override void Render(DrawingContext context)
        {
            if (Kind == IconKind.None || Foreground is not { } brush)
                return;

            if (!Parsed.TryGetValue(Kind, out var drawing))
            {
                var (lines, fill) = Drawings[Kind];
                Parsed[Kind] = drawing = (StreamGeometry.Parse(lines), StreamGeometry.Parse(fill));
            }

            var scale = Math.Min(Bounds.Width, Bounds.Height) / 16;
            using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            {
                context.DrawGeometry(null, new Pen(brush, 1.4, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), drawing.Lines);
                context.DrawGeometry(brush, null, drawing.Fill);
            }
        }
    }
}
