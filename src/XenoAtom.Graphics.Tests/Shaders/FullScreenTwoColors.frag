#version 450

layout(push_constant) uniform Constants
{
    vec4 Value;
    vec4 Value1;
};

layout(location = 0, index = 0) out vec4 Color;
layout(location = 0, index = 1) out vec4 Color1;

void main()
{
    Color = Value;
    Color1 = Value1;
}
