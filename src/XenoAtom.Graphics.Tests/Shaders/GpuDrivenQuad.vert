#version 450

layout(location = 0) in vec4 Color;
layout(location = 1) in vec2 Position;
layout(location = 0) out vec4 fsin_Color;

void main()
{
    gl_Position = vec4(Position, 0, 1);
    fsin_Color = Color;
}
