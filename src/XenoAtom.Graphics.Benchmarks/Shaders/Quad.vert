#version 450

layout(location = 0) in vec2 Position;

layout(set = 0, binding = 0) uniform Transform
{
    mat4 WorldViewProjection;
};

void main()
{
    gl_Position = WorldViewProjection * vec4(Position, 0.0, 1.0);
}
