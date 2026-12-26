#version 450

layout(set = 0, binding = 0) uniform texture2D PlaneY;
layout(set = 0, binding = 1) uniform texture2D PlaneUV;
layout(set = 0, binding = 2) uniform sampler PlaneSampler;

layout(location = 0) in vec2 fsin_UV;
layout(location = 0) out vec4 fsout_Color0;

void main()
{
    vec2 coord = vec2(fsin_UV.x, 1.0 - fsin_UV.y);
    float y = texture(sampler2D(PlaneY, PlaneSampler), coord).r;
    vec2 uv = texture(sampler2D(PlaneUV, PlaneSampler), coord).rg;
    fsout_Color0 = vec4(y, uv.x, uv.y, 1.0);
}
