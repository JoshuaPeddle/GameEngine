Keys: A to Z, Space, Up, Down, Left, Right. There is no Escape, Enter or number key.

In Initialize:
  input.MapDirections(player);                          WASD, arrows and swipes drive the entity's CInput
  input.OnPressed(GeKeys.Space, Jump);                  once per press
  input.MapKeys("Fire", GeKeys.F, GeKeys.Space);        several keys, one action
  input.OnPressed("Fire", Shoot);
  input.BindAction("Fire", held => charging = held);    every tick, with whether it is held

MapDirections is for games seen from above, and for ships. Up and Down push the entity up and down like the others, so in a game seen from the side a hero with gravity would fly while Up is held. There, map only the sideways keys, and jump with a press:
  var steering = new CInput();                          the hero's, given to it with .With(steering)
  input.MapKeys("Left", GeKeys.A, GeKeys.Left);         input.BindAction("Left", held => steering.Left = held);
  input.MapKeys("Right", GeKeys.D, GeKeys.Right);       input.BindAction("Right", held => steering.Right = held);
  input.MapKeys("Jump", GeKeys.Space, GeKeys.W, GeKeys.Up);  input.OnPressed("Jump", Jump);

A key belongs to one action: MapKeys throws when it is already taken, and OnPressed throws on an action nobody mapped. So a game that maps W with MapDirections cannot also use OnPressed(GeKeys.W, ...); use OnPressed("Up", ...).

Ask at any time with input.IsActionActive("Fire"). A CInput with a CMovement accelerates the entity in the held directions and slows it down when nothing is held.

Touch and mouse, in virtual pixels:
  input.BindPointerAction(Pointer.PointerEventType.Press, p => { ... p.Position.X ... });
  Also Move (only while pressed), Release and Cancel.

For phones set input.ReleaseGesturesEnabled = true: a tap then also presses Space, and a swipe presses W, A, S or D. Leave it false in a game that handles the pointer itself. Every action a phone player needs has to be reachable by touch.
