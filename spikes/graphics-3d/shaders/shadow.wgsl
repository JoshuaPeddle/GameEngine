@group(0) @binding(0) var<uniform> frame: Frame;
@group(0) @binding(1) var<uniform> cascade: vec4u;
fn carPosition(position: vec3f, i: u32) -> vec3f {
  let car = frame.cars[i];
  let m = vec3f(position.x, -position.z - 9.93, position.y) * 0.0112;
  let c = cos(car.w);
  let s = sin(car.w);
  return car.xyz + vec3f(c * m.x + s * m.z, m.y, -s * m.x + c * m.z);
}
@vertex fn carShadow(@location(0) position: vec3f, @builtin(instance_index) i: u32) -> @builtin(position) vec4f {
  return frame.shadow[cascade.x] * vec4f(carPosition(position, i) - frame.camera.xyz, 1.0);
}
@vertex fn treeShadow(@location(0) position: vec4f, @location(2) root: vec4f, @location(3) seed: vec4f) -> @builtin(position) vec4f {
  let a = seed.x * 6.283;
  let q = vec3f(cos(a) * position.x + sin(a) * position.z, position.y, -sin(a) * position.x + cos(a) * position.z);
  let sway = sin(frame.camera.w * 1.3 + seed.x * 40.0) * 0.012 * position.y * position.y;
  let p = root.xyz + (q * vec3f(1.0, 1.0 + seed.x * 0.35, 1.0) + vec3f(sway, 0.0, sway * 0.5)) * root.w;
  return frame.shadow[cascade.x] * vec4f(p - frame.camera.xyz, 1.0);
}
