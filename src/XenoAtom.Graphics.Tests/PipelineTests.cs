using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Vk;

namespace XenoAtom.Graphics.Tests
{
    [TestClass]
    public class PipelineTests : GraphicsDeviceTestBase
    {
        [TestMethod]
        public void CreatePipelines_DifferentInstanceStepRate_Succeeds()
        {
            if ((GD.Features & GraphicsFeatures.VertexAttributeDivisor) == 0) Assert.Inconclusive("VertexAttributeDivisor is not supported.");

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
        [DataRow(1u)]
        [DataRow(2u)]
        [DataRow(4u)]
        public void InstanceStepRate_IsTheCountOfInstancesOfAnElement(uint stepRate)
        {
            if (stepRate > 1 && (GD.Features & GraphicsFeatures.VertexAttributeDivisor) == 0) Assert.Inconclusive("VertexAttributeDivisor is not supported.");

            var target = GD.CreateTexture(TextureDescription.Texture2D(4, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
            var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, target));
            var (pipeline, layout) = CreatePointPipeline(GD, framebuffer.OutputDescription, stepRate);
            var info = GD.CreateBuffer(new BufferDescription(16, BufferUsage.UniformBuffer));
            GD.UpdateBuffer(info, 0, new UIntVertexAttribsInfo { ColorNormalizationFactor = 1 });
            var transform = GD.CreateBuffer(new BufferDescription(64, BufferUsage.UniformBuffer));
            GD.UpdateBuffer(transform, 0, Matrix4x4.CreateOrthographicOffCenter(0, 4, 1, 0, -1, 1));

            // One point for each column
            var vertices = new UIntVertexAttribsVertex[4];
            for (var i = 0; i < vertices.Length; i++) vertices[i] = new UIntVertexAttribsVertex { Position = new Vector2(i + 0.5f, 0.5f), Color_Int = new UInt4 { X = 1, Y = 1, Z = 1 } };
            var buffer = GD.CreateBuffer(new BufferDescription((uint)(Unsafe.SizeOf<UIntVertexAttribsVertex>() * vertices.Length), BufferUsage.VertexBuffer));
            GD.UpdateBuffer(buffer, 0, vertices);

            using var cb = GD.CreateCommandBuffer();
            cb.Begin();
            cb.SetFramebuffer(framebuffer);
            cb.ClearColorTarget(0, RgbaFloat.Black);
            cb.SetPipeline(pipeline);
            cb.SetVertexBuffer(0, buffer);
            cb.SetGraphicsResourceSet(0, GD.CreateResourceSet(new ResourceSetDescription(layout, info, transform)));
            cb.Draw(1, 4, 0, 0);

            // Some adapters support a first instance only without a divisor
            var isSupported = GD.Adapter.SupportsFirstInstanceWithDivisor;
            GD.Adapter.SupportsFirstInstanceWithDivisor = false;
            try
            {
                if (stepRate > 1) Assert.Throws<GraphicsException>(() => cb.Draw(1, 1, 0, 1));
                else cb.Draw(1, 1, 0, 1);
            }
            finally
            {
                GD.Adapter.SupportsFirstInstanceWithDivisor = isSupported;
            }
            cb.End();
            GD.Submit(cb);

            var readback = GetReadback(target);
            var view = GD.Map<RgbaByte>(readback, MapMode.Read);
            for (var x = 0; x < 4; x++) Assert.AreEqual(x < 4 / stepRate ? RgbaByte.White : RgbaByte.Black, view[x, 0], $"column {x}");
            GD.Unmap(readback);
        }

        [TestMethod]
        public void InstanceStepRate_AboveOne_NeedsTheFeature()
        {
            using var device = GD.Adapter.CreateDevice(new GraphicsDeviceOptions { OptionalFeatures = GraphicsFeatures.None });
            var outputs = new OutputDescription(null, new OutputAttachmentDescription(PixelFormat.R8_G8_B8_A8_UNorm));
            var created = new System.Collections.Generic.List<GraphicsObject>();
            Assert.Throws<GraphicsException>(() => CreatePointPipeline(device, outputs, 2, created.Add));
            foreach (var resource in created) resource.Dispose();
        }

        private static (Pipeline Pipeline, ResourceLayout Layout) CreatePointPipeline(GraphicsDevice device, OutputDescription outputs, uint stepRate, Action<GraphicsObject>? onCreated = null)
        {
            var shaders = TestShaders.LoadVertexFragment(device, "UIntVertexAttribs");
            var layout = device.CreateResourceLayout(new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("InfoBuffer", ResourceKind.UniformBuffer, ShaderStages.Vertex),
                new ResourceLayoutElementDescription("Ortho", ResourceKind.UniformBuffer, ShaderStages.Vertex)));
            onCreated?.Invoke(layout);
            foreach (var shader in shaders) onCreated?.Invoke(shader);
            var vertexLayout = new VertexLayoutDescription(24, stepRate, new VertexElementDescription("Position", VertexElementFormat.Float2), new VertexElementDescription("Color_UInt", VertexElementFormat.UInt4));
            return (device.CreateGraphicsPipeline(new GraphicsPipelineDescription(
                BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone, PrimitiveTopology.PointList,
                new ShaderSetDescription([vertexLayout], shaders), layout, outputs)), layout);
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
            var emptyLength = GD.GetPipelineCacheData().Length;
            var data = CreateIncrementPipeline(GD);
            var log = new List<string>();
            var length = GetCacheLengthOfNewDevice(data, log);
            Assert.IsTrue(PipelineCacheHash.IsPresent(data) && PipelineCacheHash.IsRight(data));

            // Lavapipe has no cache, and returns an incomplete header
            if (data.Length == emptyLength) Assert.Inconclusive("The driver has no pipeline cache.");
            Assert.IsTrue(GD.Adapter.IsPipelineCacheCompatible(data));
            Assert.IsTrue(length >= data.Length, "The device starts with the pipelines of the other one");
            Assert.AreEqual(0, log.Count, string.Join('\n', log));
        }

        [TestMethod]
        [DataRow("One bit of the data", "its hash is wrong")]
        [DataRow("One bit of the marker", "it has no hash")]
        [DataRow("One bit of the hash", "its hash is wrong")]
        [DataRow("Random bytes after the header", "its hash is wrong")]
        [DataRow("Random bytes after the header, without a hash", "it has no hash")]
        [DataRow("Without a hash", "it has no hash")]
        [DataRow("Without the last byte", "it has no hash")]
        [DataRow("First half", "it has no hash")]
        [DataRow("Only the hash", "its hash is wrong")]
        [DataRow("One byte", "it has no hash")]
        [DataRow("Another driver", "it comes from another GPU")]
        [DataRow("Empty", null)]
        public void PipelineCacheData_ThatIsNotRight_IsIgnored(string change, string? reason)
        {
            var emptyLength = GD.GetPipelineCacheData().Length;
            var data = CreateIncrementPipeline(GD);
            var hashOffset = data.Length - PipelineCacheHash.Size;
            const int HeaderSize = 32;
            var random = new byte[1000];
            new Random(1).NextBytes(random);
            switch (change)
            {
                case "One bit of the data": data[hashOffset - 1] ^= 1; break;
                case "One bit of the marker": data[hashOffset] ^= 1; break;
                case "One bit of the hash": data[^1] ^= 1; break;
                case "Random bytes after the header": data = [.. data[..HeaderSize], .. random, .. data[hashOffset..]]; break;
                case "Random bytes after the header, without a hash": data = [.. data[..HeaderSize], .. random]; break;
                case "Without a hash": data = data[..hashOffset]; break;
                case "Without the last byte": data = data[..^1]; break;
                case "First half": data = data[..(data.Length / 2)]; break;
                case "Only the hash": data = data[hashOffset..]; break;
                case "One byte": data = data[..1]; break;
                case "Another driver":
                    data[HeaderSize - 1] ^= 1;
                    PipelineCacheHash.Write(data);
                    break;
                case "Empty": data = []; break;
                default: throw new ArgumentException(change);
            }

            var log = new List<string>();
            Assert.AreEqual(emptyLength, GetCacheLengthOfNewDevice(data, log), "The device starts with an empty cache");
            Assert.AreEqual(reason is null ? 0 : 1, log.Count, string.Join('\n', log));
            if (reason is not null) StringAssert.Contains(log[0], reason);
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

        /// <summary>
        /// Creates a device with the data of a pipeline cache, and gets the size of the data that it starts with.
        /// </summary>
        private int GetCacheLengthOfNewDevice(byte[] data, List<string> log)
        {
            using var manager = GraphicsManager.Create(new GraphicsManagerOptions(true, (level, _, message) =>
            {
                if (level == DebugLogLevel.Info && message.StartsWith("The data of the pipeline cache is ignored")) log.Add(message);
            }, DebugLogLevel.Info, DebugLogKind.General));
            Assert.IsTrue(manager.TryGetAdapterByUuid(GD.Adapter.DeviceUuid, out var adapter));
            using var device = adapter.CreateDevice(new GraphicsDeviceOptions { PipelineCacheData = data });
            var length = device.GetPipelineCacheData().Length;

            // The driver can use this cache
            CreateIncrementPipeline(device);
            return length;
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
