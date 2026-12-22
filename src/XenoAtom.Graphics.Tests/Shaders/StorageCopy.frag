#version 450

layout(std430, set = 0, binding = 0) readonly buffer Source
{
    uint SourceValue;
};

layout(std430, set = 1, binding = 0) buffer Destination
{
    uint DestinationValue;
};

layout(location = 0) out vec4 Color;

void main()
{
    DestinationValue = SourceValue + 1;
    Color = vec4(1);
}
