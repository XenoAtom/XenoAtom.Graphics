// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Vk;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Tests the descriptions of the resources, and the ones that are refused.
/// </summary>
[TestClass]
public class DescriptionTests : GraphicsDeviceTestBase
{
    private const PixelFormat Color = PixelFormat.R8_G8_B8_A8_UNorm;

    [TestMethod]
    public void TextureViewDescription_HasTheFormatOfItsConstructor()
    {
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 2, 2, Color, TextureUsage.Sampled | TextureUsage.MutableFormat));
        var description = new TextureViewDescription(texture, PixelFormat.R8_G8_B8_A8_UNorm_SRgb, 1, 1, 1, 1);
        Assert.AreEqual(PixelFormat.R8_G8_B8_A8_UNorm_SRgb, description.Format);
        Assert.AreEqual(PixelFormat.R8_G8_B8_A8_UNorm_SRgb, GD.CreateTextureView(description).Format);
    }

    [TestMethod]
    public void TextureView_OfADepthTexture_HasItsFormat()
    {
        var depth = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R32_Float, TextureUsage.DepthStencil | TextureUsage.Sampled | TextureUsage.MutableFormat));
        Assert.Throws<GraphicsException>(() => GD.CreateTextureView(new TextureViewDescription(depth, PixelFormat.R32_UInt)));
        GD.CreateTextureView(depth);
    }

    [TestMethod]
    public void TextureView_OfSeveralCubemaps_NeedsTheFeature()
    {
        using var device = GD.Adapter.CreateDevice(new GraphicsDeviceOptions { OptionalFeatures = GraphicsFeatures.None });
        using var texture = device.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 2, Color, TextureUsage.Sampled | TextureUsage.Cubemap));
        Assert.Throws<GraphicsException>(() => device.CreateTextureView(texture));
        using var view = device.CreateTextureView(new TextureViewDescription(texture, 0, 1, 1, 1));
    }

    [TestMethod]
    public void VertexLayout_StrideMustContainTheImplicitOffsets()
    {
        // The offsets are 0, 8 and 24
        var elements = new VertexElementDescription[]
        {
            new("Position", VertexElementFormat.Float2),
            new("Color", VertexElementFormat.Float4),
            new("Size", VertexElementFormat.Float1),
        };
        Assert.AreEqual(28u, new VertexLayoutDescription(elements).Stride);
        Assert.Throws<GraphicsException>(() => CreatePipeline(new VertexLayoutDescription(16, elements)));

        // The end is the one of the last element also when an offset leaves a hole
        elements = [new("Position", VertexElementFormat.Float2), new("Color_UInt", VertexElementFormat.UInt4, 16)];
        Assert.AreEqual(32u, new VertexLayoutDescription(elements).Stride);
        CreatePipeline(new VertexLayoutDescription(elements));
        Assert.Throws<GraphicsException>(() => CreatePipeline(new VertexLayoutDescription(28, elements)));
    }

    [TestMethod]
    public void Descriptions_WithoutAValue_AreNotEqualToTheFirstOne()
    {
        var sampler = SamplerDescription.Point;
        var comparison = sampler with { ComparisonKind = 0 };
        Assert.AreNotEqual(sampler, comparison);
        Assert.AreNotEqual(sampler.GetHashCode(), comparison.GetHashCode());

        var outputs = new OutputDescription(null, new OutputAttachmentDescription(Color));
        var depthOutputs = new OutputDescription(new OutputAttachmentDescription(0), new OutputAttachmentDescription(Color));
        Assert.AreNotEqual(outputs, depthOutputs);
        Assert.AreNotEqual(outputs.GetHashCode(), depthOutputs.GetHashCode());
        Assert.AreEqual(outputs, new OutputDescription(null, new OutputAttachmentDescription(Color)));
        Assert.AreEqual(outputs.GetHashCode(), new OutputDescription(null, new OutputAttachmentDescription(Color)).GetHashCode());
    }

    [TestMethod]
    public void Textures_OfInvalidShapesOrUsages_AreRefused()
    {
        var texture = TextureDescription.Texture2D(8, 8, 1, 1, Color, TextureUsage.Sampled);
        var descriptions = new Dictionary<string, TextureDescription>
        {
            ["2D with a depth"] = texture with { Depth = 2 },
            ["1D with a height"] = texture with { Kind = TextureKind.Texture1D },
            ["3D with layers"] = texture with { Kind = TextureKind.Texture3D, ArrayLayers = 2 },
            ["cubemap that is not a square"] = texture with { Usage = TextureUsage.Sampled | TextureUsage.Cubemap, Height = 4 },
            ["3D cubemap"] = texture with { Usage = TextureUsage.Sampled | TextureUsage.Cubemap, Kind = TextureKind.Texture3D },
            ["1D target"] = texture with { Usage = TextureUsage.RenderTarget, Kind = TextureKind.Texture1D, Height = 1 },
            ["3D target"] = texture with { Usage = TextureUsage.RenderTarget, Kind = TextureKind.Texture3D },
            ["depth with a color format"] = texture with { Usage = TextureUsage.DepthStencil },
            ["depth that is a color target"] = texture with { Usage = TextureUsage.DepthStencil | TextureUsage.RenderTarget, Format = PixelFormat.R32_Float },
            ["depth with storage"] = texture with { Usage = TextureUsage.DepthStencil | TextureUsage.Storage, Format = PixelFormat.R32_Float },
            ["multisample storage"] = texture with { Usage = TextureUsage.Storage, SampleCount = TextureSampleCount.Count4 },
            ["too large"] = texture with { Width = 1 << 20 },
            ["without layers"] = texture with { ArrayLayers = 0 },
        };
        foreach (var (name, description) in descriptions)
        {
            Assert.Throws<GraphicsException>(() => GD.CreateTexture(description), name);
            if (description.SampleCount == TextureSampleCount.Count1 && name.Contains("target")) Assert.IsFalse(GD.GetPixelFormatSupport(description.Format, description.Kind, description.Usage), name);
        }
    }

    [TestMethod]
    public void PixelFormatSupport_IsTheOneOfTheCreation()
    {
        foreach (var format in Enum.GetValues<PixelFormat>())
        {
            foreach (var usage in new[] { TextureUsage.Staging, TextureUsage.Sampled, TextureUsage.Sampled | TextureUsage.GenerateMipmaps, TextureUsage.Storage, TextureUsage.RenderTarget, TextureUsage.DepthStencil, TextureUsage.Sampled | TextureUsage.Cubemap })
            {
                var isSupported = GD.GetPixelFormatSupport(format, TextureKind.Texture2D, usage, out var properties);
                if ((usage & TextureUsage.GenerateMipmaps) != 0 && !GD.CanBlit(VkFormats.VdToVkPixelFormat(format))) Assert.IsFalse(isSupported, $"{format}");
                if (!isSupported) continue;
                Assert.IsGreaterThanOrEqualTo(16u, properties.MaxWidth, $"{format} {usage}");
                using var texture = GD.CreateTexture(TextureDescription.Texture2D(16, 16, 2, 1, format, usage));
                if ((usage & TextureUsage.GenerateMipmaps) == 0) continue;
                using var cb = GD.CreateCommandBuffer();
                cb.Begin();
                cb.GenerateMipmaps(texture);
                cb.End();
                GD.Submit(cb);
            }
        }

        // They are buffers, whatever the format of the images is
        Assert.IsTrue(GD.GetPixelFormatSupport(PixelFormat.ETC2_R8_G8_B8_UNorm, TextureKind.Texture2D, TextureUsage.Staging));
    }

    [TestMethod]
    [DataRow(ShaderStages.None)]
    [DataRow(ShaderStages.Geometry)]
    public void ResourceLayout_NeedsAnEnabledStage(ShaderStages stages)
    {
        using var device = GD.Adapter.CreateDevice(new GraphicsDeviceOptions { OptionalFeatures = GraphicsFeatures.None });
        Assert.Throws<GraphicsException>(() => device.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Data", ResourceKind.UniformBuffer, stages))));
    }

    private void CreatePipeline(VertexLayoutDescription vertexLayout)
    {
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("InfoBuffer", ResourceKind.UniformBuffer, ShaderStages.Vertex),
            new ResourceLayoutElementDescription("Ortho", ResourceKind.UniformBuffer, ShaderStages.Vertex)));
        GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            BlendStateDescription.SingleDisabled, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone, PrimitiveTopology.PointList,
            new ShaderSetDescription([vertexLayout], TestShaders.LoadVertexFragment(GD, "UIntVertexAttribs")), layout, new OutputDescription(null, new OutputAttachmentDescription(Color))));
    }

    private ResourceLayout CreateOutputLayout()
        => GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Output", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute)));

    private (Pipeline Pipeline, ResourceSet Set, DeviceBuffer Output) CreatePushConstantPipeline(params PushConstantRangeDescription[] ranges)
    {
        if (ranges.Length == 0) ranges = [new PushConstantRangeDescription(ShaderStages.Compute, 0, 16)];
        var layout = CreateOutputLayout();
        var output = GD.CreateBuffer(new BufferDescription(16, BufferUsage.StructuredBufferReadWrite));
        var pipeline = GD.CreateComputePipeline(new ComputePipelineDescription(TestShaders.LoadCompute(GD, "PushConstant"), layout) { PushConstantRanges = ranges });
        return (pipeline, GD.CreateResourceSet(new ResourceSetDescription(layout, output)), output);
    }
}
