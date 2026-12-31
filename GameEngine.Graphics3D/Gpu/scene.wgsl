struct Frame {
    view: mat4x4f,
    shadow: mat4x4f,
    eye: vec4f,
    sun: vec4f,
    sunColor: vec4f,
    skyTop: vec4f,
    horizon: vec4f,
    settings: vec4f,
    right: vec4f,
    up: vec4f,
    ahead: vec4f,
    lamps: array<vec4f, 16>,
}
struct Instance {
    @location(3) x: vec4f,
    @location(4) y: vec4f,
    @location(5) z: vec4f,
    @location(6) at: vec4f,
    @location(7) tint: vec4f,
}
struct Varying {
    @builtin(position) position: vec4f,
    @location(0) world: vec3f,
    @location(1) normal: vec3f,
    @location(2) color: vec4f,
    @location(3) @interpolate(flat) checker: f32,
}

@group(0) @binding(0) var<uniform> frame: Frame;
@group(0) @binding(1) var shadowMap: texture_depth_2d;
@group(0) @binding(2) var shadowSampler: sampler_comparison;

@vertex fn sceneVertex(@location(0) position: vec3f, @location(1) normal: vec3f, @location(2) color: vec4f, instance: Instance) -> Varying {
    let model = mat4x4f(instance.x, instance.y, instance.z, instance.at);
    let world = model * vec4f(position, 1);
    var out: Varying;
    out.position = frame.view * world;
    out.world = world.xyz;
    out.normal = (model * vec4f(normal, 0)).xyz;
    out.color = vec4f(color.rgb * instance.tint.rgb, color.a);
    out.checker = instance.tint.a;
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

@fragment fn sceneFragment(in: Varying) -> @location(0) vec4f {
    let normal = normalize(in.normal);
    let base = linear(in.color.rgb);
    var color = base;
    if (in.checker > 0) {
        let cell = floor(in.world.xz / in.checker);
        color *= select(0.82, 1.0, abs(cell.x + cell.y) % 2 < 0.5);
    }
    let ambient = frame.settings.x;
    var light = vec3f(mix(ambient * 0.55, ambient, normal.y * 0.5 + 0.5));
    let facing = max(dot(normal, frame.sun.xyz), 0);
    if (facing > 0 && frame.sunColor.a > 0) { light += frame.sunColor.rgb * facing * sunlight(in.world, normal); }
    for (var i = 0u; i < u32(frame.settings.w); i++) {
        let lamp = frame.lamps[i * 2];
        let toward = lamp.xyz - in.world;
        let span = length(toward);
        let fade = max(1 - span / lamp.w, 0);
        light += frame.lamps[i * 2 + 1].rgb * fade * fade * max(dot(normal, toward / max(span, 0.001)), 0.15);
    }
    let haze = clamp((length(in.world - frame.eye.xyz) - frame.settings.y) * frame.settings.z, 0, 1);
    return vec4f(display(mix(color * light + base * in.color.a * 4, frame.horizon.rgb, haze)), 1);
}

struct SkyVarying { @builtin(position) position: vec4f, @location(0) across: vec2f }

@vertex fn skyVertex(@builtin(vertex_index) index: u32) -> SkyVarying {
    let corner = vec2f(f32(index & 1) * 4 - 1, f32(index >> 1) * 4 - 1);
    return SkyVarying(vec4f(corner, 1, 1), corner);
}

@fragment fn skyFragment(in: SkyVarying) -> @location(0) vec4f {
    let ray = normalize(frame.ahead.xyz + frame.right.xyz * in.across.x + frame.up.xyz * in.across.y);
    let sky = mix(frame.horizon.rgb, frame.skyTop.rgb, pow(clamp(ray.y, 0, 1), 0.55));
    let disc = smoothstep(0.9994, 0.9997, dot(ray, frame.sun.xyz)) * frame.sunColor.a;
    return vec4f(display(sky + frame.sunColor.rgb * disc), 1);
}
