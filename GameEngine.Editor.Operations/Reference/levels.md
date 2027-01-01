A level is JSON: metadata and a list of entities, each with a tag and components. It holds what a designer places: walls, doors, monsters, pickups, lamps, spawn points. Behaviour stays in the scene, and scenery can be painted by code under it (see 'look').

Load one in Initialize:
  LevelManager.LoadLevelIntoScene("levels/level1.json", entities, input, audio, LoadAssets());   needs: using GameEngine.Core.Utils;

The file lies in the levels folder of the game's own folder, such as src/MyGame/levels/level1.json. level_edit puts it there when you say level1 or levels/level1.json.

Its entities cannot be found yet in Initialize, nor can any other new one before the next tick. Find them by tag from Update, or after the first tick:
  entities.RequireEntityWithTag("exit"), entities.GetEntitiesWithTag("coin")

To set up entities as they are made, use a loader:
  var loader = LevelManager.CreateLoader(LoadAssets());
  loader.RegisterEntityHandler("player", (entity, input, audio) => { ... });
  loader.LoadLevel(LevelFile.LoadFromFile("levels/level1.json", AssetSource), entities, input, audio);

For more levels, give the scene a public int Level property and call ChangeScene(new PlayScene { Level = Level + 1 }). Unknown components, properties and value types are refused with a message that says what is allowed.

A CTransform position is the top left of the entity's CBoundingBox, in the file as in code. Only an entity without a box is placed by the middle of its sprite. level_edit's map does this sum for you: by default it puts the middle of the box on the middle of the cell. For something taller or wider than a cell, such as a door, set align to bottom (it stands on the cell's lower edge) or topLeft.
