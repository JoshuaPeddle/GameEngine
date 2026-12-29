using GameEngine.Core.Components;

namespace GameEngine.Core.Systems
{
    public class AnimationSystem : ISystem
    {
        private readonly ComponentQuery<CAnimation> animated = new();

        public void Update(EntityManager entityManager, double deltaSeconds)
        {
            animated.Refresh(entityManager);
            foreach (var (_, animation) in animated.Items)
                animation.Update(deltaSeconds);
        }
    }
}