#version 450

struct PerspectiveQuadInstance {
    vec4 v0;
    vec4 v1;
    vec4 v2;
    vec4 v3;
    vec4 vCoord;
    vec4 texClamp;
    vec4 clip;
    vec4 params;
};

layout(std430, set = 0, binding = 0) readonly buffer PerspectiveInstanceBuffer {
    PerspectiveQuadInstance pInstances[];
};

layout(push_constant) uniform QuadUniforms {
    vec4 target;
    vec4 dst;
} u;

layout(location = 0) flat out uint outInstance;
layout(location = 1) out vec2 outUv;
layout(location = 2) out vec2 outEdge;

void main() {
    uint iid = uint(gl_InstanceIndex);
    PerspectiveQuadInstance q = pInstances[iid];
    int vid = gl_VertexIndex & 3;
    vec4 v;
    float vv;
    vec2 edge;
    if (vid == 0) {
        v = q.v0;
        vv = q.vCoord.x;
        edge = vec2(0.0, 0.0);
    } else if (vid == 1) {
        v = q.v1;
        vv = q.vCoord.y;
        edge = vec2(1.0, 0.0);
    } else if (vid == 2) {
        v = q.v2;
        vv = q.vCoord.z;
        edge = vec2(0.0, 1.0);
    } else {
        v = q.v3;
        vv = q.vCoord.w;
        edge = vec2(1.0, 1.0);
    }
    float w = max(v.w, 1e-6);
    // Vulkan clip space has Y pointing down (-1 top, +1 bottom), matching AwAUI logical top-down Y.
    gl_Position = vec4(
        (v.x - u.target.x * w) * u.target.z - w,
        (v.y - u.target.y * w) * u.target.w - w,
        0.0,
        w
    );
    outInstance = iid;
    outUv = vec2(v.z, vv);
    outEdge = edge;
}
