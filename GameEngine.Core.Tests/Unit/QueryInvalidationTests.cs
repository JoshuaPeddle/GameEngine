using GameEngine.Core.Components;
using GameEngine.Core.Systems;

namespace GameEngine.Core.Tests.Unit;

public class QueryInvalidationTests
{
    private static Entity Spawn(EntityManager entities, string tag, params Component[] components)
    {
        var entity = entities.CreateEntity(tag);
        foreach (var component in components) entity.AddComponent(component);
        return entity;
    }

    [Test]
    public void AChangeToOneComponentTypeLeavesOtherQueriesAlone()
    {
        var entities = new EntityManager();
        var body = Spawn(entities, "body", new CTransform(Vec2.Zero), new CMovement());
        entities.Update();
        var transforms = entities.GetEntitiesWithComponents<CTransform>();
        var movers = entities.GetEntitiesWithComponents<CMovement, CTransform>();
        var tagged = entities.GetEntitiesWithTag("body");

        body.AddComponent<CGravity>();

        Assert.Multiple(() =>
        {
            Assert.That(entities.GetEntitiesWithComponents<CTransform>(), Is.SameAs(transforms));
            Assert.That(entities.GetEntitiesWithComponents<CMovement, CTransform>(), Is.SameAs(movers));
            Assert.That(entities.GetEntitiesWithTag("body"), Is.SameAs(tagged));
            Assert.That(entities.GetEntitiesWithComponent<CGravity>(), Is.EqualTo(new[] { body }));
        });
    }

    [Test]
    public void EitherTypeOfAPairInvalidatesIt()
    {
        var entities = new EntityManager();
        var body = Spawn(entities, "body", new CTransform(Vec2.Zero), new CMovement());
        entities.Update();
        _ = entities.GetEntitiesWithComponents<CMovement, CTransform>();

        var replacement = new CTransform(Vec2.One);
        body.AddComponent(replacement);
        Assert.That(entities.GetEntitiesWithComponents<CMovement, CTransform>()[0].Item3, Is.SameAs(replacement));

        body.RemoveComponent<CMovement>();
        Assert.That(entities.GetEntitiesWithComponents<CMovement, CTransform>(), Is.Empty);
    }

    [Test]
    public void AListBeingWalkedIsNeverRewritten()
    {
        var entities = new EntityManager();
        for (int i = 0; i < 5; i++) Spawn(entities, "body", new CTransform(Vec2.Zero), new CGravity());
        entities.Update();

        int visited = 0;
        foreach (var (entity, _) in entities.GetEntitiesWithComponents<CGravity>())
        {
            entity.RemoveComponent<CGravity>();
            _ = entities.GetEntitiesWithComponents<CGravity>();
            visited++;
        }

        Assert.That(visited, Is.EqualTo(5));
        Assert.That(entities.GetEntitiesWithComponents<CGravity>(), Is.Empty);
    }

    [Test]
    public void EntitiesAddedAfterATypeEmptiesKeepSpawnOrder()
    {
        var entities = new EntityManager();
        var first = Enumerable.Range(0, 4).Select(_ => Spawn(entities, "old", new CGravity())).ToArray();
        entities.Update();
        foreach (var entity in first) entity.Active = false;
        entities.Update();

        var second = Enumerable.Range(0, 4).Select(_ => Spawn(entities, "new", new CGravity())).ToArray();
        entities.Update();

        Assert.That(entities.GetEntitiesWithComponent<CGravity>(), Is.EqualTo(second));
    }

    [Test]
    public void ATagLookupFollowsSpawnsRenamesAndRemovals()
    {
        var entities = new EntityManager();
        Assert.That(entities.GetEntityWithTag("boss"), Is.Null);

        var first = Spawn(entities, "boss");
        var second = Spawn(entities, "boss");
        Assert.That(entities.GetEntityWithTag("boss"), Is.Null, "a pending entity is not visible");
        entities.Update();
        Assert.That(entities.GetEntityWithTag("boss"), Is.SameAs(first));

        first.Tag = "corpse";
        Assert.That(entities.GetEntityWithTag("boss"), Is.SameAs(second));
        Assert.That(entities.GetEntityWithTag("corpse"), Is.SameAs(first));

        second.Active = false;
        entities.Update();
        Assert.That(entities.GetEntityWithTag("boss"), Is.Null);
    }

    [Test]
    public void ASystemSeesTheNewWorldAfterItsManagerIsCleared()
    {
        var entities = new EntityManager();
        var movement = new MovementSystem();
        Spawn(entities, "old", new CTransform(Vec2.Zero, new Vec2(10, 0)), new CMovement(0, 100));
        entities.Update();
        movement.Update(entities, 1);

        entities.Clear();
        var replacement = new CTransform(Vec2.Zero, new Vec2(10, 0));
        Spawn(entities, "new", replacement, new CMovement(0, 100));
        entities.Update();
        movement.Update(entities, 1);

        Assert.That(replacement.Position.X, Is.EqualTo(10));
    }

    [Test]
    public void SpawningAndDespawningDoesNotRebuildEngineQueriesOnTheHeap()
    {
        var entities = new EntityManager();
        for (int i = 0; i < 500; i++) Spawn(entities, "body", new CTransform(Vec2.Zero), new CMovement());
        entities.Update();
        var movement = new MovementSystem();
        var physics = new PhysicsSystem();
        var bullets = new Queue<Entity>();
        long allocated = 0;

        for (int frame = 0; frame < 300; frame++)
        {
            bullets.Enqueue(Spawn(entities, "bullet", new CTransform(Vec2.Zero), new CMovement()));
            if (bullets.Count > 4) bullets.Dequeue().Active = false;
            entities.Update();
            long before = GC.GetAllocatedBytesForCurrentThread();
            movement.Update(entities, 0.01);
            physics.Update(entities, 0.01);
            if (frame >= 100) allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.That(allocated, Is.Zero);
    }

    [Test]
    public void ComponentsReadAsADictionaryInTheOrderTheyWereAdded()
    {
        var entity = Spawn(new EntityManager(), "body", new CTransform(Vec2.Zero), new CGravity(), new CInput(), new CMovement(), new CText());
        entity.RemoveComponent<CGravity>();
        var replacement = new CInput();
        entity.AddComponent(replacement);

        Assert.Multiple(() =>
        {
            Assert.That(entity.Components.Keys, Is.EqualTo(new[] { typeof(CTransform), typeof(CInput), typeof(CMovement), typeof(CText) }));
            Assert.That(entity.Components[typeof(CInput)], Is.SameAs(replacement));
            Assert.That(entity.Components.ContainsKey(typeof(CGravity)), Is.False);
            Assert.That(entity.Components.TryGetValue(typeof(CGravity), out _), Is.False);
            Assert.That(entity.Components, Has.Count.EqualTo(4));
            Assert.That(() => entity.Components[typeof(CGravity)], Throws.InstanceOf<KeyNotFoundException>());
        });
    }

    [Test]
    public void LookingForTagsNobodyHasRemembersNothing()
    {
        var entities = new EntityManager();
        Spawn(entities, "player");
        entities.Update();

        var missing = Enumerable.Range(0, 10_000).Select(i => "enemy" + i).ToArray();
        int found = 0;

        long before = GC.GetTotalMemory(forceFullCollection: true);
        foreach (var tag in missing)
            found += entities.GetEntitiesWithTag(tag).Count + (entities.GetEntityWithTag(tag) == null ? 0 : 1);
        long kept = GC.GetTotalMemory(forceFullCollection: true) - before;
        GC.KeepAlive(missing);

        Assert.That(found, Is.Zero);
        Assert.That(kept, Is.LessThan(200_000), "remembering every miss keeps over a megabyte");
        var late = Spawn(entities, "enemy7");
        entities.Update();
        Assert.That(entities.GetEntitiesWithTag("enemy7"), Is.EqualTo(new[] { late }));
    }

    [Test]
    public void AnEntityWithoutATagLivesLikeAnyOther()
    {
        var entities = new EntityManager();
        var nameless = Spawn(entities, null!, new CGravity());
        entities.Update();
        Assert.That(entities.GetEntitiesWithComponent<CGravity>(), Is.EqualTo(new[] { nameless }));
        Assert.That(entities.GetEntityWithTag(null!), Is.SameAs(nameless));
        Assert.That(() => entities.RequireEntityWithTag("nobody"), Throws.InstanceOf<EntityNotFoundException>());

        nameless.Tag = "named";
        Assert.That(entities.GetEntitiesWithTag("named"), Is.EqualTo(new[] { nameless }));
        nameless.Tag = null!;
        Assert.That(entities.GetEntitiesWithTag("named"), Is.Empty);

        nameless.Active = false;
        entities.Update();
        Assert.That(entities.GetEntities(), Is.Empty);
    }
}
