@group(0) @binding(0) var<uniform> frame: Frame;
@group(0) @binding(1) var clampLinear: sampler;
@group(0) @binding(2) var repeatAniso: sampler;
@group(0) @binding(3) var fineHeight: texture_2d<f32>;
@group(0) @binding(4) var coarseHeight: texture_2d<f32>;
@group(0) @binding(5) var fineSurface: texture_2d<f32>;
@group(0) @binding(6) var coarseSurface: texture_2d<f32>;
@group(0) @binding(7) var detail: texture_2d<f32>;
@group(0) @binding(8) var transmittanceLut: texture_2d<f32>;
@group(0) @binding(9) var skyLut: texture_2d<f32>;
@group(0) @binding(10) var envMap: texture_2d<f32>;
@group(0) @binding(11) var irradianceMap: texture_2d<f32>;
@group(0) @binding(12) var shadowSampler: sampler_comparison;
@group(0) @binding(13) var shadowMap: texture_depth_2d_array;

@group(1) @binding(0) var baseMap: texture_2d<f32>;
@group(1) @binding(1) var ormMap: texture_2d<f32>;
@group(1) @binding(2) var normalMap: texture_2d<f32>;
@group(1) @binding(3) var emissiveMap: texture_2d<f32>;
@group(1) @binding(4) var coatMap: texture_2d<f32>;
struct Material { base: vec4f, factors: vec4f };
@group(1) @binding(5) var<uniform> material: Material;

fn toClip(local: vec3f) -> vec4f {
  if (frame.origin.w > 0.5) { return frame.naiveViewProj * vec4f(local + frame.origin.xyz, 1.0); }
  return frame.viewProj * vec4f(local - frame.camera.xyz, 1.0);
}
fn spline(map: texture_2d<f32>, size: f32, p: vec2f) -> f32 {
  let n = f32(textureDimensions(map).x);
  let q = (p / size + 0.5) * n - 0.5;
  let c = floor(q + 0.5);
  let f = q - c;
  let w0 = 0.5 * (0.5 - f) * (0.5 - f);
  let w1 = 0.75 - f * f;
  let w2 = 0.5 * (0.5 + f) * (0.5 + f);
  let wx = vec3f(w0.x, w1.x, w2.x);
  let wy = vec3f(w0.y, w1.y, w2.y);
  let m = vec2i(i32(n) - 1);
  var s = 0.0;
  for (var y = 0; y < 3; y++) {
    for (var x = 0; x < 3; x++) {
      s += wx[x] * wy[y] * textureLoad(map, clamp(vec2i(c) + vec2i(x - 1, y - 1), vec2i(0), m), 0).r;
    }
  }
  return s;
}
fn coarseWeight(p: vec2f) -> f32 { return smoothstep(3300.0, 3900.0, max(abs(p.x), abs(p.y))); }
fn terrainHeight(p: vec2f) -> f32 {
  let w = coarseWeight(p);
  var h = 0.0;
  if (w < 1.0) { h += (1.0 - w) * spline(fineHeight, FINE_SIZE, p); }
  if (w > 0.0) { h += w * spline(coarseHeight, COARSE_SIZE, p); }
  return h;
}
fn quickHeight(p: vec2f) -> f32 {
  if (max(abs(p.x), abs(p.y)) < 3600.0) {
    return textureLoad(fineHeight, vec2i((p / FINE_SIZE + 0.5) * f32(textureDimensions(fineHeight).x)), 0).r;
  }
  let n = i32(textureDimensions(coarseHeight).x);
  return textureLoad(coarseHeight, clamp(vec2i((p / COARSE_SIZE + 0.5) * f32(n)), vec2i(0), vec2i(n - 1)), 0).r;
}
fn surfaceAt(p: vec2f) -> vec4f {
  let w = coarseWeight(p);
  let a = textureSampleLevel(fineSurface, clampLinear, p / FINE_SIZE + 0.5, 0.0);
  let b = textureSampleLevel(coarseSurface, clampLinear, p / COARSE_SIZE + 0.5, 0.0);
  return mix(a, b, w);
}
fn sunlight() -> vec3f {
  let uv = transmittanceUv(GROUND_RADIUS + 0.05, frame.sun.y);
  return textureSampleLevel(transmittanceLut, clampLinear, uv, 0.0).rgb * frame.sunlight.rgb;
}
fn skyColor(dir: vec3f) -> vec3f {
  return textureSampleLevel(skyLut, clampLinear, skyUv(dir, frame.sun.xyz), 0.0).rgb * frame.sunlight.rgb;
}
fn irradiance(n: vec3f) -> vec3f {
  return textureSampleLevel(irradianceMap, clampLinear, octEncode(n), 0.0).rgb * frame.sunlight.rgb;
}
fn radiance(r: vec3f, roughness: f32) -> vec3f {
  let size = 128.0 * exp2(-floor(roughness * 5.0));
  let uv = clamp(octEncode(r), vec2f(0.5 / size), vec2f(1.0 - 0.5 / size));
  return textureSampleLevel(envMap, clampLinear, uv, roughness * 5.0).rgb * frame.sunlight.rgb;
}
fn aerial(color: vec3f, rel: vec3f) -> vec3f {
  let d = length(rel) * 0.001;
  let dir = rel / max(length(rel), 1e-3);
  let rise = max(dir.y, 0.0) * d;
  let beta = (vec3f(5.8e-3, 13.5e-3, 33.1e-3) + vec3f(1.1e-2)) * exp(-rise / 5.0);
  let t = exp(-beta * d);
  let glow = skyColor(normalize(vec3f(dir.x, max(dir.y, 0.015), dir.z)));
  return color * t + glow * (1.0 - t);
}
fn noiseRotation(pixel: vec2f) -> f32 {
  return fract(52.9829189 * fract(dot(pixel, vec2f(0.06711056, 0.00583715)))) * 2.0 * PI;
}
fn sunShadow(rel: vec3f, n: vec3f, pixel: vec2f) -> f32 {
  let z = dot(rel, frame.forward.xyz);
  if (z > frame.cascades.z) { return 1.0; }
  var c = 2;
  if (z < frame.cascades.x) { c = 0; } else if (z < frame.cascades.y) { c = 1; }
  let texel = select(select(0.32, 0.055, c == 1), 0.012, c == 0);
  let q = frame.shadow[c] * vec4f(rel + n * texel * 2.5, 1.0);
  let uv = q.xy * vec2f(0.5, -0.5) + 0.5;
  let rot = noiseRotation(pixel);
  var s = 0.0;
  for (var i = 0; i < 8; i++) {
    let r = sqrt((f32(i) + 0.5) / 8.0) * 2.2 / 2048.0;
    let a = f32(i) * 2.39996 + rot;
    s += textureSampleCompareLevel(shadowMap, shadowSampler, uv + r * vec2f(cos(a), sin(a)), c, q.z);
  }
  return mix(s / 8.0, 1.0, smoothstep(frame.cascades.z * 0.8, frame.cascades.z, z));
}
fn roadX(z: f32) -> f32 { return 70.0 * sin(z / 310.0) + 25.0 * sin(z / 121.0 + 1.0) - 21.0; }

struct Ground { albedo: vec3f, normal: vec3f, roughness: f32 };
fn ground(p: vec2f, h: f32, s: vec4f, dist: f32) -> Ground {
  var out: Ground;
  let near = textureSample(detail, repeatAniso, p / 3.1);
  let mid = textureSample(detail, repeatAniso, p / 37.0);
  let wide = textureSample(detail, repeatAniso, p / 410.0);
  let huge = textureSample(detail, repeatAniso, p / 3900.0);
  let fade = exp(-dist / 260.0);
  let bump = ((near.zw - 0.5) * 0.9 * fade + (mid.zw - 0.5) * 0.9 * exp(-dist / 2500.0) + (wide.zw - 0.5) * 0.7);
  var gradient = s.xy;
  let steep = length(gradient);
  let v = mix(0.5, near.x, fade) * 0.5 + mid.x * 0.5;
  let grass = mix(vec3f(0.050, 0.075, 0.018), vec3f(0.150, 0.140, 0.045), smoothstep(0.35, 0.65, wide.x * 0.6 + v * 0.4)) * (0.55 + 0.9 * v);
  let rock = mix(vec3f(0.105, 0.095, 0.085), vec3f(0.23, 0.21, 0.19), v * 0.6 + wide.x * 0.4);
  let forest = vec3f(0.020, 0.036, 0.013) * (0.6 + 0.9 * v);
  let sand = vec3f(0.25, 0.21, 0.15) * (0.7 + 0.5 * v);
  let snow = vec3f(0.80, 0.83, 0.87);
  let tiny = textureSample(detail, repeatAniso, p / 0.63);
  let close = exp(-dist / 22.0);
  let grit = mix(1.0, 0.45 + 1.1 * tiny.y, close);
  var c = mix(grass, forest, smoothstep(0.46, 0.56, huge.x * 0.5 + wide.x * 0.5) * smoothstep(300.0, 900.0, dist));
  let rocky = smoothstep(0.55, 0.85, steep + (wide.x - 0.5) * 0.7 + (mid.x - 0.5) * 0.4) ;
  c = mix(c, rock, max(rocky, smoothstep(600.0, 1050.0, h + (wide.x - 0.5) * 500.0)));
  c = mix(c, sand, 1.0 - smoothstep(0.6, 2.2, h + (mid.x - 0.5) * 1.6));
  c = mix(c, snow, smoothstep(1050.0, 1350.0, h + (wide.x - 0.5) * 520.0) * (1.0 - smoothstep(0.75, 1.25, steep)));
  c *= select(1.0, 0.45, h < 0.15) * grit;
  let grain = (tiny.zw - 0.5) * 1.1 * close;
  out.roughness = 0.95;
  var strength = 1.0 + rocky * 0.8;
  let e = p.x - roadX(p.y);
  let w = fwidth(e);
  if (abs(p.y) < 6000.0 && abs(e) < 12.0) {
    let half = 3.7;
    let on = 1.0 - smoothstep(half - w, half + w, abs(e));
    let shoulder = 1.0 - smoothstep(4.0, 5.6 + near.x, abs(e));
    c = mix(c, vec3f(0.16, 0.145, 0.125) * (0.6 + 0.8 * near.x) * mix(1.0, 0.35 + 1.3 * tiny.y, close), shoulder);
    var asphalt = vec3f(0.038, 0.038, 0.041) * (0.65 + 0.5 * near.y + 0.35 * mid.x) * mix(1.0, 0.7 + 0.6 * tiny.y, close);
    let dash = step(fract(p.y / 9.0), 0.45);
    let centre = (1.0 - smoothstep(0.07, 0.07 + w, abs(e))) * dash;
    let edge = 1.0 - smoothstep(0.06, 0.06 + w, abs(abs(e) - 3.35));
    asphalt = mix(asphalt, vec3f(0.62, 0.60, 0.52) * (0.6 + 0.6 * near.x), max(centre, edge) * 0.9);
    c = mix(c, asphalt, on);
    strength = mix(strength, 0.10, on);
    out.roughness = mix(0.95, 0.62, on);
    gradient = mix(gradient, vec2f(0.0), on * 0.7);
  }
  gradient += (bump + grain) * strength;
  out.albedo = c;
  out.normal = normalize(vec3f(-gradient.x, 1.0, -gradient.y));
  return out;
}

struct GridOut { @builtin(position) clip: vec4f, @location(0) local: vec3f };
fn gridVertex(vertex: u32, instance: u32) -> vec3f {
  let level = instance >> 14u;
  let chunk = (instance >> 10u) & 15u;
  let cell = instance & 1023u;
  let s = 0.5 * exp2(f32(level));
  let ij = vec2f(f32((chunk & 3u) * 32u + (cell & 31u)), f32((chunk >> 2u) * 32u + (cell >> 5u)));
  let centre = floor(frame.camera.xz / (2.0 * s) + 0.5) * 2.0 * s;
  let corner = centre + (ij - 64.0) * s;
  if (level > 0u) {
    let inner = floor(frame.camera.xz / s + 0.5) * s;
    let d = abs(corner + 0.5 * s - inner);
    if (max(d.x, d.y) < 32.0 * s) { return vec3f(0.0, 0.0, -1.0); }
  }
  var quad = array<vec2f, 6>(vec2f(0.0, 0.0), vec2f(0.0, 1.0), vec2f(1.0, 0.0), vec2f(1.0, 0.0), vec2f(0.0, 1.0), vec2f(1.0, 1.0));
  var p = corner + quad[vertex] * s;
  let d = abs(p - frame.camera.xz) / (64.0 * s);
  let morph = smoothstep(0.72, 0.94, max(d.x, d.y));
  p -= (p - floor(p / (2.0 * s)) * 2.0 * s) * morph;
  return vec3f(p.x, p.y, s);
}
@vertex fn terrainVertex(@builtin(vertex_index) v: u32, @builtin(instance_index) i: u32) -> GridOut {
  let g = gridVertex(v, i);
  var out: GridOut;
  if (g.z < 0.0) { out.clip = vec4f(0.0, 0.0, 0.0, 0.0); return out; }
  out.local = vec3f(g.x, terrainHeight(g.xy), g.y);
  out.clip = toClip(out.local);
  return out;
}
@fragment fn terrainFragment(in: GridOut) -> @location(0) vec4f {
  let rel = in.local - frame.camera.xyz;
  let dist = length(rel);
  let s = surfaceAt(in.local.xz);
  let g = ground(in.local.xz, in.local.y, s, dist);
  let shadow = min(s.z, sunShadow(rel, vec3f(0.0, 1.0, 0.0), in.clip.xy));
  let sun = frame.sun.xyz;
  var c = g.albedo * (max(dot(g.normal, sun), 0.0) / PI * shadow * sunlight() + irradiance(g.normal) * s.w);
  let v = -rel / dist;
  if (g.roughness < 0.9) { c += specular(g.normal, v, sun, g.roughness, vec3f(0.04)) * shadow * sunlight(); }
  return vec4f(aerial(c, rel), 1.0);
}

const WAVES = 7;
fn wave(i: i32) -> vec4f {
  let f = f32(i);
  let a = 0.7 + sin(f * 2.4) * 0.95;
  return vec4f(cos(a), sin(a), 2.0 * PI / (17.0 * pow(0.66, f)), 0.085 * pow(0.68, f));
}
fn waterWave(p: vec2f, dist: f32) -> vec3f {
  var h = 0.0;
  var g = vec2f(0.0);
  for (var i = 0; i < WAVES; i++) {
    let w = wave(i);
    let fade = exp(-dist * w.z / 260.0);
    let phase = dot(p, w.xy) * w.z + frame.camera.w * sqrt(9.81 * w.z);
    h += w.w * fade * sin(phase);
    g += w.xy * w.z * w.w * fade * cos(phase);
  }
  return vec3f(g, h);
}
@vertex fn waterVertex(@builtin(vertex_index) v: u32, @builtin(instance_index) i: u32) -> GridOut {
  let g = gridVertex(v, i);
  var out: GridOut;
  if (g.z < 0.0) { out.clip = vec4f(0.0, 0.0, 0.0, 0.0); return out; }
  let dist = distance(vec3f(g.x, 0.0, g.y), frame.camera.xyz);
  out.local = vec3f(g.x, WATER_LEVEL + waterWave(g.xy, dist).z, g.y);
  out.clip = toClip(out.local);
  return out;
}
@fragment fn waterFragment(in: GridOut) -> @location(0) vec4f {
  let p = in.local.xz;
  let rel = in.local - frame.camera.xyz;
  let dist = length(rel);
  let v = -rel / dist;
  let time = frame.camera.w;
  let bed = terrainHeight(p);
  let a = textureSample(detail, repeatAniso, p / 5.3 + vec2f(0.021, 0.013) * time).zw - 0.5;
  let b = textureSample(detail, repeatAniso, p / 13.7 - vec2f(0.012, 0.017) * time).zw - 0.5;
  let c = textureSample(detail, repeatAniso, p / 310.0 + vec2f(0.0009, 0.0004) * time);
  let calm = 0.35 + 1.1 * smoothstep(0.35, 0.62, c.x);
  let gradient = waterWave(p, dist).xy * calm + (a * 0.16 + b * 0.14) * calm * exp(-dist / 420.0);
  let n = normalize(vec3f(-gradient.x, 1.0, -gradient.y));
  let roughness = clamp(0.06 + 0.20 * (1.0 - exp(-dist / 1500.0)) * calm, 0.05, 0.3);
  let nv = max(dot(n, v), 0.02);
  let fresnel = 0.02 + 0.98 * pow(1.0 - nv, 5.0) / (1.0 + 2.5 * roughness);
  var r = reflect(-v, n);
  r.y = max(abs(r.y), 0.01);
  r = normalize(r);
  let s = surfaceAt(p);
  let shadow = min(s.z, sunShadow(rel, vec3f(0.0, 1.0, 0.0), in.clip.xy));
  var reflected = mix(skyColor(r), radiance(r, roughness), 0.35);
  let cloud = clouds(r);
  reflected = mix(reflected, cloud.rgb, cloud.a);
  var t = 6.0 * (0.8 + 0.4 * noiseRotation(in.clip.xy) / (2.0 * PI));
  for (var i = 0; i < 26; i++) {
    let q = in.local + r * t;
    let h = quickHeight(q.xz);
    if (h > q.y) {
      let ss = surfaceAt(q.xz);
      let hn = normalize(vec3f(-ss.x, 1.0, -ss.y));
      let steep = length(ss.xy);
      var albedo = mix(vec3f(0.055, 0.062, 0.022), vec3f(0.15, 0.135, 0.12), max(smoothstep(0.5, 0.9, steep), smoothstep(600.0, 1000.0, h)));
      albedo = mix(albedo, vec3f(0.75), smoothstep(1050.0, 1350.0, h) * (1.0 - smoothstep(0.75, 1.25, steep)));
      reflected = aerial(albedo * (max(dot(hn, frame.sun.xyz), 0.0) / PI * ss.z * sunlight() + irradiance(hn) * ss.w), q - frame.camera.xyz);
      break;
    }
    t *= 1.33;
  }
  let depth = max(WATER_LEVEL - bed, 0.0);
  let path = depth * (1.0 + 1.0 / max(refract(-v, n, 0.75).y * -1.0, 0.35));
  let absorb = exp(-vec3f(0.42, 0.115, 0.085) * path);
  let down = sunlight() * max(frame.sun.y, 0.0) / PI * shadow + irradiance(vec3f(0.0, 1.0, 0.0));
  let floorColor = vec3f(0.20, 0.17, 0.12) * down * (0.6 + 0.9 * textureSample(detail, repeatAniso, p / 4.0).x);
  let volume = vec3f(0.006, 0.030, 0.036) * down;
  var color = mix(volume, floorColor, absorb);
  color = mix(color, reflected, fresnel);
  color += specular(n, v, frame.sun.xyz, max(roughness, 0.09), vec3f(0.02)) * shadow * sunlight();
  let foam = smoothstep(0.55, 0.0, depth + 0.35 * sin(time * 0.9 + p.x * 0.35 + c.x * 14.0) * 0.5) * smoothstep(0.42, 0.62, textureSample(detail, repeatAniso, p / 2.3 + vec2f(0.02, 0.0) * time).x);
  color = mix(color, vec3f(0.55) * down, foam * 0.8);
  return vec4f(aerial(color, rel), 1.0);
}

fn clouds(dir: vec3f) -> vec4f {
  if (dir.y < 0.004) { return vec4f(0.0); }
  let up = dir.y * GROUND_RADIUS;
  let t = sqrt(up * up + 2.0 * GROUND_RADIUS * 3.4) - up;
  let p = dir.xz * t + frame.camera.xz * 0.001 + frame.camera.w * vec2f(0.012, 0.006);
  let d = cloudDensity(p);
  if (d <= 0.0) { return vec4f(0.0); }
  let sun = frame.sun.xyz;
  let toward = cloudDensity(p + sun.xz * 0.35) * 0.8 + cloudDensity(p + sun.xz * 0.9) * 0.6;
  let c = dot(dir, sun);
  let through = exp(-toward * 2.6);
  let silver = 0.25 + 1.6 * pow(max(c, 0.0), 10.0) * (1.0 - d * 0.6);
  let light = sunlight() * through * silver * 0.55 + irradiance(vec3f(0.0, 1.0, 0.0)) * (0.55 - 0.2 * d) + skyColor(vec3f(dir.x, max(dir.y, 0.05), dir.z)) * 0.3;
  let haze = exp(-t / 42.0);
  return vec4f(mix(skyColor(dir), light, haze), clamp(d * 1.5, 0.0, 0.96) * smoothstep(0.004, 0.05, dir.y) * mix(0.4, 1.0, haze));
}
fn cloudDensity(p: vec2f) -> f32 {
  let a = textureSampleLevel(detail, repeatAniso, p / 38.0 + 0.13, 0.0).x;
  let b = textureSampleLevel(detail, repeatAniso, vec2f(p.x * 0.8 - p.y * 0.6, p.x * 0.6 + p.y * 0.8) / 11.0, 0.0).x;
  let c = textureSampleLevel(detail, repeatAniso, p / 3.3, 0.0).y;
  return smoothstep(0.47, 0.80, a * 0.62 + b * 0.36 + c * 0.10);
}
struct SkyOut { @builtin(position) clip: vec4f, @location(0) ndc: vec2f };
@vertex fn skyVertex(@builtin(vertex_index) v: u32) -> SkyOut {
  var out: SkyOut;
  out.ndc = vec2f(f32((v << 1u) & 2u), f32(v & 2u)) * 2.0 - 1.0;
  out.clip = vec4f(out.ndc, 0.0, 1.0);
  return out;
}
@fragment fn skyFragment(in: SkyOut) -> @location(0) vec4f {
  let dir = normalize(frame.forward.xyz + in.ndc.x * frame.right.xyz + in.ndc.y * frame.up.xyz);
  var c = skyColor(dir);
  let d = dot(dir, frame.sun.xyz);
  c += sunlight() * 900.0 * smoothstep(0.999978, 0.999990, d) * step(0.0, dir.y);
  let k = clouds(dir);
  c = mix(c, k.rgb, k.a);
  return vec4f(min(c, vec3f(400.0)), 1.0);
}

fn specular(n: vec3f, v: vec3f, l: vec3f, roughness: f32, f0: vec3f) -> vec3f {
  let h = normalize(v + l);
  let nl = max(dot(n, l), 0.0);
  let nv = max(dot(n, v), 1e-3);
  let nh = max(dot(n, h), 0.0);
  let a = roughness * roughness;
  let k = nh * nh * (a * a - 1.0) + 1.0;
  let D = a * a / (PI * k * k);
  let V = 0.5 / (nl * sqrt(nv * nv * (1.0 - a * a) + a * a) + nv * sqrt(nl * nl * (1.0 - a * a) + a * a) + 1e-5);
  let F = f0 + (1.0 - f0) * pow(1.0 - max(dot(v, h), 0.0), 5.0);
  return D * V * F * nl;
}
fn envBrdf(f0: vec3f, roughness: f32, nv: f32) -> vec3f {
  let r = roughness * vec4f(-1.0, -0.0275, -0.572, 0.022) + vec4f(1.0, 0.0425, 1.04, -0.04);
  let a = min(r.x * r.x, exp2(-9.28 * nv)) * r.x + r.y;
  let ab = vec2f(-1.04, 1.04) * a + r.zw;
  return f0 * ab.x + ab.y;
}

struct CarOut { @builtin(position) clip: vec4f, @location(0) local: vec3f, @location(1) normal: vec3f, @location(2) uv: vec2f, @location(3) tint: f32 };
fn carPosition(position: vec3f, i: u32) -> vec3f {
  let car = frame.cars[i];
  let m = vec3f(position.x, -position.z - 9.93, position.y) * 0.0112;
  let c = cos(car.w);
  let s = sin(car.w);
  return car.xyz + vec3f(c * m.x + s * m.z, m.y, -s * m.x + c * m.z);
}
@vertex fn carVertex(@location(0) position: vec3f, @location(1) normal: vec3f, @location(2) uv: vec2f, @builtin(instance_index) i: u32) -> CarOut {
  var out: CarOut;
  out.local = carPosition(position, i);
  out.clip = toClip(out.local);
  out.normal = normalize(carPosition(position + normal, i) - out.local);
  out.uv = uv;
  out.tint = f32(i);
  return out;
}
@fragment fn carFragment(in: CarOut) -> @location(0) vec4f {
  let rel = in.local - frame.camera.xyz;
  let v = -normalize(rel);
  let base = textureSample(baseMap, repeatAniso, in.uv).rgb * material.base.rgb;
  let orm = textureSample(ormMap, repeatAniso, in.uv).rgb;
  let tn = textureSample(normalMap, repeatAniso, in.uv).xyz * 2.0 - 1.0;
  let emissive = textureSample(emissiveMap, repeatAniso, in.uv).rgb * material.base.a;
  let coat = textureSample(coatMap, repeatAniso, in.uv).r * material.factors.z;
  let dp1 = dpdx(in.local);
  let dp2 = dpdy(in.local);
  let du1 = dpdx(in.uv);
  let du2 = dpdy(in.uv);
  let ng = normalize(in.normal);
  let p1 = cross(dp2, ng);
  let p2 = cross(ng, dp1);
  let T = p1 * du1.x + p2 * du2.x;
  let B = p1 * du1.y + p2 * du2.y;
  let inv = inverseSqrt(max(max(dot(T, T), dot(B, B)), 1e-20));
  let n = normalize(T * inv * tn.x - B * inv * tn.y + ng * tn.z);
  let roughness = clamp(orm.g * material.factors.x, 0.05, 1.0);
  let metallic = orm.b * material.factors.y;
  let f0 = mix(vec3f(0.04), base, metallic);
  let diffuse = base * (1.0 - metallic);
  let sun = frame.sun.xyz;
  let shadow = sunShadow(rel, ng, in.clip.xy) * surfaceAt(in.local.xz).z;
  let light = sunlight() * shadow;
  let nv = max(dot(n, v), 1e-3);
  var c = diffuse * (max(dot(n, sun), 0.0) / PI * light + irradiance(n) * orm.r);
  c += specular(n, v, sun, roughness, f0) * light;
  c += radiance(reflect(-v, n), roughness) * envBrdf(f0, roughness, nv) * orm.r;
  let cf = (0.04 + 0.96 * pow(1.0 - max(dot(ng, v), 0.0), 5.0)) * coat;
  c = c * (1.0 - cf) + radiance(reflect(-v, ng), 0.04) * cf + specular(ng, v, sun, 0.09, vec3f(0.04)) * coat * light;
  return vec4f(aerial(c + emissive * 6.0, rel), 1.0);
}

struct GrassOut { @builtin(position) clip: vec4f, @location(0) local: vec3f, @location(1) color: vec3f, @location(2) normal: vec3f };
@vertex fn grassVertex(@builtin(vertex_index) v: u32, @builtin(instance_index) i: u32) -> GrassOut {
  var out: GrassOut;
  out.clip = vec4f(0.0);
  let spacing = 0.30;
  let cell = vec2i(floor(frame.camera.xz / spacing)) + vec2i(i32(i & 255u) - 128, i32(i >> 8u) - 128);
  let blade = v / 3u;
  let r1 = hash2(cell * 3 + vec2i(i32(blade) * 7919, 11));
  let r2 = hash2(cell * 3 + vec2i(17, i32(blade) * 6133));
  let r3 = hash2(cell * 3 + vec2i(i32(blade) * 131, 313));
  let p = (vec2f(cell) + vec2f(r1, r2)) * spacing;
  let away = p - frame.camera.xz;
  let dist = length(away);
  if (dot(away, frame.forward.xz) < -1.0 || dist > 38.0) { return out; }
  let patchy = textureSampleLevel(detail, repeatAniso, p / 11.0, 0.0).x;
  let road = abs(p.x - roadX(p.y));
  if (road < 5.0 + patchy * 2.2 || patchy + r3 * 0.35 < 0.42) { return out; }
  let h = terrainHeight(p);
  if (h < 1.6 + patchy) { return out; }
  let size = (0.14 + 0.30 * r3 * patchy * 1.6) * (1.0 - smoothstep(24.0, 38.0, dist)) * smoothstep(4.8, 9.0, road);
  let angle = r1 * 40.0;
  let across = vec2f(cos(angle), sin(angle));
  let wind = 0.12 * sin(frame.camera.w * 2.1 + p.x * 0.5 + p.y * 0.3) + 0.25 * (r2 - 0.5);
  let corner = v % 3u;
  var local = vec3f(p.x, h - 0.02, p.y);
  let width = 0.010 + 0.0009 * dist;
  if (corner == 2u) { local += vec3f(across.y * 0.35 + wind, 1.0, -across.x * 0.35 + wind * 0.6) * size; }
  else { let s = select(-width, width, corner == 1u); local += vec3f(across.x * s, 0.0, across.y * s); }
  let wide = textureSampleLevel(detail, repeatAniso, p / 410.0, 0.0).x;
  let tone = mix(vec3f(0.060, 0.092, 0.022), vec3f(0.185, 0.170, 0.058), clamp(smoothstep(0.35, 0.65, wide * 0.6 + patchy * 0.4) + (r3 - 0.5) * 0.4, 0.0, 1.0));
  out.local = local;
  out.color = tone * select(0.45, 1.35, corner == 2u);
  out.normal = normalize(vec3f(across.y * 0.3, 1.0, -across.x * 0.3));
  out.clip = toClip(local);
  return out;
}
@fragment fn grassFragment(in: GrassOut) -> @location(0) vec4f {
  let rel = in.local - frame.camera.xyz;
  let sun = frame.sun.xyz;
  let shadow = min(surfaceAt(in.local.xz).z, sunShadow(rel, vec3f(0.0, 1.0, 0.0), in.clip.xy));
  let through = pow(max(dot(normalize(rel), sun), 0.0), 4.0) * 0.5;
  let c = in.color * ((max(dot(in.normal, sun), 0.0) / PI + through) * shadow * sunlight() + irradiance(in.normal) * 0.9);
  return vec4f(aerial(c, rel), 1.0);
}

struct TreeOut { @builtin(position) clip: vec4f, @location(0) local: vec3f, @location(1) normal: vec3f, @location(2) shade: vec2f };
fn treePosition(position: vec4f, root: vec4f, seed: f32) -> vec3f {
  let a = seed * 6.283;
  let q = vec3f(cos(a) * position.x + sin(a) * position.z, position.y, -sin(a) * position.x + cos(a) * position.z);
  let sway = sin(frame.camera.w * 1.3 + seed * 40.0) * 0.012 * position.y * position.y;
  return root.xyz + (q * vec3f(1.0, 1.0 + seed * 0.35, 1.0) + vec3f(sway, 0.0, sway * 0.5)) * root.w;
}
@vertex fn treeVertex(@location(0) position: vec4f, @location(1) normal: vec4f, @location(2) root: vec4f, @location(3) seed: vec4f) -> TreeOut {
  var out: TreeOut;
  out.local = treePosition(position, root, seed.x);
  let a = seed.x * 6.283;
  out.normal = vec3f(cos(a) * normal.x + sin(a) * normal.z, normal.y, -sin(a) * normal.x + cos(a) * normal.z);
  out.shade = vec2f(position.w, seed.x);
  out.clip = toClip(out.local);
  return out;
}
@fragment fn treeFragment(in: TreeOut) -> @location(0) vec4f {
  let rel = in.local - frame.camera.xyz;
  let dist = length(rel);
  let d = textureSample(detail, repeatAniso, vec2f(in.local.x + in.local.z, in.local.y) / 1.7);
  let n = normalize(in.normal + vec3f(d.z - 0.5, d.x - 0.5, d.w - 0.5) * 0.8 * exp(-dist / 200.0));
  var albedo = mix(vec3f(0.028, 0.058, 0.020), vec3f(0.085, 0.105, 0.030), in.shade.y * 0.7 + d.x * 0.5);
  if (in.shade.x < 0.0) { albedo = vec3f(0.055, 0.038, 0.026); }
  let occlusion = 0.15 + 0.95 * abs(in.shade.x);
  let sun = frame.sun.xyz;
  let wrap = max((dot(n, sun) + 0.35) / 1.35, 0.0);
  let shadow = min(surfaceAt(in.local.xz).z, sunShadow(rel, vec3f(0.0), in.clip.xy));
  let back = pow(max(dot(rel / dist, sun), 0.0), 6.0) * 0.6;
  let c = albedo * ((wrap / PI + back) * shadow * sunlight() * occlusion + irradiance(n) * occlusion);
  return vec4f(aerial(c, rel), 1.0);
}
