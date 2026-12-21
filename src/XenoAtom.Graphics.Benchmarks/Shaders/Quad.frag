#version 450

layout(set = 0, binding = 1) uniform texture2D Image;
layout(set = 0, binding = 2) uniform sampler ImageSampler;

layout(location = 0) out vec4 Color;

void main()
{
    Color = texture(sampler2D(Image, ImageSampler), vec2(0.5, 0.5));
}
