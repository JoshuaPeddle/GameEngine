assets.json sits beside the game project and names every file the game may use:

{
  "$schema": "./assets.schema.json",
  "textures": { "TexPlayer": "images/player.png" },
  "animations": { "Player": { "texture": "TexPlayer", "frames": 4, "frameDelayMs": 120 } },
  "sounds": { "Hit": "sounds/hit.wav" }
}

Paths are below the assets folder and case matters. Entities draw animations, not textures, so a still image is an animation with 1 frame. Frames are read left to right from one horizontal strip and loop forever.

In a scene:
  assets ??= new Assets(AssetManifest.DefaultFileName, AssetSource);
  new CAnimation(assets.GetAnimation("Player"))                       at its own size
  new CAnimation(assets.GetAnimation("Player", new Vec2(192, 48)))    scaled; the size is of the whole strip, so 4 frames of 48x48
  audio?.Play("Hit", SoundType.SoundEffect);
  audio?.Play("Theme", SoundType.BGM);                                 loops

audio is null when a host has no sound, and the template's platform projects do not register a sound backend, so test for null and never depend on it. Desktop sound comes from the package GameEngine.Audio.Sdl, already in the project's engine-packages: reference it from the desktop project and set AudioBackends.Factory = GameEngine.Audio.Sdl.SdlAudioBackend.Create before the app starts. Windows then has sound; a Mac or Linux player also needs SDL2_mixer installed, and hears nothing without it. While playing here, sounds are not heard but are listed with the tick they were asked for.

Images can also be drawn in code: make an SKBitmap with an SKCanvas and use new CAnimation(new Animation(bitmap, 1, 0)). Keep such bitmaps for as long as the game runs.
