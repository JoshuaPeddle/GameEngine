using SkiaSharp;

namespace GameEngine.Core.Components
{
    /// <summary>
    /// Light around an entity. It adds its color to what it falls on, and holds back the dark when
    /// RenderOptions.Darkness is above 0. Entities with CTransform.OnScreen stay out of both.
    /// </summary>
    public class CLight : Component
    {
        public CLight() { }

        public CLight(double radius, SKColor color, double strength = 1)
        {
            Radius = radius;
            Color = color;
            Strength = strength;
        }

        /// <summary>How far it reaches, in virtual pixels.</summary>
        public double Radius { get; set; } = 100;

        public SKColor Color { get; set; } = new(0xff, 0xe0, 0xb0);

        /// <summary>0 is off, 1 is full.</summary>
        public double Strength { get; set; } = 1;

        /// <summary>How much it wavers like a flame: 0 is steady, about 0.25 is a torch.</summary>
        public double Flicker { get; set; }

        /// <summary>
        /// Whether boxes with BlockVision, such as walls and trunks, hold this light back. What stands in the light is lit
        /// itself, and its shadow falls behind it.
        /// </summary>
        public bool CastsShadows { get; set; }
    }
}
