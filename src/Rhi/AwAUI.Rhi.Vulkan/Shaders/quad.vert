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

void main() {
    uint iid = uint(gl_InstanceIndex);
    vec4 b = instances[iid].bounds;
    float x = ((gl_VertexIndex & 1) != 0) ? b.z : b.x;
    float y = ((gl_VertexIndex & 2) != 0) ? b.w : b.y;
    // Vulkan clip space has Y pointing down (-1 top, +1 bottom), matching AwAUI logical top-down Y.
    gl_Position = vec4(
        (x - u.target.x) * u.target.z - 1.0,
        (y - u.target.y) * u.target.w - 1.0,
        0.0,
        1.0
    );
    outInstance = iid;
}
