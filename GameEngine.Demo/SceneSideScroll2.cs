using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using System;

namespace GameEngine.Demo
{
    public class SceneSideScroll2 : Scene
    {
        private Entity player = null!;
        private CCamera camera = null!;
        private CText score = null!;

        private Assets Assets => LoadAssets();
        public override int VirtualWidth => 4000;
        public override int VirtualHeight => 800;

        public override void Initialize(EntityManager entityManager, InputManager inputManager, AudioSystem? audioPlayer, Action<Scene> ResetScene)
        {
            inputManager.ReleaseGesturesEnabled = true;

            inputManager.MapKeys("Jump", GeKeys.W, GeKeys.Space);
            inputManager.MapKeys("Left", GeKeys.A);
            inputManager.MapKeys("Right", GeKeys.D);

            player = entityManager.CreateEntity("player")
                .With(new CTransform(new Vec2(100, 600)))
                .With(new CAnimation(Assets.GetAnimation("Mario")))
                .With(new CBoundingBox(new Vec2(35, 38), false, false))
                .With(new CGravity { Acceleration = 700 })
                .With(new CMovement(1200, 400))
                .With<CInput>()
                .With<CPlayer>();

            inputManager.ActionMapper.MapActionToComponent<CInput>("Left", player, (input, held) => input.Left = held);
            inputManager.ActionMapper.MapActionToComponent<CInput>("Right", player, (input, held) => input.Right = held);
            inputManager.ActionMapper.MapActionToComponent<CPlayer>("Jump", player, (state, held) =>
            {
                var transform = player.GetComponent<CTransform>();
                if (!held || !state.CanJump || Math.Abs(transform.Velocity.Y) >= 0.1) return;
                state.CanJump = false;
                transform.Velocity = new Vec2(transform.Velocity.X, -800);
            });

            CreateLevel();

            camera = new CCamera
            {
                Zoom = 1.5f,
                Position = new Vec2(200, 400),
                MinX = 400,
                MaxX = VirtualWidth - 400
            };
            entityManager.CreateEntity("camera").With(camera);

            score = new CText("Coins: 0", 32) { TextAlign = SkiaSharp.SKTextAlign.Left };
            entityManager.CreateEntity("score").With(new CTransform(new Vec2(20, 50))).With(score);
        }

        private void CreateLevel()
        {
            // SECTION 1: Starting area with basic platforms
            CreateFloorSection(0, 10, 760);
            CreatePlatform(5, 680, 3);
            CreateCoin(240, 640);

            // Gap with platforms to jump across
            CreatePlatform(12, 700, 2);
            CreateCoin(520, 660);
            CreatePlatform(16, 640, 2);
            CreatePlatform(20, 580, 2);
            CreateCoin(840, 540);

            // SECTION 2: Floor with obstacles
            CreateFloorSection(24, 15, 760);
            CreateEnemy(1000, 720);
            CreateEnemy(1200, 720);

            // Staircase section
            for (int i = 0; i < 5; i++)
            {
                CreatePlatform(40 + i * 2, 720 - i * 40, 2);
                if (i % 2 == 0)
                    CreateCoin((40 + i * 2) * 40 + 20, 680 - i * 40);
            }

            // SECTION 3: Floating platforms challenge
            CreatePlatform(52, 500, 3);
            CreateCoin(2120, 460);
            CreatePlatform(57, 450, 2);
            CreatePlatform(61, 400, 2);
            CreatePlatform(65, 450, 2);
            CreateCoin(2640, 410);
            CreatePlatform(69, 500, 3);

            // SECTION 4: Floor with pits
            CreateFloorSection(74, 4, 760);
            // Pit
            CreateFloorSection(80, 4, 760);
            CreateEnemy(3240, 720);
            // Another pit
            CreateFloorSection(86, 6, 760);

            // SECTION 5: Vertical section
            CreatePlatform(93, 700, 2);
            CreatePlatform(92, 600, 2);
            CreatePlatform(93, 500, 2);
            CreatePlatform(92, 400, 2);
            CreatePlatform(93, 300, 2);
            CreateCoin(3720, 260);

            // Final section with goal
            CreateFloorSection(96, 4, 760);
            CreateGoal(3900, 680);

            // Add some decorative platforms
            CreatePlatform(30, 600, 4);
            CreateCoin(1240, 560);
            CreatePlatform(35, 500, 3);

            // Bottom kill floor (in case player falls)
            for (int i = 0; i < 100; i++)
                CreateBody("killFloor", new Vec2(40 * i, 850), new Vec2(40, 40), solid: true);
        }

        private Entity CreateBody(string tag, Vec2 position, Vec2 size, bool solid = false, string? animation = null)
        {
            var body = Entities.CreateEntity(tag)
                .With(new CTransform(position))
                .With(new CBoundingBox(size, false, solid));
            return animation == null ? body : body.With(new CAnimation(Assets.GetAnimation(animation)));
        }

        private void CreateFloorSection(int startX, int length, int y)
        {
            for (int i = 0; i < length; i++)
                CreateBody("floor", new Vec2((startX + i) * 40, y), new Vec2(40, 40), solid: true, "BrickBlock");
        }

        private void CreatePlatform(int x, int y, int length)
        {
            for (int i = 0; i < length; i++)
                CreateBody("platform", new Vec2((x + i) * 40, y), new Vec2(40, 40), solid: true, "BrickBlock");
        }

        private void CreateCoin(int x, int y) =>
            CreateBody("coin", new Vec2(x, y), new Vec2(30, 30), animation: "Grenade");

        private void CreateEnemy(int x, int y)
        {
            var enemy = CreateBody("enemy", new Vec2(x, y), new Vec2(35, 35), animation: "SnakeHead")
                .With(new CMovement(50, 50))
                .With(new CEnemy { PatrolDistance = 120 });
            enemy.GetComponent<CTransform>().Velocity = new Vec2(50, 0);
        }

        private void CreateGoal(int x, int y) =>
            CreateBody("goal", new Vec2(x, y), new Vec2(40, 60), animation: "SnakeFood").With(new CText("GOAL!", 24));

        public override void Update(EntityManager entityManager, SystemContainer systems, double deltaSeconds)
        {
            var transform = player.GetComponent<CTransform>();
            var state = player.GetComponent<CPlayer>();
            camera.Position = new Vec2(Math.Clamp(transform.Position.X, camera.MinX, camera.MaxX), 400);

            foreach (var contact in systems.Get<PhysicsSystem>().CollisionEvents)
            {
                if (!contact.TryGetOther(player, out var other)) continue;
                switch (other.Tag)
                {
                    case "floor" or "platform":
                        if (transform.Velocity.Y >= 0) state.CanJump = true;
                        break;
                    case "coin":
                        other.Destroy();
                        score.Text = $"Coins: {++state.CoinsCollected}";
                        break;
                    case "enemy" or "killFloor":
                        transform.Position = new Vec2(100, 600);
                        transform.Velocity = Vec2.Zero;
                        break;
                    case "goal":
                        score.Text = "LEVEL COMPLETE!";
                        break;
                }
            }

            foreach (var (enemy, patrol) in entityManager.GetEntitiesWithComponents<CEnemy>())
            {
                var movement = enemy.GetComponent<CTransform>();
                patrol.DistanceTraveled += Math.Abs(movement.Velocity.X * deltaSeconds);
                if (patrol.DistanceTraveled < patrol.PatrolDistance) continue;
                movement.Velocity = new Vec2(-movement.Velocity.X, 0);
                patrol.DistanceTraveled = 0;
            }
        }

        class CPlayer : Component
        {
            public bool CanJump = false;
            public int CoinsCollected = 0;
        }

        class CEnemy : Component
        {
            public double PatrolDistance = 100;
            public double DistanceTraveled = 0;
        }
    }
}
