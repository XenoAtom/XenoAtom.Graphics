// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Tests that the wrong arguments are refused before Vulkan has them.
/// </summary>
[TestClass]
public class ValidationTests : GraphicsDeviceTestBase
{
    private static readonly ResourceLayoutElementDescription UniformElement = new("Uniform", ResourceKind.UniformBuffer, ShaderStages.Compute);
    private static readonly ResourceLayoutElementDescription DynamicElement = new("Uniform", ResourceKind.UniformBuffer, ShaderStages.Compute, ResourceLayoutElementOptions.DynamicBinding);

    [TestMethod]
    public void ResourcesOfAnotherDevice_AreRefused()
    {
        using var other = GD.Adapter.CreateDevice();
        using var buffer = other.CreateBuffer(new BufferDescription(256, BufferUsage.VertexBuffer | BufferUsage.UniformBuffer | BufferUsage.IndexBuffer | BufferUsage.IndirectBuffer));
        using var staging = other.CreateBuffer(new BufferDescription(256, BufferUsage.Staging));
        using var texture = other.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled | TextureUsage.RenderTarget));
        using var framebuffer = other.CreateFramebuffer(new FramebufferDescription(null, texture));
        using var layout = other.CreateResourceLayout(new ResourceLayoutDescription(UniformElement));
        using var set = other.CreateResourceSet(new ResourceSetDescription(layout, buffer));
        using var storageLayout = other.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Data", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute)));
        using var shader = TestShaders.LoadCompute(other, "Increment");
        using var pipeline = other.CreateComputePipeline(new ComputePipelineDescription(shader, storageLayout));
        using var pool = other.CreateTimestampQueryPool(1);
        var ownLayout = GD.CreateResourceLayout(new ResourceLayoutDescription(UniformElement));
        var ownStorageLayout = GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Data", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute)));
        var ownBuffer = GD.CreateBuffer(new BufferDescription(256, BufferUsage.UniformBuffer));

        Assert.Throws<GraphicsException>(() => GD.CreateTextureView(texture));
        Assert.Throws<GraphicsException>(() => GD.CreateFramebuffer(new FramebufferDescription(null, texture)));
        Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(ownLayout, buffer)));
        Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(layout, ownBuffer)));
        Assert.Throws<GraphicsException>(() => GD.CreateComputePipeline(new ComputePipelineDescription(shader, ownStorageLayout)));
        Assert.Throws<GraphicsException>(() => GD.CreateComputePipeline(new ComputePipelineDescription(TestShaders.LoadCompute(GD, "Increment"), storageLayout)));
        Assert.Throws<GraphicsException>(() => GD.UpdateBuffer(buffer, 0, 1u));
        Assert.Throws<GraphicsException>(() => GD.UpdateTexture(texture, new uint[16], 0, 0, 0, 4, 4, 1, 0, 0));
        Assert.Throws<GraphicsException>(() => GD.Map(staging, MapMode.Read));

        using var cb = GD.CreateCommandBuffer();
        using var otherCb = other.CreateCommandBuffer();
        cb.Begin();
        otherCb.Begin();
        Assert.Throws<GraphicsException>(() => cb.SetPipeline(pipeline));
        Assert.Throws<GraphicsException>(() => cb.SetFramebuffer(framebuffer));
        Assert.Throws<GraphicsException>(() => cb.SetVertexBuffer(0, buffer));
        Assert.Throws<GraphicsException>(() => cb.SetIndexBuffer(buffer, IndexFormat.UInt16));
        Assert.Throws<GraphicsException>(() => cb.DispatchIndirect(buffer, 0));
        Assert.Throws<GraphicsException>(() => cb.UpdateBuffer(buffer, 0, 1u));
        Assert.Throws<GraphicsException>(() => cb.CopyBuffer(buffer, 0, ownBuffer, 0, 4));
        Assert.Throws<GraphicsException>(() => cb.CopyTexture(texture, texture));
        Assert.Throws<GraphicsException>(() => cb.WriteTimestamp(pool, 0, GraphicsPipelineStage.TopOfPipe));
        Assert.Throws<GraphicsException>(() => GD.Submit(otherCb));

        // Each device counts its recordings: one of them has the number of the recording of the other one
        for (var i = 0; i < 10; i++)
        {
            Assert.Throws<GraphicsException>(() => cb.SetVertexBuffer(0, otherCb.WriteTransient(1u)));
            otherCb.End();
            otherCb.Begin();
        }

        var ownPipeline = GD.CreateComputePipeline(new ComputePipelineDescription(TestShaders.LoadCompute(GD, "Increment"), ownStorageLayout));
        cb.SetPipeline(ownPipeline);
        Assert.Throws<GraphicsException>(() => cb.SetComputeResourceSet(0, set));
        cb.End();
        otherCb.End();
        other.WaitForIdle();
    }

    [TestMethod]
    public void FramebufferTargets_MustContainTheFirstOne()
    {
        var target = CreateTarget(16, 16, TextureSampleCount.Count1);
        GD.CreateFramebuffer(new FramebufferDescription(null, target, CreateTarget(32, 16, TextureSampleCount.Count1)));
        Assert.Throws<GraphicsException>(() => GD.CreateFramebuffer(new FramebufferDescription(null, target, CreateTarget(8, 16, TextureSampleCount.Count1))));
        Assert.Throws<GraphicsException>(() => GD.CreateFramebuffer(new FramebufferDescription(null, target, CreateTarget(16, 8, TextureSampleCount.Count1))));
        Assert.Throws<GraphicsException>(() => GD.CreateFramebuffer(new FramebufferDescription(null, target, CreateTarget(16, 16, TextureSampleCount.Count4))));

        var smallDepth = GD.CreateTexture(TextureDescription.Texture2D(8, 8, 1, 1, PixelFormat.R16_UNorm, TextureUsage.DepthStencil));
        Assert.Throws<GraphicsException>(() => GD.CreateFramebuffer(new FramebufferDescription(smallDepth, target)));

        // The size that counts is the one of the mip level
        var mips = GD.CreateTexture(TextureDescription.Texture2D(32, 32, 2, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        GD.CreateFramebuffer(new FramebufferDescription(null, [new FramebufferAttachmentDescription(target, 0), new FramebufferAttachmentDescription(mips, 0, 1)]));
        Assert.Throws<GraphicsException>(() => GD.CreateFramebuffer(new FramebufferDescription(null, [new FramebufferAttachmentDescription(mips, 0), new FramebufferAttachmentDescription(mips, 0, 1)])));

        Texture CreateTarget(uint width, uint height, TextureSampleCount sampleCount)
            => GD.CreateTexture(TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget, sampleCount));
    }

    [TestMethod]
    public void PipelineBlendStates_MustMatchTheColorTargets()
    {
        var color = new OutputAttachmentDescription(PixelFormat.R8_G8_B8_A8_UNorm);
        var shaders = TestShaders.LoadVertexFragment(GD, "UIntVertexAttribs");
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("InfoBuffer", ResourceKind.UniformBuffer, ShaderStages.Vertex),
            new ResourceLayoutElementDescription("Ortho", ResourceKind.UniformBuffer, ShaderStages.Vertex)));
        var vertexLayout = new VertexLayoutDescription(24, new VertexElementDescription("Position", VertexElementFormat.Float2), new VertexElementDescription("Color_UInt", VertexElementFormat.UInt4));
        var description = new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone, PrimitiveTopology.PointList,
            new ShaderSetDescription([vertexLayout], shaders), layout, new OutputDescription(null, color));
        GD.CreateGraphicsPipeline(description);

        description.Outputs = new OutputDescription(null, color, color);
        Assert.Throws<GraphicsException>(() => GD.CreateGraphicsPipeline(description));

        description.Outputs = new OutputDescription(null, color);
        description.BlendState = BlendStateDescription.Empty;
        Assert.Throws<GraphicsException>(() => GD.CreateGraphicsPipeline(description));

        // The blend state is not used without color targets
        description.BlendState = BlendStateDescription.SingleOverrideBlend;
        description.Outputs = new OutputDescription(new OutputAttachmentDescription(PixelFormat.D32_Float_S8_UInt));
        GD.CreateGraphicsPipeline(description);
    }

    [TestMethod]
    public void PipelineDescriptions_WithOtherPushConstants_AreDifferent()
    {
        var first = new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.Default, PrimitiveTopology.TriangleList,
            new ShaderSetDescription([], []), Array.Empty<ResourceLayout>(), new OutputDescription(null, new OutputAttachmentDescription(PixelFormat.R8_G8_B8_A8_UNorm)));
        var second = first;
        Assert.IsTrue(first.Equals(second));

        second.PushConstantRanges = [new PushConstantRangeDescription(ShaderStages.Vertex, 0, 16)];
        Assert.IsFalse(first.Equals(second));

        first.PushConstantRanges = [new PushConstantRangeDescription(ShaderStages.Vertex, 0, 16)];
        Assert.IsTrue(first.Equals(second));
        Assert.AreEqual(first.GetHashCode(), second.GetHashCode());

        // Null is the same as no range for the creation of a pipeline
        first.PushConstantRanges = null!;
        second.PushConstantRanges = [];
        Assert.IsTrue(first.Equals(second));
        Assert.AreEqual(first.GetHashCode(), second.GetHashCode());
    }

    [TestMethod]
    public void TextureViewRanges_ThatOverflow_AreRefused()
    {
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 2, 2, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
        Assert.Throws<GraphicsException>(() => GD.CreateTextureView(new TextureViewDescription(texture, uint.MaxValue, 1, 0, 1)));
        Assert.Throws<GraphicsException>(() => GD.CreateTextureView(new TextureViewDescription(texture, 0, 1, uint.MaxValue, 1)));
    }

    [TestMethod]
    public void BufferRanges_MustBeInTheirBuffer()
    {
        var alignment = GD.UniformBufferMinOffsetAlignment;
        var size = alignment * 4;
        var buffer = GD.CreateBuffer(new BufferDescription(size, BufferUsage.UniformBuffer));
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(UniformElement));

        GD.CreateResourceSet(new ResourceSetDescription(layout, new DeviceBufferRange(buffer, alignment, size - alignment)));
        Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(layout, new DeviceBufferRange(buffer, 0, 0))));
        Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(layout, new DeviceBufferRange(buffer, 0, size + 16))));
        Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(layout, new DeviceBufferRange(buffer, alignment, size))));
        Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(layout, new DeviceBufferRange(buffer, size, 16))));
        Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(layout, new DeviceBufferRange(buffer, 0u - alignment, alignment * 2))));
    }

    [TestMethod]
    public void UniformBufferRange_CannotBeAboveTheLimit()
    {
        var limit = GD.Adapter.VkLimits.maxUniformBufferRange;
        if (limit > 1024 * 1024) Assert.Inconclusive("The limit is too high.");

        var buffer = GD.CreateBuffer(new BufferDescription(limit + 16, BufferUsage.UniformBuffer));
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(UniformElement));
        GD.CreateResourceSet(new ResourceSetDescription(layout, new DeviceBufferRange(buffer, 0, limit)));
        Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(layout, buffer)));
    }

    [TestMethod]
    public void DynamicOffset_CannotGoOutOfTheBuffer()
    {
        // The pipeline only needs a layout with the same elements: nothing is dispatched
        var element = new ResourceLayoutElementDescription("Data", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute, ResourceLayoutElementOptions.DynamicBinding);
        var alignment = Math.Max(GD.StructuredBufferMinOffsetAlignment, 16);
        var buffer = GD.CreateBuffer(new BufferDescription(alignment * 4, BufferUsage.StructuredBufferReadWrite));
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(element));
        var pipeline = GD.CreateComputePipeline(new ComputePipelineDescription(TestShaders.LoadCompute(GD, "Increment"), layout));
        var whole = GD.CreateResourceSet(new ResourceSetDescription(layout, buffer));
        var part = GD.CreateResourceSet(new ResourceSetDescription(layout, new DeviceBufferRange(buffer, alignment, alignment)));

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetPipeline(pipeline);
        cb.SetComputeResourceSet(0, whole, [0u]);
        Assert.Throws<GraphicsException>(() => cb.SetComputeResourceSet(0, whole, [alignment]));
        cb.SetComputeResourceSet(0, part, [alignment * 2]);
        Assert.Throws<GraphicsException>(() => cb.SetComputeResourceSet(0, part, [alignment * 3]));
        Assert.Throws<GraphicsException>(() => cb.SetComputeResourceSet(0, part, [0u - alignment]));
        cb.End();
    }

    [TestMethod]
    [DataRow(ResourceKind.Sampler)]
    [DataRow(ResourceKind.TextureReadOnly)]
    [DataRow(ResourceKind.TextureReadWrite)]
    public void DynamicBinding_IsForBuffers(ResourceKind kind)
        => Assert.Throws<GraphicsException>(() => GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Element", kind, ShaderStages.Compute, ResourceLayoutElementOptions.DynamicBinding))));

    [TestMethod]
    public void DrawIndexed_StopsAtTheEndOfTheTransientRange()
    {
        var target = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        var buffer = GD.CreateBuffer(new BufferDescription(16, BufferUsage.IndexBuffer));
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetFramebuffer(GD.CreateFramebuffer(new FramebufferDescription(null, target)));
        var indices = cb.WriteTransient<ushort>([0, 1, 2]);
        cb.WriteTransient<ushort>([3, 4, 5]);
        cb.SetIndexBuffer(indices, IndexFormat.UInt16);
        StringAssert.Contains(Assert.Throws<GraphicsException>(() => cb.DrawIndexed(4)).Message, "8 bytes are needed");
        StringAssert.Contains(Assert.Throws<GraphicsException>(() => cb.DrawIndexed(1, 1, 3, 0, 0)).Message, "8 bytes are needed");

        // The indices are right: the next check is the one of the pipeline
        StringAssert.Contains(Assert.Throws<GraphicsException>(() => cb.DrawIndexed(3)).Message, nameof(Pipeline));

        Assert.Throws<GraphicsException>(() => cb.SetIndexBuffer(buffer, IndexFormat.UInt16, 16));
        Assert.Throws<GraphicsException>(() => cb.SetIndexBuffer(buffer, IndexFormat.UInt16, 1));
        Assert.Throws<GraphicsException>(() => cb.SetIndexBuffer(buffer, IndexFormat.UInt32, 2));
        cb.SetIndexBuffer(buffer, IndexFormat.UInt32, 12);
        StringAssert.Contains(Assert.Throws<GraphicsException>(() => cb.DrawIndexed(2)).Message, "8 bytes are needed");
        cb.End();
    }

    [TestMethod]
    [DataRow((int)(CommandBufferBeginFlags.OneTime | CommandBufferBeginFlags.Simultaneous))]
    [DataRow(4)]
    public void Begin_RefusesInvalidFlags(int flags)
    {
        using var cb = GD.CreateCommandBuffer();
        Assert.Throws<ArgumentException>(() => cb.Begin((CommandBufferBeginFlags)flags));
        Assert.AreEqual(CommandBufferState.Ready, cb.State);
    }

    [TestMethod]
    public void SubgroupSize_MustBeOneOfTheAdapter()
    {
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Data", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute)));
        var shader = TestShaders.LoadCompute(GD, "Increment");
        Assert.Throws<ArgumentException>(() => Create(GD.Adapter.MaxSubgroupSize * 2));
        Assert.Throws<ArgumentException>(() => Create(3));
        if (GD.Adapter.MinSubgroupSize > 1) Assert.Throws<ArgumentException>(() => Create(GD.Adapter.MinSubgroupSize / 2));
        if (GD.Adapter.SupportsComputeSubgroupSize) Create(GD.Adapter.MaxSubgroupSize);

        Pipeline Create(uint subgroupSize) => GD.CreateComputePipeline(new ComputePipelineDescription(shader, layout) { RequestedSubgroupSize = subgroupSize });
    }

    [TestMethod]
    public void StagingTexture_CannotBeAbove4GB()
    {
        // The size of one region is 4 GB and 16 MB: with 32 bits, it would be 16 MB
        Assert.Throws<GraphicsException>(() => GD.CreateTexture(TextureDescription.Texture3D(1024, 1024, 257, 1, PixelFormat.R32_G32_B32_A32_Float, TextureUsage.Staging)));
        Assert.Throws<GraphicsException>(() => GD.CreateTexture(TextureDescription.Texture3D(uint.MaxValue, uint.MaxValue, uint.MaxValue, 1, PixelFormat.R32_G32_B32_A32_Float, TextureUsage.Staging)));
        Assert.Throws<GraphicsException>(() => GD.CreateTexture(TextureDescription.Texture2D(16384, 16384, 1, 4, PixelFormat.R32_G32_B32_A32_Float, TextureUsage.Staging)));
    }

    [TestMethod]
    [DataRow(TextureUsage.Staging)]
    [DataRow(TextureUsage.Sampled)]
    public void UpdateTexture_RefusesEmptyRegionsAndShortData(TextureUsage usage)
    {
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, usage));
        Assert.Throws<GraphicsException>(() => GD.UpdateTexture(texture, new uint[16], 0, 0, 0, 0, 4, 1, 0, 0));
        Assert.Throws<GraphicsException>(() => GD.UpdateTexture(texture, new uint[16], 0, 0, 0, 4, 0, 1, 0, 0));
        Assert.Throws<GraphicsException>(() => GD.UpdateTexture(texture, new uint[16], 0, 0, 0, 4, 4, 0, 0, 0));
        Assert.Throws<GraphicsException>(() => GD.UpdateTexture(texture, new uint[15], 0, 0, 0, 4, 4, 1, 0, 0));
    }

    [TestMethod]
    public void CopyTexture_RefusesDifferentFormats()
    {
        Texture Create(PixelFormat format, TextureUsage usage = TextureUsage.Sampled, TextureSampleCount count = TextureSampleCount.Count1)
            => GD.CreateTexture(TextureDescription.Texture2D(8, 8, 1, 1, format, usage, count));

        var rgba = Create(PixelFormat.R8_G8_B8_A8_UNorm);
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        Copy(rgba, Create(PixelFormat.R32_Float));
        foreach (var other in new[]
                 {
                     Create(PixelFormat.R16_Float), Create(PixelFormat.R16_Float, TextureUsage.Staging), Create(PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget, TextureSampleCount.Count4),
                     Create(PixelFormat.R32_Float, TextureUsage.DepthStencil)
                 })
        {
            Assert.Throws<GraphicsException>(() => Copy(rgba, other));
            Assert.Throws<GraphicsException>(() => Copy(other, rgba));
        }
        Assert.Throws<GraphicsException>(() => Copy(Create(PixelFormat.R16_UNorm, TextureUsage.DepthStencil), Create(PixelFormat.R32_Float, TextureUsage.DepthStencil)));
        cb.End();
        GD.Submit(cb);

        void Copy(Texture source, Texture destination) => cb.CopyTexture(source, 0, 0, 0, 0, 0, destination, 0, 0, 0, 0, 0, 8, 8, 1, 1);
    }

    [TestMethod]
    [DataRow(TextureUsage.Sampled)]
    [DataRow(TextureUsage.Staging)]
    public void CopyTexture_InOneTexture_CannotOverlap(TextureUsage usage)
    {
        var texture = GD.CreateTexture(TextureDescription.Texture2D(8, 8, 1, 2, PixelFormat.R32_UInt, usage));
        for (var layer = 0u; layer < 2; layer++) GD.UpdateTexture(texture, Enumerable.Range(0, 64).Select(i => (uint)i + layer * 100).ToArray(), 0, 0, 0, 8, 8, 1, 0, layer);

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        Assert.Throws<GraphicsException>(() => Copy(0, 0, 0, 0, 0, 0, 4, 1));
        Assert.Throws<GraphicsException>(() => Copy(0, 0, 0, 3, 3, 0, 4, 1));
        Assert.Throws<GraphicsException>(() => Copy(3, 3, 0, 0, 0, 0, 4, 2));
        Copy(0, 0, 0, 4, 0, 0, 4, 1);
        Copy(0, 0, 0, 0, 4, 1, 4, 1);
        cb.End();
        GD.Submit(cb);

        var readback = GetReadback(texture);
        GD.WaitForIdle();
        Assert.AreEqual(1u, Read(0, 5, 0));
        Assert.AreEqual(1u, Read(1, 1, 4));
        Assert.AreEqual(105u, Read(1, 5, 0));

        uint Read(uint layer, int x, int y)
        {
            var subresource = readback.CalculateSubresource(0, layer);
            var value = GD.Map<uint>(readback, MapMode.Read, subresource)[x, y];
            GD.Unmap(readback, subresource);
            return value;
        }

        void Copy(uint x, uint y, uint layer, uint toX, uint toY, uint toLayer, uint size, uint layerCount) => cb.CopyTexture(texture, x, y, 0, 0, layer, texture, toX, toY, 0, 0, toLayer, size, size, 1, layerCount);
    }

    [TestMethod]
    public void CopyTexture_OfCompressedBlocks()
    {
        if ((GD.Features & GraphicsFeatures.TextureCompressionBC) == 0) Assert.Inconclusive("The BC formats are not supported.");
        Texture Create(uint size, TextureUsage usage) => GD.CreateTexture(TextureDescription.Texture2D(size, size, 2, 1, PixelFormat.BC3_UNorm, usage));

        using var cb = GD.CreateCommandBuffer();
        foreach (var source in new[] { Create(10, TextureUsage.Sampled), Create(10, TextureUsage.Staging) })
        {
            foreach (var destination in new[] { Create(10, TextureUsage.Sampled), Create(10, TextureUsage.Staging) })
            {
                Copy(4, 0, 0, 4, 4, 4, 0);
                Copy(8, 8, 0, 8, 8, 2, 0);
                Copy(8, 8, 0, 8, 8, 4, 0);
                Copy(0, 0, 0, 0, 0, 10, 0);
                Copy(0, 0, 0, 0, 0, 12, 0);
                Copy(4, 4, 1, 4, 4, 1, 1);
                Assert.Throws<GraphicsException>(() => Copy(2, 0, 0, 0, 0, 4, 0));
                Assert.Throws<GraphicsException>(() => Copy(0, 0, 0, 0, 2, 4, 0));
                Assert.Throws<GraphicsException>(() => Copy(0, 0, 0, 0, 0, 6, 0));
                Assert.Throws<GraphicsException>(() => Copy(0, 0, 0, 0, 0, 16, 0));

                void Copy(uint x, uint y, uint mip, uint toX, uint toY, uint size, uint toMip)
                {
                    // One submission for each copy: some versions of the synchronization validation confuse two images whose mip levels end in the middle of a block, and
                    // report that a source, which is only read, was written
                    cb.Reset();
                    cb.Begin();
                    try
                    {
                        cb.CopyTexture(source, x, y, 0, mip, 0, destination, toX, toY, 0, toMip, 0, size, size, 1, 1);
                    }
                    finally
                    {
                        cb.End();
                    }
                    GD.Submit(cb).Wait();
                }
            }
        }

        // The last block of a mip level has 2 columns, where another level has 4
        var texture = Create(10, TextureUsage.Sampled);
        cb.Begin();
        Assert.Throws<GraphicsException>(() => cb.CopyTexture(texture, 8, 0, 0, 0, 0, Create(16, TextureUsage.Sampled), 0, 0, 0, 0, 0, 4, 4, 1, 1));
        cb.End();
        GD.Submit(cb);
    }

    [TestMethod]
    public void CopyTexture_OfSmallDepthLayers()
    {
        // Vulkan wants the offset of each layer in the staging texture to be a multiple of 4
        var source = GD.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 3, PixelFormat.R16_UNorm, TextureUsage.DepthStencil));
        var staging = GD.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 3, PixelFormat.R16_UNorm, TextureUsage.Staging));
        var large = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R16_UNorm, TextureUsage.Staging));
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        for (var layer = 0u; layer < 3; layer++)
        {
            cb.SetFramebuffer(GD.CreateFramebuffer(new FramebufferDescription(new FramebufferAttachmentDescription(source, layer), [])));
            cb.ClearDepthStencil(layer / 2f);
        }
        cb.CopyTexture(source, staging);
        Assert.Throws<GraphicsException>(() => cb.CopyTexture(source, 0, 0, 0, 0, 0, large, 1, 0, 0, 0, 0, 1, 1, 1, 1));
        cb.CopyTexture(source, 0, 0, 0, 0, 0, large, 2, 0, 0, 0, 0, 1, 1, 1, 1);
        cb.End();
        GD.Submit(cb).Wait();

        for (var layer = 0u; layer < 3; layer++)
        {
            var value = GD.Map<ushort>(staging, MapMode.Read, layer)[0, 0] / 65535f;
            GD.Unmap(staging, layer);
            Assert.AreEqual(layer / 2f, value, 0.001f);
        }
    }

    [TestMethod]
    [DataRow(PixelFormat.D24_UNorm_S8_UInt)]
    [DataRow(PixelFormat.D32_Float_S8_UInt)]
    public void DepthOfAFormatWithAStencil_IsCopiedToAStagingTextureAndBack(PixelFormat format)
    {
        Assert.IsTrue(GD.GetPixelFormatSupport(format, TextureKind.Texture2D, TextureUsage.Staging));
        if (!GD.GetPixelFormatSupport(format, TextureKind.Texture2D, TextureUsage.DepthStencil)) Assert.Inconclusive($"{format} is not supported.");
        var description = TextureDescription.Texture2D(4, 4, 1, 1, format, TextureUsage.Staging);
        var source = GD.CreateTexture(description);
        var depth = GD.CreateTexture(description with { Usage = TextureUsage.DepthStencil });
        var readback = GD.CreateTexture(description);
        var is24Bits = format == PixelFormat.D24_UNorm_S8_UInt;
        var texels = new uint[16];
        for (var i = 0; i < texels.Length; i++) texels[i] = is24Bits ? (uint)i * 1_000_001 : BitConverter.SingleToUInt32Bits(i / 16f);
        GD.UpdateTexture(source, texels, 0, 0, 0, 4, 4, 1, 0, 0);

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.CopyTexture(source, depth);
        cb.CopyTexture(depth, readback);
        cb.End();
        GD.Submit(cb).Wait();

        // The 8 other bits have no defined value
        var view = GD.Map<uint>(readback, MapMode.Read);
        for (var i = 0; i < texels.Length; i++) Assert.AreEqual(texels[i], is24Bits ? view[i % 4, i / 4] & 0xFFFFFF : view[i % 4, i / 4]);
        GD.Unmap(readback);
    }

    [TestMethod]
    public void DebugNames_OfAnyLength()
    {
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.PushDebugGroup("Group");
        cb.PushDebugGroup(new string('é', 1000), RgbaFloat.Red);
        cb.InsertDebugMarker(string.Empty);
        cb.InsertDebugMarker(new string('x', 256));
        cb.InsertDebugMarker("Marker"u8);
        cb.PopDebugGroup();
        cb.PopDebugGroup();
        cb.End();
        GD.Submit(cb);
    }

    [TestMethod]
    public void SetFullViewports_AfterAnotherViewport()
    {
        if ((GD.Features & GraphicsFeatures.MultipleViewports) == 0) Assert.Inconclusive("MultipleViewports is not supported.");

        var image = GD.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
        var target = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, target));
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Tex", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("Smp", ResourceKind.Sampler, ShaderStages.Fragment)));
        var pipeline = GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone, PrimitiveTopology.TriangleList,
            new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "FullScreenTriSampleTexture2D")), layout, framebuffer.OutputDescription));

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetFramebuffer(framebuffer);
        cb.SetPipeline(pipeline);
        cb.SetGraphicsResources(0, image, GD.PointSampler);
        cb.SetViewport(1, new Viewport(0, 0, 2, 2, 0, 1));
        cb.Draw(3);

        // The validation layers want as many scissor rectangles as viewports
        cb.SetFullViewports();
        cb.Draw(3);
        cb.End();
        GD.Submit(cb);
    }

    [TestMethod]
    public void StagingTexture_CanHaveMoreLayersThanAnImage()
    {
        // It is a buffer, which can be copied to several images
        var layers = GD.Adapter.VkLimits.maxImageArrayLayers + 1;
        var description = TextureDescription.Texture2D(1, 1, 1, layers, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Staging);
        Assert.AreEqual(layers, GD.CreateTexture(description).ArrayLayers);
        Assert.Throws<GraphicsException>(() => GD.CreateTexture(description with { Usage = TextureUsage.Sampled }));
    }

    [TestMethod]
    public void OutputDescriptions_CannotBeChanged()
    {
        var attachments = new[] { new OutputAttachmentDescription(PixelFormat.R8_G8_B8_A8_UNorm) };
        var outputs = new OutputDescription(null, attachments);
        attachments[0] = new OutputAttachmentDescription(PixelFormat.R8_UNorm);
        Assert.IsTrue(outputs.Equals(new OutputDescription(null, new OutputAttachmentDescription(PixelFormat.R8_G8_B8_A8_UNorm))));
        Assert.IsTrue(default(OutputDescription).Equals(default));
    }

    [TestMethod]
    public void BlendPresets_CannotBeChanged()
    {
        BlendStateDescription.SingleAdditiveBlend.AttachmentStates[0] = BlendAttachmentDescription.OverrideBlend;
        Assert.AreEqual(BlendAttachmentDescription.AdditiveBlend, BlendStateDescription.SingleAdditiveBlend.AttachmentStates[0]);
    }
}
