Keys: A to Z, Space, Up, Down, Left, Right. There is no Escape, Enter or number key.

Bind keys to named actions in Initialize; several keys can share one:
  input.AddAction(GeKeys.Space, "Jump");

React to an action:
  input.BindAction("Jump", held => { ... });            called every tick with whether it is held
  input.ActionMapper.MapActionToComponent<CInput>("Left", player, (c, held) => c.Left = held);
  input.IsActionActive("Jump")                           ask at any time

BindAction runs on every tick, also with false. To act once per press, remember the last value:
  var wasHeld = false;
  input.BindAction("Jump", held => { if (held && !wasHeld) Jump(); wasHeld = held; });

A CInput with a CMovement accelerates the entity in the held directions and slows it down when nothing is held.

Touch and mouse, in virtual pixels:
  input.BindPointerAction(Pointer.PointerEventType.Press, p => { ... p.Position.X ... });
  Also Move (only while pressed), Release and Cancel.

For phones set input.ReleaseGesturesEnabled = true: a tap then also presses Space, and a swipe presses W, A, S or D. Leave it false in a game that handles the pointer itself. Every action a phone player needs has to be reachable by touch.
