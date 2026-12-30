A level is JSON: metadata and a list of entities, each with a tag and components. It holds what a designer places: walls, pickups, spawn points. Behaviour stays in the scene.

Load one in Initialize:
  LevelManager.LoadLevelIntoScene("levels/level1.json", entities, input, audio, LoadAssets());   needs: using GameEngine.Core.Utils;

Then find its entities by tag, from Update or after the first tick:
  entities.RequireEntityWithTag("exit"), entities.GetEntitiesWithTag("coin")

To set up entities as they are made, use a loader:
  var loader = LevelManager.CreateLoader(LoadAssets());
  loader.RegisterEntityHandler("player", (entity, input, audio) => { ... });
  loader.LoadLevel(LevelFile.LoadFromFile("levels/level1.json", AssetSource), entities, input, audio);

For more levels, give the scene a public int Level property and call ChangeScene(new PlayScene { Level = Level + 1 }). Unknown components, properties and value types are refused with a message that says what is allowed.
