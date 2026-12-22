using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XenoAtom.Graphics.Tests
{
    [TestClass]
    public class PipelineTests : GraphicsDeviceTestBase
    {
        [TestMethod]
        public void CreatePipelines_DifferentInstanceStepRate_Succeeds()
        {
            Texture colorTex = GD.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
            Framebuffer framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, colorTex));

            ShaderSetDescription shaderSet = new ShaderSetDescription(
                new VertexLayoutDescription[]
                {
                    new VertexLayoutDescription(
                        24,
                        0,
                        new VertexElementDescription("Position", VertexElementFormat.Float2),
                        new VertexElementDescription("Color_UInt", VertexElementFormat.UInt4))
                },
                TestShaders.LoadVertexFragment(GD, "UIntVertexAttribs"));

            ResourceLayout layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("InfoBuffer", ResourceKind.UniformBuffer, ShaderStages.Vertex),
                new ResourceLayoutElementDescription("Ortho", ResourceKind.UniformBuffer, ShaderStages.Vertex)));

            GraphicsPipelineDescription gpd = new GraphicsPipelineDescription(
                BlendStateDescription.SingleOverrideBlend,
                DepthStencilStateDescription.Disabled,
                RasterizerStateDescription.Default,
                PrimitiveTopology.PointList,
                shaderSet,
                layout,
                framebuffer.OutputDescription);

            Pipeline pipeline1 = GD.CreateGraphicsPipeline(gpd);
            Pipeline pipeline2 = GD.CreateGraphicsPipeline(gpd);

            gpd.ShaderSet.VertexLayouts[0].InstanceStepRate = 4;
            Pipeline pipeline3 = GD.CreateGraphicsPipeline(gpd);

            gpd.ShaderSet.VertexLayouts[0].InstanceStepRate = 5;
            Pipeline pipeline4 = GD.CreateGraphicsPipeline(gpd);
        }

        [TestMethod]
        [DataRow(0f, 0f, 0.0, 0.0)]
        [DataRow(16384f, 0f, 0.2, 0.6)]
        [DataRow(32768f, 0.125f, 0.12, 0.13)]
        public void DepthBias_IsAddedToTheDepth(float bias, float clamp, double minimum, double maximum)
        {
            if (clamp != 0 && (GD.Features & GraphicsFeatures.DepthBiasClamp) == 0) Assert.Inconclusive("DepthBiasClamp is not supported.");

            var image = GD.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
            var color = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
            var depth = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R16_UNorm, TextureUsage.DepthStencil));
            var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(depth, color));
            var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("Tex", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
                new ResourceLayoutElementDescription("Smp", ResourceKind.Sampler, ShaderStages.Fragment)));
            var rasterizer = RasterizerStateDescription.CullNone;
            rasterizer.DepthBias = bias;
            rasterizer.DepthBiasClamp = clamp;

            // The triangle has a depth of 0
            var pipeline = GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
                BlendStateDescription.SingleOverrideBlend, new DepthStencilStateDescription(true, true, ComparisonKind.Always), rasterizer, PrimitiveTopology.TriangleList,
                new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "FullScreenTriSampleTexture2D")), layout, framebuffer.OutputDescription));

            using var cb = GD.CreateCommandBuffer();
            cb.Begin();
            cb.SetFramebuffer(framebuffer);
            cb.ClearColorTarget(0, RgbaFloat.Black);
            cb.ClearDepthStencil(1f);
            cb.SetPipeline(pipeline);
            cb.SetGraphicsResourceSet(0, GD.CreateResourceSet(new ResourceSetDescription(layout, image, GD.PointSampler)));
            cb.Draw(3);
            cb.End();
            GD.Submit(cb);

            var readback = GetReadback(depth);
            var value = GD.Map<ushort>(readback, MapMode.Read)[1, 1] / 65535.0;
            GD.Unmap(readback);
            Assert.IsTrue(value >= minimum && value <= maximum, $"The depth is {value}");
        }

        [TestMethod]
        public void DepthBiasClamp_NeedsTheFeature()
        {
            using var device = GD.Adapter.CreateDevice(new GraphicsDeviceOptions { OptionalFeatures = GraphicsFeatures.None });
            var rasterizer = RasterizerStateDescription.CullNone;
            rasterizer.DepthBiasClamp = 1;
            Assert.Throws<GraphicsException>(() => device.CreateGraphicsPipeline(new GraphicsPipelineDescription { RasterizerState = rasterizer }));
        }

        [TestMethod]
        public void PipelineCacheData_IsGivenBackToAnotherDevice()
        {
            var data = CreateIncrementPipeline(GD);
            using var device = GD.Adapter.CreateDevice(new GraphicsDeviceOptions { PipelineCacheData = data });

            // Lavapipe has no cache, and returns an incomplete header
            if (GD.Adapter.Kind == GraphicsAdapterKind.Cpu) return;
            Assert.IsTrue(GD.Adapter.IsPipelineCacheCompatible(data));
            Assert.IsTrue(device.GetPipelineCacheData().Length >= data.Length, "The device starts with the pipelines of the other one");
        }

        [TestMethod]
        public void PipelineCacheData_OfAnotherDriver_IsIgnored()
        {
            var data = new byte[100];
            BitConverter.TryWriteBytes(data, 32);
            BitConverter.TryWriteBytes(data.AsSpan(4), 1);
            BitConverter.TryWriteBytes(data.AsSpan(8), GD.Adapter.VendorId);
            BitConverter.TryWriteBytes(data.AsSpan(12), GD.Adapter.DeviceId);
            GD.Adapter.PipelineCacheUuid.TryWriteBytes(data.AsSpan(16), bigEndian: true, out _);
            Assert.IsTrue(GD.Adapter.IsPipelineCacheCompatible(data));

            foreach (var offset in new[] { 0, 4, 8, 12, 16, 31 })
            {
                var other = (byte[])data.Clone();
                other[offset] ^= 0xff;
                Assert.IsFalse(GD.Adapter.IsPipelineCacheCompatible(other), $"offset {offset}");
            }
            Assert.IsFalse(GD.Adapter.IsPipelineCacheCompatible(data.AsSpan(0, 31)));

            using var device = GD.Adapter.CreateDevice(new GraphicsDeviceOptions { PipelineCacheData = new byte[100] });
            CreateIncrementPipeline(device);
        }

        private static byte[] CreateIncrementPipeline(GraphicsDevice device)
        {
            using var layout = device.CreateResourceLayout(new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("Data", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute)));
            using var shader = TestShaders.LoadCompute(device, "Increment");
            using var pipeline = device.CreateComputePipeline(new ComputePipelineDescription(shader, layout));
            return device.GetPipelineCacheData();
        }
    }
}
