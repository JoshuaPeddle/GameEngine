using GameEngine.Core.Components;
using GameEngine.Core.Systems;

namespace GameEngine.Core.Tests.Unit;

// The queries and the broad phase both skip work they believe cannot matter. These tests compare
// them with models that skip nothing, over seeded random worlds, so a wrong belief shows up as a
// difference and the seed in the test name reproduces it.
public class SimulationFuzzTests
{
    [Test]
    public void QueriesMatchAModelThatNeverCaches([Range(1, 25)] int seed)
    {
        var random = new Random(seed);
        var entities = new EntityManager();
        var model = new WorldModel();
        var known = new List<Entity>();

        for (int step = 0; step < 400; step++)
        {
            var any = known.Count > 0 ? known[random.Next(known.Count)] : null;
            switch (random.Next(12))
            {
                case 0 or 1 or 2:
                    var spawned = entities.CreateEntity("tag" + random.Next(4));
                    if (random.Next(2) == 0) spawned.AddComponent(new CTransform(new Vec2(step, 0)));
                    if (random.Next(2) == 0) spawned.AddComponent(new CGravity());
                    model.Pending.Add(spawned);
                    known.Add(spawned);
                    break;
                case 3 or 4:
                    if (any != null) any.Active = false;
                    break;
                case 5:
                    Change(any, new CTransform(new Vec2(step, 1)));
                    break;
                case 6:
                    Change(any, new CGravity());
                    break;
                case 7:
                    any?.RemoveComponent<CTransform>();
                    model.Removed<CTransform>(any);
                    break;
                case 8:
                    any?.RemoveComponent<CGravity>();
                    model.Removed<CGravity>(any);
                    break;
                case 9:
                    if (any != null) any.Tag = "tag" + random.Next(4);
                    break;
                case 10 when random.Next(20) == 0:
                    entities.Clear();
                    model = new WorldModel();
                    known.Clear();
                    break;
                default:
                    entities.Update();
                    model.Update();
                    break;
            }

            AssertSameAnswers(entities, model, step);
        }

        void Change(Entity? entity, Component component)
        {
            entity?.AddComponent(component);
            model.Added(entity, component.GetType());
        }
    }

    private static void AssertSameAnswers(EntityManager entities, WorldModel model, int step)
    {
        var transforms = model.With<CTransform>();
        Assert.That(entities.GetEntities(), Is.EqualTo(model.Live), $"entities at step {step}");
        Assert.That(entities.GetEntitiesWithComponent<CTransform>(), Is.EqualTo(transforms), $"one type at step {step}");
        Assert.That(entities.GetEntitiesWithComponents<CTransform>(),
            Is.EqualTo(transforms.Select(entity => (entity, entity.GetComponent<CTransform>()))), $"components at step {step}");
        Assert.That(entities.GetEntitiesWithComponents<CGravity, CTransform>(),
            Is.EqualTo(model.With<CGravity>().Where(entity => entity.HasComponent<CTransform>())
                .Select(entity => (entity, entity.GetComponent<CGravity>(), entity.GetComponent<CTransform>()))),
            $"two types at step {step}");
        for (int i = 0; i < 4; i++)
        {
            string tag = "tag" + i;
            var tagged = model.Live.Where(entity => entity.Tag == tag).ToArray();
            Assert.That(entities.GetEntityWithTag(tag), Is.SameAs(tagged.FirstOrDefault()), $"first {tag} at step {step}");
            Assert.That(entities.GetEntitiesWithTag(tag), Is.EqualTo(tagged), $"every {tag} at step {step}");
        }
    }

    // A set per type, dropped when it empties, is what decides the order queries return.
    private sealed class WorldModel
    {
        public readonly List<Entity> Live = [];
        public readonly List<Entity> Pending = [];
        private readonly Dictionary<Type, HashSet<Entity>> holders = [];

        public IEnumerable<Entity> With<T>() => holders.TryGetValue(typeof(T), out var found) ? found.ToArray() : [];

        public void Added(Entity? entity, Type type)
        {
            if (entity == null || !Live.Contains(entity)) return;
            if (!holders.TryGetValue(type, out var set)) holders[type] = set = [];
            set.Add(entity);
        }

        public void Removed<T>(Entity? entity) => Removed(entity, typeof(T));

        private void Removed(Entity? entity, Type type)
        {
            if (entity == null || !holders.TryGetValue(type, out var set)) return;
            set.Remove(entity);
            if (set.Count == 0) holders.Remove(type);
        }

        public void Update()
        {
            foreach (var entity in Pending)
            {
                Live.Add(entity);
                foreach (var type in entity.Components.Keys) Added(entity, type);
            }

            Pending.Clear();
            foreach (var entity in Live.Where(entity => !entity.Active))
                foreach (var type in entity.Components.Keys) Removed(entity, type);
            Live.RemoveAll(entity => !entity.Active);
        }
    }

    private readonly record struct Body(int Id, Vec2 From, Vec2 To, Vec2 Size);

    [Test]
    public void ContactsMatchATestOfEveryPair([Range(1, 25)] int seed)
    {
        var random = new Random(seed);
        var entities = new EntityManager();
        var physics = new PhysicsSystem();
        double spread = 150 + random.Next(4) * 250;
        for (int i = 0; i < 60; i++) Spawn();
        entities.Update();
        int contacts = 0;

        for (int frame = 0; frame < 20; frame++)
        {
            foreach (var (entity, transform) in entities.GetEntitiesWithComponents<CTransform>())
            {
                transform.PreviousPosition = transform.Position;
                if (random.Next(4) != 0)
                    transform.Position += new Vec2(random.Next(-90, 91), random.Next(-90, 91));
                if (random.Next(30) == 0) entity.Active = false;
            }

            var bodies = entities.GetEntitiesWithComponents<CBoundingBox, CTransform>()
                .Select(body => new Body(body.Item1.Id, body.Item3.PreviousPosition, body.Item3.Position, body.Item2.Size))
                .ToArray();
            physics.Update(entities, 1.0 / 60);

            var expected = TouchingPairs(bodies);
            contacts += expected.Count;
            Assert.That(physics.CollisionEvents.Select(contact => (contact.A.Id, contact.B.Id)), Is.EqualTo(expected),
                $"frame {frame}");
            Spawn();
            Spawn();
            entities.Update();
        }

        Assert.That(contacts, Is.GreaterThan(20), "the world was too sparse to test anything");

        void Spawn() => entities.CreateEntity("body")
            .With(new CTransform(new Vec2((random.NextDouble() - 0.5) * spread, (random.NextDouble() - 0.5) * spread)))
            .With(new CBoundingBox(new Vec2(random.Next(4, 41), random.Next(4, 41)), blockVision: false, blockMove: false));
    }

    // Nothing here is solid, so a body meets everything on its path. It reports those in the order
    // it meets them, then what it was in all along. Of two bodies the one that moved reports, or
    // the older one when both did or neither.
    private static List<(int, int)> TouchingPairs(Body[] bodies)
    {
        var pairs = new List<(int, int)>();
        for (int i = 0; i < bodies.Length; i++)
        {
            var met = new List<(int Index, double Time)>();
            var overlapping = new List<int>();
            for (int j = 0; j < bodies.Length; j++)
            {
                if (i == j || !Reports(i, j)) continue;
                if (MeetingTime(bodies[i], bodies[j]) is { } time) met.Add((j, time));
                else if (Overlap(bodies[i].To.X, bodies[i].Size.X, bodies[j].To.X, bodies[j].Size.X)
                    && Overlap(bodies[i].To.Y, bodies[i].Size.Y, bodies[j].To.Y, bodies[j].Size.Y))
                    overlapping.Add(j);
            }

            pairs.AddRange(met.OrderBy(other => other.Time).Select(other => other.Index).Concat(overlapping)
                .Select(j => (bodies[Math.Min(i, j)].Id, bodies[Math.Max(i, j)].Id)));
        }

        return pairs;

        bool Reports(int i, int j)
        {
            bool isMoving = bodies[i].From != bodies[i].To, isOtherMoving = bodies[j].From != bodies[j].To;
            return isMoving == isOtherMoving ? i < j : isMoving;
        }
    }

    private static bool Overlap(double a, double sizeA, double b, double sizeB) => a < b + sizeB && b < a + sizeA;

    private static double? MeetingTime(Body a, Body b)
    {
        var travel = (a.To - a.From) - (b.To - b.From);
        var (startX, endX) = TouchingFor(a.From.X, a.Size.X, b.From.X, b.Size.X, travel.X);
        var (startY, endY) = TouchingFor(a.From.Y, a.Size.Y, b.From.Y, b.Size.Y, travel.Y);
        double start = Math.Max(startX, startY);
        return start >= 0 && start < 1 && start <= Math.Min(endX, endY) ? start : null;
    }

    private static (double Start, double End) TouchingFor(double a, double sizeA, double b, double sizeB, double travel)
    {
        if (travel == 0)
            return Overlap(a, sizeA, b, sizeB) ? (double.NegativeInfinity, double.PositiveInfinity) : (1, 0);
        double one = (b - a - sizeA) / travel, other = (b + sizeB - a) / travel;
        return (Math.Min(one, other), Math.Max(one, other));
    }
}
