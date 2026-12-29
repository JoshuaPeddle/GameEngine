Keys: A to Z, Space, Up, Down, Left, Right. There is no Escape, Enter or number key.

In Initialize:
  input.MapDirections(player);                          WASD, arrows and swipes drive the entity's CInput
  input.OnPressed(GeKeys.Space, Jump);                  once per press
  input.MapKeys("Fire", GeKeys.F, GeKeys.Space);        several keys, one action
  input.OnPressed("Fire", Shoot);
  input.BindAction("Fire", held => charging = held);    every tick, with whether it is held

A key belongs to one action: MapKeys throws when it is already taken, and OnPressed throws on an action nobody mapped. So a game that maps W with MapDirections cannot also use OnPressed(GeKeys.W, ...); use OnPressed("Up", ...).

Ask at any time with input.IsActionActive("Fire"). A CInput with a CMovement accelerates the entity in the held directions and slows it down when nothing is held.

Touch and mouse, in virtual pixels:
  input.BindPointerAction(Pointer.PointerEventType.Press, p => { ... p.Position.X ... });
  Also Move (only while pressed), Release and Cancel.

For phones set input.ReleaseGesturesEnabled = true: a tap then also presses Space, and a swipe presses W, A, S or D. Leave it false in a game that handles the pointer itself. Every action a phone player needs has to be reachable by touch.
