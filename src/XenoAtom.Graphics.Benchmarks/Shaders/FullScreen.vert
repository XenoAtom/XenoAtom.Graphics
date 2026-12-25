#version 450

layout(location = 0) flat out int Index;

void main()
{
    Index = gl_InstanceIndex;
    gl_Position = vec4(float((gl_VertexIndex & 1) << 2) - 1.0, float((gl_VertexIndex & 2) << 1) - 1.0, 0.0, 1.0);
}
