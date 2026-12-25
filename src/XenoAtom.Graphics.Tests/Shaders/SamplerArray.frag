#version 450
#extension GL_EXT_nonuniform_qualifier : require

// The arrays are before a buffer with a dynamic offset
layout(set = 0, binding = 0) uniform sampler Samplers[2];
layout(set = 0, binding = 1) uniform texture2D Textures[3];
layout(set = 0, binding = 2) uniform Offset
{
    vec4 Added;
};

layout(location = 0) flat in uint Index;
layout(location = 0) out vec4 Color;

void main()
{
    // In the middle of two texels: one of them with a filter by points, the mean with a linear one
    Color = textureLod(nonuniformEXT(sampler2D(Textures[nonuniformEXT(Index / 2)], Samplers[nonuniformEXT(Index % 2)])), vec2(0.5, 0.5), 0.0) + Added;
}
