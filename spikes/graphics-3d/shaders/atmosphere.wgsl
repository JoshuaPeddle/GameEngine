struct Sky { sun: vec4f };
@group(0) @binding(0) var<uniform> sky: Sky;
@group(0) @binding(1) var transOut: texture_storage_2d<rgba16float, write>;
@group(0) @binding(2) var transIn: texture_2d<f32>;
@group(0) @binding(3) var lin: sampler;
@group(0) @binding(4) var multiOut: texture_storage_2d<rgba16float, write>;
@group(0) @binding(5) var multiIn: texture_2d<f32>;
@group(0) @binding(6) var viewOut: texture_storage_2d<rgba16float, write>;
@group(0) @binding(7) var viewIn: texture_2d<f32>;
@group(0) @binding(8) var envOut: texture_storage_2d<rgba16float, write>;
@group(0) @binding(9) var envIn: texture_2d<f32>;
struct Level { roughness: f32, size: f32, diffuse: f32, pad: f32 };
@group(0) @binding(10) var<uniform> level: Level;

struct Medium { scatterR: vec3f, scatterM: f32, extinction: vec3f };
fn medium(h: f32) -> Medium {
  let r = exp(-h / 8.0);
  let m = exp(-h / 1.2) * 1.6;
  let o = max(0.0, 1.0 - abs(h - 25.0) / 15.0);
  var out: Medium;
  out.scatterR = vec3f(5.802e-3, 13.558e-3, 33.1e-3) * r;
  out.scatterM = 3.996e-3 * m;
  out.extinction = out.scatterR + vec3f(4.44e-3 * m) + vec3f(0.65e-3, 1.881e-3, 0.085e-3) * o;
  return out;
}
fn topDistance(r: f32, mu: f32) -> f32 {
  return max(0.0, -r * mu + sqrt(max(0.0, r * r * (mu * mu - 1.0) + TOP_RADIUS * TOP_RADIUS)));
}
fn groundDistance(r: f32, mu: f32) -> f32 {
  let d = r * r * (mu * mu - 1.0) + GROUND_RADIUS * GROUND_RADIUS;
  if (d < 0.0 || mu >= 0.0) { return -1.0; }
  return -r * mu - sqrt(d);
}
fn phaseR(c: f32) -> f32 { return 3.0 / (16.0 * PI) * (1.0 + c * c); }
fn phaseM(c: f32) -> f32 {
  let g = 0.8;
  return 3.0 / (8.0 * PI) * (1.0 - g * g) * (1.0 + c * c) / ((2.0 + g * g) * pow(1.0 + g * g - 2.0 * g * c, 1.5));
}
fn transmittance(r: f32, mu: f32) -> vec3f {
  if (groundDistance(r, mu) > 0.0) { return vec3f(0.0); }
  return textureSampleLevel(transIn, lin, transmittanceUv(r, mu), 0.0).rgb;
}
@compute @workgroup_size(8, 8) fn transmittanceMain(@builtin(global_invocation_id) id: vec3u) {
  let size = vec2f(textureDimensions(transOut));
  let uv = (vec2f(id.xy) + 0.5) / size;
  let H = sqrt(TOP_RADIUS * TOP_RADIUS - GROUND_RADIUS * GROUND_RADIUS);
  let rho = H * uv.y;
  let r = sqrt(rho * rho + GROUND_RADIUS * GROUND_RADIUS);
  let d = TOP_RADIUS - r + uv.x * (rho + H - TOP_RADIUS + r);
  var mu = 1.0;
  if (d > 0.0) { mu = clamp((H * H - rho * rho - d * d) / (2.0 * r * d), -1.0, 1.0); }
  let step = d / 48.0;
  var depth = vec3f(0.0);
  for (var i = 0; i < 48; i++) {
    let t = (f32(i) + 0.5) * step;
    depth += medium(sqrt(r * r + t * t + 2.0 * r * mu * t) - GROUND_RADIUS).extinction * step;
  }
  textureStore(transOut, id.xy, vec4f(exp(-depth), 1.0));
}
@compute @workgroup_size(8, 8) fn multiMain(@builtin(global_invocation_id) id: vec3u) {
  let size = vec2f(textureDimensions(multiOut));
  let uv = (vec2f(id.xy) + 0.5) / size;
  let sunMu = uv.x * 2.0 - 1.0;
  let r = mix(GROUND_RADIUS + 0.01, TOP_RADIUS - 0.01, uv.y);
  let sunDir = vec3f(sqrt(max(0.0, 1.0 - sunMu * sunMu)), sunMu, 0.0);
  var light = vec3f(0.0);
  var transfer = vec3f(0.0);
  for (var i = 0u; i < 64u; i++) {
    let xi = hammersley(i, 64u);
    let y = 1.0 - 2.0 * xi.x;
    let s = sqrt(max(0.0, 1.0 - y * y));
    let dir = vec3f(s * cos(2.0 * PI * xi.y), y, s * sin(2.0 * PI * xi.y));
    let ground = groundDistance(r, dir.y);
    let far = select(ground, topDistance(r, dir.y), ground < 0.0);
    let step = far / 20.0;
    var through = vec3f(1.0);
    for (var k = 0; k < 20; k++) {
      let t = (f32(k) + 0.5) * step;
      let p = vec3f(0.0, r, 0.0) + dir * t;
      let pr = length(p);
      let m = medium(pr - GROUND_RADIUS);
      let st = exp(-m.extinction * step);
      let scatter = m.scatterR + vec3f(m.scatterM);
      let part = (1.0 - st) / m.extinction;
      light += through * scatter * transmittance(pr, dot(p, sunDir) / pr) * part / (4.0 * PI) / 64.0;
      transfer += through * scatter * part / 64.0;
      through *= st;
    }
    if (ground > 0.0) {
      let p = normalize(vec3f(0.0, r, 0.0) + dir * ground);
      let c = max(dot(p, sunDir), 0.0);
      light += through * transmittance(GROUND_RADIUS + 0.01, dot(p, sunDir)) * c * 0.2 / PI / 64.0;
    }
  }
  textureStore(multiOut, id.xy, vec4f(light / (1.0 - min(transfer, vec3f(0.95))), 1.0));
}
fn scatter(origin: vec3f, dir: vec3f, steps: i32) -> vec3f {
  let r = length(origin);
  let ground = groundDistance(r, dir.y);
  let far = select(ground, topDistance(r, dir.y), ground < 0.0);
  let sun = sky.sun.xyz;
  let c = dot(dir, sun);
  var through = vec3f(1.0);
  var light = vec3f(0.0);
  var last = 0.0;
  for (var i = 0; i < steps; i++) {
    let e = (f32(i) + 1.0) / f32(steps);
    let next = far * e * e;
    let step = next - last;
    let p = origin + dir * (last + step * 0.5);
    last = next;
    let pr = length(p);
    let m = medium(pr - GROUND_RADIUS);
    let st = exp(-m.extinction * step);
    let sunMu = dot(p, sun) / pr;
    let ms = textureSampleLevel(multiIn, lin, vec2f(sunMu * 0.5 + 0.5, (pr - GROUND_RADIUS) / (TOP_RADIUS - GROUND_RADIUS)), 0.0).rgb;
    let s = transmittance(pr, sunMu) * (m.scatterR * phaseR(c) + vec3f(m.scatterM * phaseM(c))) + ms * (m.scatterR + vec3f(m.scatterM));
    light += through * s * (1.0 - st) / m.extinction;
    through *= st;
  }
  return light;
}
@compute @workgroup_size(8, 8) fn viewMain(@builtin(global_invocation_id) id: vec3u) {
  let uv = (vec2f(id.xy) + 0.5) / vec2f(textureDimensions(viewOut));
  let q = uv.y * 2.0 - 1.0;
  let elevation = sign(q) * q * q * PI * 0.5;
  let azimuth = uv.x * PI;
  let s = normalize(vec2f(sky.sun.x, sky.sun.z));
  let a = vec2f(s.x * cos(azimuth) - s.y * sin(azimuth), s.x * sin(azimuth) + s.y * cos(azimuth));
  let dir = vec3f(a.x * cos(elevation), sin(elevation), a.y * cos(elevation));
  let light = scatter(vec3f(0.0, GROUND_RADIUS + 0.05 + sky.sun.w * 0.001, 0.0), dir, 32);
  textureStore(viewOut, id.xy, vec4f(light, 1.0));
}
@compute @workgroup_size(8, 8) fn envMain(@builtin(global_invocation_id) id: vec3u) {
  let dir = octDecode((vec2f(id.xy) + 0.5) / vec2f(textureDimensions(envOut)));
  var c = textureSampleLevel(viewIn, lin, skyUv(vec3f(dir.x, max(dir.y, 0.01), dir.z), sky.sun.xyz), 0.0).rgb;
  if (dir.y < 0.0) {
    let up = textureSampleLevel(viewIn, lin, skyUv(vec3f(0.0, 1.0, 0.0), sky.sun.xyz), 0.0).rgb;
    let sun = transmittance(GROUND_RADIUS + 0.05, sky.sun.y) * max(sky.sun.y, 0.0) / PI;
    c = mix(c, (up * 1.5 + sun) * vec3f(0.13, 0.13, 0.07), smoothstep(0.0, 0.15, -dir.y));
  }
  textureStore(envOut, id.xy, vec4f(c, 1.0));
}
@compute @workgroup_size(8, 8) fn filterMain(@builtin(global_invocation_id) id: vec3u) {
  if (f32(max(id.x, id.y)) >= level.size) { return; }
  let n = octDecode((vec2f(id.xy) + 0.5) / level.size);
  let frame = basis(n);
  var sum = vec3f(0.0);
  var weight = 0.0;
  let count = select(96u, 512u, level.diffuse > 0.5);
  let a = level.roughness * level.roughness;
  for (var i = 0u; i < count; i++) {
    let xi = hammersley(i, count);
    let phi = 2.0 * PI * xi.y;
    if (level.diffuse > 0.5) {
      let s = sqrt(xi.x);
      let l = frame * vec3f(s * cos(phi), s * sin(phi), sqrt(1.0 - xi.x));
      sum += textureSampleLevel(envIn, lin, octEncode(l), 0.0).rgb;
      weight += 1.0;
    } else {
      let c = sqrt((1.0 - xi.x) / (1.0 + (a * a - 1.0) * xi.x));
      let s = sqrt(1.0 - c * c);
      let h = vec3f(s * cos(phi), s * sin(phi), c);
      let l = 2.0 * h.z * h - vec3f(0.0, 0.0, 1.0);
      if (l.z > 0.0) {
        sum += textureSampleLevel(envIn, lin, octEncode(frame * l), 0.0).rgb * l.z;
        weight += l.z;
      }
    }
  }
  textureStore(envOut, id.xy, vec4f(sum / max(weight, 1e-4), 1.0));
}
