using System;
using System.IO;

namespace XenoAtom.Graphics.Tests
{
    internal static class TestShaders
    {
        public static Shader[] LoadVertexFragment(GraphicsDevice device, string setName) => LoadVertexFragment(device, setName, setName);

        public static Shader[] LoadVertexFragment(GraphicsDevice device, string vertexName, string fragmentName)
        {
            return device.CreateFromSpirv(
                new ShaderDescription(ShaderStages.Vertex, File.ReadAllBytes(GetPath(vertexName, ShaderStages.Vertex)), "main"u8),
                new ShaderDescription(ShaderStages.Fragment, File.ReadAllBytes(GetPath(fragmentName, ShaderStages.Fragment)), "main"u8),
                new CrossCompileOptions(false, false, new SpecializationConstant[]
                {
                    new SpecializationConstant(100, false)
                }));
        }

        public static Shader LoadCompute(GraphicsDevice device, string setName)
        {
            return device.CreateFromSpirv(
                new ShaderDescription(ShaderStages.Compute, File.ReadAllBytes(GetPath(setName, ShaderStages.Compute)), "main"u8),
                new CrossCompileOptions(false, false, new SpecializationConstant[]
                {
                    new SpecializationConstant(100, false)
                }));
        }

        public static string GetPath(string setName, ShaderStages stage)
        {
            return Path.Combine(
                AppContext.BaseDirectory,
                "Shaders",
                $"{setName}.{stage.ToString().ToLowerInvariant().Substring(0, 4)}.spv");
        }
    }
}
