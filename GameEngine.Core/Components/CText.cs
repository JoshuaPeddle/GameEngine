using SkiaSharp;

namespace GameEngine.Core.Components
{
    public class CText : Component
    {
        public string Text { get; set; } = string.Empty;
        public float Size { get; set; } = 24;
        public SKTextAlign TextAlign { get; set; } = SKTextAlign.Center;

        /// <summary>
        /// Pixel letters instead of the system's. Left alone, they are used when RenderOptions.PixelArt is on.
        /// Their sizes go in steps of 8.
        /// </summary>
        public bool? IsPixelFont { get; set; }

        /// <summary>A shadow below and right of the letters, which keeps them readable on any background.</summary>
        public SKColor? Shadow { get; set; }

        public CText() { }

        public CText(string text, int size)
        {
            Text = text;
            Size = size;
        }

        public SKPaint Paint { get; set; } = new SKPaint
        {
            Color = SKColors.Black,
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        public SKColor Color
        {
            get => Paint.Color;
            set => Paint.Color = value;
        }

        public bool ShouldDraw { get; set; } = true;
    }
}
