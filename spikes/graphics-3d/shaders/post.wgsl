@group(0) @binding(0) var hdr: texture_2d<f32>;
@group(0) @binding(1) var<uniform> settings: vec4f;
@vertex fn postVertex(@builtin(vertex_index) v: u32) -> @builtin(position) vec4f {
  return vec4f(vec2f(f32((v << 1u) & 2u), f32(v & 2u)) * 2.0 - 1.0, 0.0, 1.0);
}
// Stephen Hill's ACES fit, from Baking Lab by MJP and David Neubelt, MIT licence.
fn tone(x: vec3f) -> vec3f {
  let a = mat3x3f(vec3f(0.59719, 0.07600, 0.02840), vec3f(0.35458, 0.90834, 0.13383), vec3f(0.04823, 0.01566, 0.83777)) * x;
  let b = (a * (a + 0.0245786) - 0.000090537) / (a * (0.983729 * a + 0.4329510) + 0.238081);
  return clamp(mat3x3f(vec3f(1.60475, -0.10208, -0.00327), vec3f(-0.53108, 1.10813, -0.07276), vec3f(-0.07367, -0.00605, 1.07602)) * b, vec3f(0.0), vec3f(1.0));
}
@fragment fn postFragment(@builtin(position) p: vec4f) -> @location(0) vec4f {
  let c = tone(textureLoad(hdr, vec2i(p.xy), 0).rgb * settings.x);
  let s = select(1.055 * pow(c, vec3f(1.0 / 2.4)) - 0.055, c * 12.92, c <= vec3f(0.0031308));
  let d = fract(52.9829189 * fract(dot(p.xy, vec2f(0.06711056, 0.00583715)))) - 0.5;
  return vec4f(s + d / 255.0, 1.0);
}
