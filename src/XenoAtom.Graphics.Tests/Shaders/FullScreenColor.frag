#version 450

layout(push_constant) uniform Constants
{
    vec4 Value;
};

layout(location = 0) out vec4 Color;

void main()
{
    Color = Value;
}
