#version 450
#extension GL_EXT_nonuniform_qualifier : require

layout(set = 0, binding = 0) uniform sampler ImageSampler;
layout(set = 0, binding = 1) uniform texture2D Images[];

layout(location = 0) flat in int Index;
layout(location = 0) out vec4 Color;

void main()
{
    Color = textureLod(nonuniformEXT(sampler2D(Images[nonuniformEXT(Index)], ImageSampler)), vec2(0.5, 0.5), 0.0);
}
