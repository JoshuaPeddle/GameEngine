assets.json sits beside the game project and names every file the game may use:

{
  "$schema": "./assets.schema.json",
  "textures": { "TexPlayer": "images/player.png" },
  "animations": { "Player": { "texture": "TexPlayer", "frames": 4, "frameDelayMs": 120 } },
  "sounds": { "Hit": "sounds/hit.wav" }
}

Paths are below the assets folder and case matters. Entities draw animations, not textures, so a still image is an animation with 1 frame. Frames are read left to right from one horizontal strip and loop forever.

In a scene:
  var assets = LoadAssets();                                           in every Initialize; the engine owns it
  new CAnimation(assets.GetAnimation("Player"))                       at its own size
  new CAnimation(assets.GetAnimation("Player", new Vec2(192, 48)))    scaled; the size is of the whole strip, so 4 frames of 48x48
  Audio?.Play("Hit", SoundType.SoundEffect);
  Audio?.Play("Theme", SoundType.BGM);                                 loops

An animation that is not in assets.json throws and names the closest one. A sound that is not is skipped without a word.

Every version of a new game plays sound: WAV, OGG and MP3 on the desktop, WAV and OGG on Android, WAV and M4A on iOS and in every browser. WAV works everywhere. Audio is null only where a host has none, such as tests, so write Audio?.Play. Browsers stay silent until the player first clicks or presses a key.

Images can also be drawn in code: make an SKBitmap with an SKCanvas and use new CAnimation(new Animation(bitmap, 1, 0)). Keep such bitmaps for as long as the game runs.
