#version 450

struct TriangleMeshInstance {
    vec4 v0;
    vec4 v1;
    vec4 v2;
    vec4 c0;
    vec4 c1;
    vec4 c2;
    vec4 texClamp;
    vec4 clip;
    vec4 params;
};

layout(std430, set = 0, binding = 0) readonly buffer TriangleMeshInstanceBuffer {
    TriangleMeshInstance tInstances[];
};

layout(push_constant) uniform QuadUniforms {
    vec4 target;
    vec4 dst;
} u;

layout(location = 0) flat out uint outInstance;
layout(location = 1) out vec4 outColor;
layout(location = 2) out vec2 outUv;

void main() {
    uint iid = uint(gl_InstanceIndex);
    TriangleMeshInstance t = tInstances[iid];
    int vid = gl_VertexIndex;
    vec4 v;
    vec4 c;
    if (vid == 0) {
        v = t.v0;
        c = t.c0;
    } else if (vid == 1) {
        v = t.v1;
        c = t.c1;
    } else {
        v = t.v2;
        c = t.c2;
    }
    gl_Position = vec4(
        (v.x - u.target.x) * u.target.z - 1.0,
        (v.y - u.target.y) * u.target.w - 1.0,
        0.0,
        1.0
    );
    outInstance = iid;
    outColor = c;
    outUv = v.zw;
}
