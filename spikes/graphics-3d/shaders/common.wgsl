diagnostic(off, derivative_uniformity);
struct Frame {
  viewProj: mat4x4f,
  naiveViewProj: mat4x4f,
  shadow: array<mat4x4f, 3>,
  right: vec4f,
  up: vec4f,
  forward: vec4f,
  cascades: vec4f,
  camera: vec4f,
  origin: vec4f,
  sun: vec4f,
  sunlight: vec4f,
  viewport: vec4f,
  cars: array<vec4f, 4>,
};
const PI = 3.14159265359;
const GROUND_RADIUS = 6360.0;
const TOP_RADIUS = 6460.0;
const FINE_SIZE = 8192.0;
const COARSE_SIZE = 102400.0;
const WATER_LEVEL = 0.0;

fn hash2(p: vec2i) -> f32 {
  var h = (u32(p.x) * 0x9E3779B1u) ^ (u32(p.y) * 0x85EBCA77u);
  h = (h ^ (h >> 15u)) * 0x2C1B3C6Du;
  h = (h ^ (h >> 12u)) * 0x297A2D39u;
  return f32(h ^ (h >> 15u)) / 4294967295.0;
}
fn valueNoise(p: vec2f) -> f32 {
  let i = vec2i(floor(p));
  let f = fract(p);
  let u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
  return mix(mix(hash2(i), hash2(i + vec2i(1, 0)), u.x), mix(hash2(i + vec2i(0, 1)), hash2(i + vec2i(1, 1)), u.x), u.y);
}
fn octEncode(d: vec3f) -> vec2f {
  let n = d / (abs(d.x) + abs(d.y) + abs(d.z));
  var p = n.xz;
  if (n.y < 0.0) { p = (1.0 - abs(n.zx)) * select(vec2f(-1.0), vec2f(1.0), n.xz >= vec2f(0.0)); }
  return p * 0.5 + 0.5;
}
fn octDecode(uv: vec2f) -> vec3f {
  let p = uv * 2.0 - 1.0;
  var n = vec3f(p.x, 1.0 - abs(p.x) - abs(p.y), p.y);
  let t = max(-n.y, 0.0);
  n.x += select(t, -t, n.x >= 0.0);
  n.z += select(t, -t, n.z >= 0.0);
  return normalize(n);
}
fn transmittanceUv(r: f32, mu: f32) -> vec2f {
  let H = sqrt(TOP_RADIUS * TOP_RADIUS - GROUND_RADIUS * GROUND_RADIUS);
  let rho = sqrt(max(r * r - GROUND_RADIUS * GROUND_RADIUS, 0.0));
  let d = max(-r * mu + sqrt(max(r * r * (mu * mu - 1.0) + TOP_RADIUS * TOP_RADIUS, 0.0)), 0.0);
  let dMin = TOP_RADIUS - r;
  return vec2f((d - dMin) / (rho + H - dMin), rho / H);
}
fn skyUv(dir: vec3f, sun: vec3f) -> vec2f {
  let l = asin(clamp(dir.y, -1.0, 1.0));
  let v = 0.5 + 0.5 * sign(l) * sqrt(abs(l) / (PI * 0.5));
  let a = dir.xz / max(length(dir.xz), 1e-5);
  let s = sun.xz / max(length(sun.xz), 1e-5);
  let c = clamp(dot(a, s), -1.0, 1.0);
  return vec2f(acos(c) / PI, v);
}
fn hammersley(i: u32, n: u32) -> vec2f {
  return vec2f(f32(i) / f32(n), f32(reverseBits(i)) * 2.3283064365386963e-10);
}
fn basis(n: vec3f) -> mat3x3f {
  let s = select(-1.0, 1.0, n.z >= 0.0);
  let a = -1.0 / (s + n.z);
  let b = n.x * n.y * a;
  return mat3x3f(vec3f(1.0 + s * n.x * n.x * a, s * b, -s * n.x), vec3f(b, s + n.y * n.y * a, -n.y), n);
}
