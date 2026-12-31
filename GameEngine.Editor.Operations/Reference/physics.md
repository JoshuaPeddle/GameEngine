Entities with a CTransform and a CBoundingBox collide. Every contact is a CollisionEvent in systems.Get<PhysicsSystem>().CollisionEvents during Update, with A, B, Overlap, VelocityA and VelocityB (velocities at the moment of impact). A and B come in either order, so match them by tag:

  if (contact.TryMatch("player", "coin", out var player, out var coin)) coin.Destroy();
  if (contact.TryGetOther(player, out var other)) ...

Both skip an entity that was already destroyed this frame, so nothing is collected twice.

blockMovement means solid:
- a solid pushes a non-solid out of itself,
- two solids separate, and one that is not moving stays put,
- two non-solids only report the contact; use that for pickups, bullets and triggers.

There is no bounce or friction. To bounce, set the velocity yourself in Update from VelocityA or VelocityB.

CGravity adds to the downward velocity every tick; the entity also needs a CMovement to move, with a MaxSpeed high enough to fall. To jump, set a negative Y velocity while standing on something. With gravity g, a jump at speed v rises v * v / (2 * g): 700 at 1100 is 223 pixels. Check that against the level, because a ledge has to be lower than that. Do not steer such a hero with MapDirections (see 'input'). A contact does not say from which side it came, so compare the boxes, which have been pushed apart by the time Update runs:

  bool standing = false;
  foreach (var contact in systems.Get<PhysicsSystem>().CollisionEvents)
      if (contact.TryGetOther(player, out var other) && other.Tag == "ground")
          standing |= body.Position.Y + playerHeight <= other.GetComponent<CTransform>().Position.Y + 1;

Fast bodies are swept, so they do not pass through thin walls. Boxes never rotate and are not affected by CTransform.Scale.

To move something without physics, such as a platform on a path, change its CTransform.Position in Update.
