struct Frame {
    view: mat4x4f,
    shadow: mat4x4f,
    eye: vec4f,
    sun: vec4f,
    sunColor: vec4f,
    skyTop: vec4f,
    horizon: vec4f,
    ambient: vec4f,
    fog: vec4f,
    lights: array<vec4f, 16>,
}
struct Instance {
    @location(3) x: vec4f,
    @location(4) y: vec4f,
    @location(5) z: vec4f,
    @location(6) at: vec4f,
    @location(7) tint: vec4f,
    @location(8) info: vec4f,
}

@group(0) @binding(0) var<uniform> frame: Frame;
@group(0) @binding(1) var shadowMap: texture_depth_2d;
@group(0) @binding(2) var shadowSampler: sampler_comparison;

struct Varying {
    @builtin(position) position: vec4f,
    @location(0) world: vec3f,
    @location(1) normal: vec3f,
    @location(2) color: vec4f,
    @location(3) @interpolate(flat) info: vec4f,
}

@vertex fn sceneVertex(@location(0) position: vec3f, @location(1) normal: vec3f, @location(2) color: vec4f, instance: Instance) -> Varying {
    let model = mat4x4f(instance.x, instance.y, instance.z, instance.at);
    let world = model * vec4f(position, 1);
    var out: Varying;
    out.position = frame.view * world;
    out.world = world.xyz;
    out.normal = (model * vec4f(normal, 0)).xyz;
    out.color = vec4f(color.rgb * instance.tint.rgb, color.a);
    out.info = instance.info;
    return out;
}

@vertex fn shadowVertex(@location(0) position: vec3f, instance: Instance) -> @builtin(position) vec4f {
    return frame.shadow * mat4x4f(instance.x, instance.y, instance.z, instance.at) * vec4f(position, 1);
}

fn linear(c: vec3f) -> vec3f { return pow(c, vec3f(2.2)); }
fn display(c: vec3f) -> vec3f { return pow(clamp(c, vec3f(0), vec3f(1)), vec3f(1 / 2.2)); }

fn sunlight(world: vec3f, normal: vec3f) -> f32 {
    let p = frame.shadow * vec4f(world + normal * frame.sun.w, 1);
    let uv = p.xy * vec2f(0.5, -0.5) + 0.5;
    if (any(uv < vec2f(0)) || any(uv > vec2f(1)) || p.z > 1) { return 1; }
    let texel = 1 / f32(textureDimensions(shadowMap).x);
    var lit = 0.0;
    for (var x = -1; x <= 1; x++) {
        for (var y = -1; y <= 1; y++) {
            lit += textureSampleCompareLevel(shadowMap, shadowSampler, uv + vec2f(f32(x), f32(y)) * texel, p.z);
        }
    }
    return lit / 9;
}

fn skyAt(up: f32) -> vec3f { return mix(frame.horizon.rgb, frame.skyTop.rgb, pow(clamp(up, 0, 1), 0.55)); }

@fragment fn sceneFragment(in: Varying) -> @location(0) vec4f {
    let normal = normalize(in.normal);
    var color = linear(in.color.rgb);
    if (in.info.y > 0) {
        let cell = floor(in.world.xz / in.info.y);
        color *= select(0.82, 1.0, abs(cell.x + cell.y) % 2 < 0.5);
    }
    let facing = max(dot(normal, frame.sun.xyz), 0);
    var light = mix(frame.ambient.rgb * 0.55, frame.ambient.rgb, normal.y * 0.5 + 0.5);
    if (facing > 0 && frame.sunColor.a > 0) { light += frame.sunColor.rgb * facing * sunlight(in.world, normal); }
    for (var i = 0u; i < u32(frame.fog.w); i++) {
        let lamp = frame.lights[i * 2];
        let toward = lamp.xyz - in.world;
        let span = length(toward);
        let fade = max(1 - span / lamp.w, 0);
        light += frame.lights[i * 2 + 1].rgb * fade * fade * max(dot(normal, toward / max(span, 0.001)), 0.15);
    }
    color = color * light + linear(in.color.rgb) * in.color.a * 4;
    let distance = length(in.world - frame.eye.xyz);
    let haze = clamp((distance - frame.fog.x) / max(frame.fog.y - frame.fog.x, 0.001), 0, 1);
    return vec4f(display(mix(color, frame.horizon.rgb, haze * frame.fog.z)), 1);
}

fn hue(id: f32) -> vec3f {
    let h = fract(id * 0.61803) * 6;
    return clamp(abs((vec3f(h, h + 4, h + 2) % 6) - 3) - 1, vec3f(0.12), vec3f(1));
}

struct Judged { @location(0) picture: vec4f, @location(1) data: vec2f }

@fragment fn judgeFragment(in: Varying, @builtin(front_facing) front: bool) -> Judged {
    var out: Judged;
    out.data = vec2f(in.info.x, length(in.world - frame.eye.xyz));
    let shade = 0.55 + 0.45 * abs(dot(normalize(in.normal), normalize(frame.eye.xyz - in.world)));
    let mode = u32(frame.ambient.w);
    if (mode == 1) { out.picture = vec4f(hue(in.info.x) * shade, 1); }
    else if (mode == 2) { out.picture = vec4f(vec3f(1 - clamp(out.data.y / frame.sun.w, 0, 1)), 1); }
    else { out.picture = vec4f(select(vec3f(1, 0.1, 0.1), vec3f(0.35, 0.55, 0.9), front) * shade, 1); }
    return out;
}

@fragment fn wireFragment(in: Varying) -> @location(0) vec4f { return vec4f(0.05, 0.9, 0.55, 1); }

struct SkyVarying { @builtin(position) position: vec4f, @location(0) ndc: vec2f }
struct SkyFrame { right: vec4f, up: vec4f, forward: vec4f }
@group(1) @binding(0) var<uniform> look: SkyFrame;

@vertex fn skyVertex(@builtin(vertex_index) index: u32) -> SkyVarying {
    let corner = vec2f(f32(index & 1) * 4 - 1, f32(index >> 1) * 4 - 1);
    return SkyVarying(vec4f(corner, 1, 1), corner);
}

@fragment fn skyFragment(in: SkyVarying) -> @location(0) vec4f {
    let ray = normalize(look.forward.xyz + look.right.xyz * in.ndc.x + look.up.xyz * in.ndc.y);
    let disc = smoothstep(0.9994, 0.9997, dot(ray, frame.sun.xyz)) * frame.sunColor.a;
    return vec4f(display(skyAt(ray.y) + frame.sunColor.rgb * disc), 1);
}

@group(0) @binding(0) var picture: texture_2d<f32>;
@group(0) @binding(1) var smoothly: sampler;
@group(0) @binding(2) var layer: texture_2d<f32>;

struct Cover { @builtin(position) position: vec4f, @location(0) uv: vec2f }

@vertex fn coverVertex(@builtin(vertex_index) index: u32) -> Cover {
    let corner = vec2f(f32(index & 1) * 4 - 1, f32(index >> 1) * 4 - 1);
    return Cover(vec4f(corner, 0, 1), corner * vec2f(0.5, -0.5) + 0.5);
}

@fragment fn layerFragment(in: Cover) -> @location(0) vec4f { return textureSampleLevel(picture, smoothly, in.uv, 0); }

@fragment fn joinFragment(in: Cover) -> @location(0) vec4f {
    let over = textureSampleLevel(layer, smoothly, in.uv, 0);
    return vec4f(textureSampleLevel(picture, smoothly, in.uv, 0).rgb * (1 - over.a) + over.rgb, 1);
}
