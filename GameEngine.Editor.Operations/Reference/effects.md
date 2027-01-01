All of this needs: using GameEngine.Core.Effects;

Camera response, through the scene's Engine:
  Engine!.CameraEffects.Shake(8, 0.25);        amplitude in pixels, seconds
  Engine!.CameraEffects.ZoomPunch(0.08, 0.2);
  Engine!.CameraEffects.HitStop(0.06);         freezes for a moment

Light: a CLight on an entity, and RenderOptions.Darkness for how dark it is elsewhere. See 'look'.

Following the player: give an entity tagged "camera" a CCamera and set its Position in Update. MinX, MaxX, MinY and MaxY keep it inside the level.

Sparks in one line: systems.Get<ParticleSystem>().Burst(at, 12, SKColors.Gold, speed: 80, seconds: .5f, isGlowing: true), and Stream(at, perSecond: 9, color) for embers or smoke that keep coming.

Particles with a picture of their own: make a ParticleEmitter from ParticleOptions, add it to systems.Get<ParticleSystem>(), set its Position to where it should appear, and then call Burst(count) or set Rate. Without a Position it bursts in the top left corner, and without Burst or Rate it draws nothing, both without a word. Texture and Region are required: draw a small soft white dot once and tint it with the options' colours. See the types ParticleOptions, ParticleEmitter and ParticleSystem.

Background and full-screen looks are SkSL shaders in RenderEffects:
  Engine!.RenderOptions.Effects = new RenderEffects { Background = new RuntimeShader(source, SKColors.Navy) };
A shader can declare the uniforms time, resolution and camera:
  uniform float time; uniform float2 resolution;
  half4 main(float2 p) { return half4(p.x / resolution.x, 0.2, 0.4, 1); }
If it does not compile, the fallback colour is drawn and RuntimeShader.Error says why. Make shaders once, not every tick.

Many identical sprites: entities.CreateSpriteBatch draws thousands in one call. See SpriteBatch.
