struct Map { size: f32, sunX: f32, sunY: f32, sunZ: f32 };
@group(0) @binding(0) var<uniform> map: Map;
@group(0) @binding(1) var heightOut: texture_storage_2d<r32float, write>;
@group(0) @binding(2) var heightIn: texture_2d<f32>;
@group(0) @binding(3) var surfaceOut: texture_storage_2d<rgba16float, write>;
@group(0) @binding(4) var detailOut: texture_storage_2d<rgba8unorm, write>;
@group(0) @binding(5) var detailIn: texture_2d<f32>;

fn fbm(p: vec2f, octaves: i32) -> f32 {
  var q = p;
  var a = 0.5;
  var s = 0.0;
  for (var i = 0; i < octaves; i++) {
    s += a * (valueNoise(q) * 2.0 - 1.0);
    q = mat2x2f(1.6, 1.2, -1.2, 1.6) * q + 17.3;
    a *= 0.5;
  }
  return s;
}
fn ridged(p: vec2f, octaves: i32) -> f32 {
  var q = p;
  var a = 0.5;
  var s = 0.0;
  var w = 1.0;
  for (var i = 0; i < octaves; i++) {
    var n = 1.0 - abs(valueNoise(q) * 2.0 - 1.0);
    n = n * n * w;
    w = clamp(n * 1.8, 0.0, 1.0);
    s += a * n;
    q = mat2x2f(1.62, 1.18, -1.18, 1.62) * q + 31.7;
    a *= 0.5;
  }
  return s;
}
fn roadX(z: f32) -> f32 { return 70.0 * sin(z / 310.0) + 25.0 * sin(z / 121.0 + 1.0) - 21.0; }
fn roadHeight(z: f32) -> f32 { return 5.0 + 1.6 * sin(z / 190.0); }
fn landHeight(p: vec2f) -> f32 {
  let x = p.x - roadX(clamp(p.y, -6000.0, 6000.0)) + 260.0 * fbm(p / 1700.0 + 3.0, 4) * smoothstep(60.0, 900.0, abs(p.x));
  let left = smoothstep(-22.0, -130.0, x);
  let far = smoothstep(-1500.0, -4200.0, x);
  let right = smoothstep(120.0, 3600.0, x);
  let rough = fbm(p / 420.0, 7);
  var h = 5.5 + 2.2 * fbm(p / 130.0, 5) + rough * 22.0 * smoothstep(20.0, 600.0, x);
  h = mix(h, -16.0 + 7.0 * rough, left);
  let peaks = ridged(p / 5200.0 + vec2f(4.2, 1.7), 9);
  let range = 0.45 + 0.75 * smoothstep(0.3, 0.7, valueNoise(p / 21000.0 + 5.0));
  h = mix(h, 40.0 + peaks * 2700.0 * range, far);
  h = mix(h, 40.0 + peaks * 1700.0 * range, right * right);
  return h;
}
fn height(p: vec2f) -> f32 {
  let h = landHeight(p);
  let d = abs(p.x - roadX(p.y));
  let along = 1.0 - smoothstep(5000.0, 6000.0, abs(p.y));
  let road = 1.0 - smoothstep(6.0, 26.0, d);
  return mix(h, roadHeight(p.y), road * along);
}
@compute @workgroup_size(8, 8) fn heightMain(@builtin(global_invocation_id) id: vec3u) {
  let size = f32(textureDimensions(heightOut).x);
  let p = (vec2f(id.xy) + 0.5) / size * map.size - map.size * 0.5;
  textureStore(heightOut, id.xy, vec4f(height(p), 0.0, 0.0, 0.0));
}
fn at(p: vec2i) -> f32 {
  let m = vec2i(textureDimensions(heightIn)) - 1;
  return textureLoad(heightIn, clamp(p, vec2i(0), m), 0).r;
}
fn bilinear(p: vec2f) -> f32 {
  let i = vec2i(floor(p));
  let f = fract(p);
  return mix(mix(at(i), at(i + vec2i(1, 0)), f.x), mix(at(i + vec2i(0, 1)), at(i + vec2i(1, 1)), f.x), f.y);
}
@compute @workgroup_size(8, 8) fn surfaceMain(@builtin(global_invocation_id) id: vec3u) {
  let size = f32(textureDimensions(heightIn).x);
  let texel = map.size / size;
  let p = vec2i(id.xy);
  let dx = (at(p + vec2i(1, 0)) - at(p - vec2i(1, 0))) / (2.0 * texel);
  let dz = (at(p + vec2i(0, 1)) - at(p - vec2i(0, 1))) / (2.0 * texel);
  let sun = vec3f(map.sunX, map.sunY, map.sunZ);
  let slope = sun.y / length(sun.xz);
  let dir = normalize(sun.xz);
  let h0 = at(p) + texel * 0.15;
  var lit = 1.0;
  var t = 1.5;
  for (var i = 0; i < 160; i++) {
    let h = h0 + t * texel * slope;
    if (h > 3200.0) { break; }
    let c = h - bilinear(vec2f(p) + dir * t);
    lit = min(lit, 0.5 + 0.5 * c / (t * texel * 0.02));
    if (lit < 0.0) { break; }
    t += max(1.0, t * 0.035);
  }
  var open = 0.0;
  for (var i = 0; i < 8; i++) {
    let a = f32(i) * PI * 0.25;
    let d = vec2f(cos(a), sin(a));
    var m = 0.0;
    for (var k = 1; k <= 6; k++) {
      let s = f32(k * k);
      m = max(m, (bilinear(vec2f(p) + d * s) - at(p)) / (s * texel));
    }
    open += 1.0 - m / sqrt(1.0 + m * m);
  }
  textureStore(surfaceOut, id.xy, vec4f(dx, dz, smoothstep(0.0, 1.0, lit), open / 8.0));
}
fn tileNoise(p: vec2f, period: i32) -> f32 {
  let i = vec2i(floor(p));
  let f = fract(p);
  let u = f * f * (3.0 - 2.0 * f);
  let a = ((i % period) + period) % period;
  let b = (a + 1) % period;
  return mix(mix(hash2(a), hash2(vec2i(b.x, a.y)), u.x), mix(hash2(vec2i(a.x, b.y)), hash2(b), u.x), u.y);
}
fn tileFbm(uv: vec2f, base: i32, octaves: i32) -> f32 {
  var s = 0.0;
  var a = 0.5;
  var n = base;
  for (var i = 0; i < octaves; i++) {
    s += a * tileNoise(uv * f32(n) + f32(i) * 0.37, n);
    n *= 2;
    a *= 0.5;
  }
  return s;
}
@compute @workgroup_size(8, 8) fn detailMain(@builtin(global_invocation_id) id: vec3u) {
  let size = f32(textureDimensions(detailOut).x);
  let uv = (vec2f(id.xy) + 0.5) / size;
  let e = 1.0 / size;
  let h = tileFbm(uv, 8, 6);
  let n = vec2f(tileFbm(uv + vec2f(e, 0.0), 8, 6) - h, tileFbm(uv + vec2f(0.0, e), 8, 6) - h) * size / 40.0;
  textureStore(detailOut, id.xy, vec4f(h, tileFbm(uv, 64, 3), clamp(n * 0.5 + 0.5, vec2f(0.0), vec2f(1.0))));
}
@compute @workgroup_size(8, 8) fn mipMain(@builtin(global_invocation_id) id: vec3u) {
  if (any(id.xy >= textureDimensions(detailOut))) { return; }
  let p = vec2i(id.xy) * 2;
  let c = textureLoad(detailIn, p, 0) + textureLoad(detailIn, p + vec2i(1, 0), 0) + textureLoad(detailIn, p + vec2i(0, 1), 0) + textureLoad(detailIn, p + vec2i(1, 1), 0);
  textureStore(detailOut, id.xy, c * 0.25);
}
