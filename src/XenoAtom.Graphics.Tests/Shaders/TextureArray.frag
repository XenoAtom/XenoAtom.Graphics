#version 450
#extension GL_EXT_nonuniform_qualifier : require

layout(set = 0, binding = 0) uniform sampler Sampler;
layout(set = 0, binding = 1) uniform texture2D Textures[];

layout(location = 0) flat in uint Index;
layout(location = 0) out vec4 Color;

void main()
{
    Color = textureLod(nonuniformEXT(sampler2D(Textures[nonuniformEXT(Index)], Sampler)), vec2(0.5), 0.0);
}
