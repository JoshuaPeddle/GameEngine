Entities with a CTransform and a CBoundingBox collide. Every contact is a CollisionEvent in systems.Get<PhysicsSystem>().CollisionEvents during Update, with A, B, Overlap, VelocityA and VelocityB (velocities at the moment of impact). A and B come in either order, so match them by tag:

  if (contact.TryMatch("player", "coin", out var player, out var coin)) coin.Destroy();
  if (contact.TryGetOther(player, out var other)) ...

Both skip an entity that was already destroyed this frame, so nothing is collected twice.

blockMovement means solid:
- a solid pushes a non-solid out of itself,
- two solids separate, and one that is not moving stays put,
- two non-solids only report the contact; use that for pickups, bullets and triggers.

A contact stops only the direction that is blocked. A body runs along a floor at full speed, over the seams between tiles too, and slides down a wall it is held against, so neither needs code of your own.

There is no bounce or friction. To bounce, set the velocity yourself in Update from VelocityA or VelocityB.

CGravity adds to the downward velocity every tick; the entity also needs a CMovement to move, with a MaxSpeed high enough to fall and to jump. To jump, set a negative Y velocity while it stands on something solid:

  standing = systems.Get<PhysicsSystem>().IsStanding(player);          in Update, every tick; IsStanding(player, "ground") for one tag
  if (standing) body.Velocity = new Vec2(body.Velocity.X, -700);       in the handler of the jump key

Do not take a contact for it: a body at rest touches the ground only every other tick, so half of the presses would be lost.

With gravity g, a jump at speed v rises about v * v / (2 * g): 700 at 1100 is 223 pixels. Check that against the level, because a ledge has to be lower than that. Do not steer such a hero with MapDirections (see 'input').

Fast bodies are swept, so they do not pass through thin walls. Boxes never rotate and are not affected by CTransform.Scale.

To move something without physics, such as a platform on a path, change its CTransform.Position in Update. Make a platform that rises one wide box, not a row of tiles: it comes up into whoever stands on it, and the side of the next tile would stop them.
