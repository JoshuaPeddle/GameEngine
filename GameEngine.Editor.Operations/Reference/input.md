Keys (GeKeys): A to Z, D0 to D9 (the digits), Space, Enter, Escape, Shift, Ctrl, Tab, Backspace, Up, Down, Left, Right. Either Shift, either Ctrl, and the digits and Enter of the number pad count as the same key. There are no other keys.

In Initialize:
  input.MapDirections(player);                          WASD, arrows and swipes drive the entity's CInput
  input.OnPressed(GeKeys.Space, Jump);                  once per press
  input.MapKeys("Fire", GeKeys.F, GeKeys.Space);        several keys, one action
  input.OnPressed("Fire", Shoot);
  input.BindAction("Fire", held => charging = held);    every tick, with whether it is held

Every key can be mapped by itself. MapDirections is only a shortcut for steering an entity seen from above or from the side. A first-person or driving game does without it and maps W, A, S and D one by one:
  input.MapKeys("Forward", GeKeys.W, GeKeys.Up);
  input.MapKeys("Back", GeKeys.S, GeKeys.Down);
  input.MapKeys("StrafeLeft", GeKeys.A);
  input.MapKeys("StrafeRight", GeKeys.D);
  input.MapKeys("Run", GeKeys.Shift);
  input.OnPressed(GeKeys.Escape, Pause);
and in Update: if (input.IsActionActive("StrafeLeft")) ...  (keep the InputManager from Initialize in a field)

A key the game does not map stays with the window or the browser. Two limits: in a browser Escape also leaves full screen and Ctrl+W still closes the tab, so offer P beside Escape and do not make players hold Ctrl; a phone has no keyboard at all.

A key belongs to one action: MapKeys throws when it is already taken, and OnPressed throws on an action nobody mapped. So a game that maps W with MapDirections cannot also use OnPressed(GeKeys.W, ...); use OnPressed("Up", ...).

Ask at any time with input.IsActionActive("Fire"). A CInput with a CMovement accelerates the entity in the held directions and slows it down when nothing is held.

Touch and mouse, in virtual pixels:
  input.BindPointerAction(Pointer.PointerEventType.Press, p => { ... p.Position.X ... });
  Also Move (only while pressed), Release and Cancel.

For phones set input.ReleaseGesturesEnabled = true: a tap then also presses Space, and a swipe presses W, A, S or D. Leave it false in a game that handles the pointer itself. Every action a phone player needs has to be reachable by touch.
