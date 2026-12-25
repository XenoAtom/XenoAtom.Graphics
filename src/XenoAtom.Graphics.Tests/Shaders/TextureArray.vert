#version 450

// Each instance is one texel of the target, and reads one texture
layout(push_constant) uniform Constants
{
    uint FirstCell;
    uint Columns;
    uint Rows;
};

layout(location = 0) flat out uint Index;

void main()
{
    uint cell = FirstCell + gl_InstanceIndex;
    vec2 corner = vec2((0x32 >> gl_VertexIndex) & 1, (0x2C >> gl_VertexIndex) & 1);
    vec2 position = (vec2(cell % Columns, cell / Columns) + corner) / vec2(Columns, Rows);
    gl_Position = vec4(position * 2.0 - 1.0, 0.0, 1.0);
    Index = gl_InstanceIndex;
}
