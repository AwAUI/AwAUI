#version 450

struct QuadInstance {
    vec4 bounds;
    vec4 shape;
    vec4 radiiX;
    vec4 radiiY;
    vec4 color;
    vec4 paint0;
    vec4 paint1;
    vec4 tex;
    vec4 clip;
    vec4 extra;
    uvec4 kinds;
};

layout(std430, set = 0, binding = 0) readonly buffer InstanceBuffer {
    QuadInstance instances[];
};

layout(push_constant) uniform QuadUniforms {
    vec4 target;
    vec4 dst;
} u;

layout(location = 0) flat out uint outInstance;
layout(location = 1) flat out uint outFastKind;
layout(location = 2) flat out vec4 outColor;
layout(location = 3) flat out vec4 outData0;
layout(location = 4) flat out vec4 outData1;
layout(location = 5) flat out vec4 outData2;

void main() {
    uint iid = uint(gl_InstanceIndex);
    vec4 b = instances[iid].bounds;
    vec4 shape = instances[iid].shape;
    uvec4 kinds = instances[iid].kinds;
    vec4 clip = instances[iid].clip;
    vec4 color = instances[iid].color;

    vec2 pos;
    uint fastKind = 0u;
    vec4 data0 = vec4(0.0);
    vec4 data1 = vec4(0.0);
    vec4 data2 = vec4(0.0);

    bool fastBase = (kinds.w == 0u) && (clip.z == 0.0) && (clip.w == 0.0) && ((kinds.y & 15u) == 0u);

    if (kinds.x == 8u) {
        // Capsule: tight oriented ribbon quad along segment A->B inflated by radius + 1px AA margin.
        vec4 extra = instances[iid].extra;
        vec2 a = shape.xy;
        vec2 b2 = shape.zw;
        float r = extra.x + 1.0;
        vec2 dir = b2 - a;
        float len = length(dir);
        vec2 ux = len > 1e-5 ? dir / len : vec2(1.0, 0.0);
        vec2 nx = vec2(-ux.y, ux.x);
        vec2 endPt = ((gl_VertexIndex & 1) != 0) ? (b2 + ux * r) : (a - ux * r);
        float side = ((gl_VertexIndex & 2) != 0) ? 1.0 : -1.0;
        pos = endPt + nx * (side * r);
        if (fastBase && extra.y == 0.0 && ((kinds.y & 256u) == 0u)) {
            fastKind = 5u;
            data0 = shape;
            data1 = extra;
        }
    } else {
        float x = ((gl_VertexIndex & 1) != 0) ? b.z : b.x;
        float y = ((gl_VertexIndex & 2) != 0) ? b.w : b.y;
        pos = vec2(x, y);

        if (fastBase) {
            if (kinds.x == 0u) {
                if (shape.x <= b.x && shape.y <= b.y && shape.z >= b.z && shape.w >= b.w) {
                    fastKind = 1u;
                } else {
                    fastKind = 2u;
                    data0 = shape;
                }
            } else if (kinds.x == 3u) {
                vec4 tex = instances[iid].tex;
                if (tex.z == 0.0) {
                    fastKind = 3u;
                    data0 = tex;
                }
            } else if (kinds.x == 1u && ((kinds.y & 256u) == 0u)) {
                vec4 rx = instances[iid].radiiX;
                vec4 ry = instances[iid].radiiY;
                fastKind = 4u;
                data0 = shape;
                data1 = vec4(
                    shape.x + max(rx.x, rx.w) + 0.5,
                    shape.y + max(ry.x, ry.y) + 0.5,
                    shape.z - max(rx.y, rx.z) - 0.5,
                    shape.w - max(ry.z, ry.w) - 0.5);
            } else if (kinds.x == 2u && ((kinds.y & 256u) == 0u)) {
                vec4 tex = instances[iid].tex;
                if (tex.z > tex.x && tex.w > tex.y) {
                    vec4 rx = instances[iid].radiiX;
                    vec4 ry = instances[iid].radiiY;
                    float lw = tex.x - shape.x, lh = tex.y - shape.y;
                    vec4 irx = max(rx - lw, vec4(0.0));
                    vec4 iry = max(ry - lh, vec4(0.0));
                    fastKind = 6u;
                    data0 = shape;
                    data1 = tex;
                    data2 = vec4(
                        max(shape.x + max(rx.x, rx.w), tex.x + max(irx.x, irx.w)),
                        max(shape.y + max(ry.x, ry.y), tex.y + max(iry.x, iry.y)),
                        min(shape.z - max(rx.y, rx.z), tex.z - max(irx.y, irx.z)),
                        min(shape.w - max(ry.z, ry.w), tex.w - max(iry.z, iry.w)));
                }
            }
        }
    }

    // Vulkan clip space has Y pointing down (-1 top, +1 bottom), matching AwAUI logical top-down Y.
    gl_Position = vec4(
        (pos.x - u.target.x) * u.target.z - 1.0,
        (pos.y - u.target.y) * u.target.w - 1.0,
        0.0,
        1.0
    );
    outInstance = iid;
    outFastKind = fastKind;
    outColor = color;
    outData0 = data0;
    outData1 = data1;
    outData2 = data2;
}
