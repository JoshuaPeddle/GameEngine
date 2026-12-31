using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;

namespace GameEngine.Editor.Controls
{
    /// <summary>
    /// Says once, where the program's messages go, when the window is drawn without the graphics chip,
    /// so that a slow editor can be explained. Which way was taken shows only while drawing.
    /// </summary>
    public sealed class DrawingNote : Control
    {
        public const string OnTheProcessor = "Drawing on the processor, because no way of using the graphics chip worked. Large windows will be slow.";

        private bool _isKnown;

        public DrawingNote()
        {
            Width = Height = 1;
            IsHitTestVisible = false;
        }

        public override void Render(DrawingContext context)
        {
            if (!_isKnown)
                context.Custom(new Look(this));
        }

        private void Tell(bool usesChip)
        {
            if (_isKnown)
                return;

            _isKnown = true;
            if (!usesChip)
                Console.Error.WriteLine(OnTheProcessor);
        }

        private sealed class Look(DrawingNote note) : ICustomDrawOperation
        {
            public Rect Bounds => new(0, 0, 1, 1);

            public bool HitTest(Point p) => false;

            public bool Equals(ICustomDrawOperation? other) => false;

            public void Dispose() { }

            public void Render(ImmediateDrawingContext context)
            {
                using var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>()?.Lease();
                var usesChip = lease?.GrContext != null;
                Dispatcher.UIThread.Post(() => note.Tell(usesChip));
            }
        }
    }
}
