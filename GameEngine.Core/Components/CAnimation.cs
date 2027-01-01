using SkiaSharp;

namespace GameEngine.Core.Components
{
    public class CAnimation : Component
    {
        private Animation animation;
        private double elapsedSeconds;

        public CAnimation(Animation animation)
        {
            this.animation = animation;
            this.elapsedSeconds = 0;
        }

        // Settable so an entity can change what it is playing without its component being
        // replaced. Replacing it would work, but every replacement invalidates the manager's
        // query caches, and a scene that swaps sprites per frame would rebuild them per frame.
        public Animation Animation
        {
            get => animation;
            set
            {
                ArgumentNullException.ThrowIfNull(value);

                if (ReferenceEquals(animation, value))
                    return;

                animation = value;
                elapsedSeconds = 0;
            }
        }

        public SKBitmap Texture => animation.Texture;
        public bool ShouldDraw { get; set; } = true;

        /// <summary>Mirrored left to right, so that one picture serves both ways of looking.</summary>
        public bool FlipX { get; set; }

        /// <summary>Mirrored top to bottom.</summary>
        public bool FlipY { get; set; }

        /// <summary>Moves the picture away from its entity, in virtual pixels: a hop, a recoil, a weapon held beside the body.</summary>
        public Vec2 Offset { get; set; }

        /// <summary>From 1, solid, to 0, not there.</summary>
        public double Opacity { get; set; } = 1;

        /// <summary>Fills the picture's shape with one color for a moment, as when something is hit.</summary>
        public void Flash(SKColor color, double seconds = 0.1)
        {
            FlashColor = color;
            flashLeft = seconds;
        }

        internal SKColor FlashColor { get; private set; }
        internal bool IsFlashing => flashLeft > 0;
        private double flashLeft;

        public SKRect GetSourceRect()
        {
            return animation.GetSourceRect(elapsedSeconds);
        }

        public void Update(double deltaSeconds)
        {
            elapsedSeconds += deltaSeconds;
            if (flashLeft > 0) flashLeft -= deltaSeconds;
        }
    }
}
