A level is JSON: metadata and a list of entities, each with a tag and components. It holds what a designer places: walls, pickups, spawn points. Behaviour stays in the scene.

Load one in Initialize:
  LevelManager.LoadLevelIntoScene("levels/level1.json", entities, input, audio, assets);

Then find its entities by tag, from Update or after the first tick:
  entities.GetEntityWithTag("exit"), entities.GetEntitiesWithTag("coin")

To set up entities as they are made, use a loader:
  var loader = LevelManager.CreateLoader(assets);
  loader.RegisterEntityHandler("player", (entity, input, audio) => { ... });
  loader.LoadLevel(LevelFile.LoadFromFile("levels/level1.json", AssetSource), entities, input, audio);

For more levels, keep a number in the scene and call resetScene(new PlayScene(level + 1)), giving the scene a parameterless constructor as well. Unknown components, properties and value types are refused with a message that says what is allowed.
