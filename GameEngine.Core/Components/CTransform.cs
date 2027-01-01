namespace GameEngine.Core.Components
{
    public class CTransform : Component
    {
        public Vec2 Position = new(0.0f, 0.0f);
        public Vec2 PreviousPosition = new(0.0f, 0.0f);
        public Vec2 Scale = new(1.0f, 1.0f);
        public Vec2 Velocity = new(0.0f, 0.0f);
        public double Rotation = 0; // in degrees

        public int Layer = 0;

        /// <summary>
        /// Drawn on the screen and not in the world, for a score or hearts: the camera does not move it, no light
        /// or darkness reaches it, and it lies over everything that is in the world.
        /// </summary>
        public bool OnScreen = false;

        public CTransform(Vec2 position)
        {
            Position = position;
            PreviousPosition = position;
        }

        public CTransform(Vec2 position, Vec2 velocity)
        {
            Position = position;
            PreviousPosition = position;
            Velocity = velocity;
        }
    }
}
