// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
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
        Assert.IsTrue(outputs.Equals((object)new OutputDescription(null, new OutputAttachmentDescription(Color))));
        Assert.IsFalse(outputs.Equals((object)depthOutputs));
        Assert.IsFalse(outputs.Equals(null));
    }

    [TestMethod]
    public void Structs_WithEquality_CompareTheContentOfObjects()
    {
        // ValueType.Equals(object) compares the references of the arrays and needs reflection
        var structs = typeof(GraphicsDevice).Assembly.GetExportedTypes().Where(type => type is { IsValueType: true, IsEnum: false, IsByRefLike: false, IsGenericType: false }).ToArray();
        foreach (var type in structs)
        {
            var isEquatable = typeof(IEquatable<>).MakeGenericType(type).IsAssignableFrom(type);
            Assert.IsTrue(isEquatable || !type.Name.EndsWith("Description", StringComparison.Ordinal), type.Name);
            if (!isEquatable) continue;
            Assert.AreEqual(type, type.GetMethod(nameof(Equals), [typeof(object)])!.DeclaringType, type.Name);
            Assert.AreEqual(type, type.GetMethod(nameof(GetHashCode), [])!.DeclaringType, type.Name);

            var value = Activator.CreateInstance(type)!;
            Assert.IsTrue(value.Equals(Activator.CreateInstance(type)), type.Name);
            Assert.IsFalse(value.Equals(null), type.Name);
            Assert.IsFalse(value.Equals("other"), type.Name);
        }
        CollectionAssert.IsSubsetOf(new[] { typeof(TextureDescription), typeof(SamplerDescription), typeof(ComputePipelineDescription), typeof(Viewport) }, structs);

        AssertContent(new BlendStateDescription(default, BlendAttachmentDescription.OverrideBlend), new BlendStateDescription(default, BlendAttachmentDescription.OverrideBlend), new BlendStateDescription(default, BlendAttachmentDescription.AlphaBlend));
        AssertContent(Layout(ShaderStages.Vertex), Layout(ShaderStages.Vertex), Layout(ShaderStages.Fragment));

        var shader = TestShaders.LoadCompute(GD, "FillBuffer");
        var otherShader = TestShaders.LoadCompute(GD, "FillBuffer");
        var resources = GD.CreateResourceLayout(Layout(ShaderStages.Compute));
        var otherResources = GD.CreateResourceLayout(Layout(ShaderStages.Compute));
        var compute = Compute();
        AssertContent(compute, Compute(), compute with { ComputeShader = otherShader });
        AssertContent(compute, Compute(), compute with { ResourceLayouts = [otherResources] });
        AssertContent(compute, Compute(), compute with { Specializations = [new SpecializationConstant(1, 32u)] });
        AssertContent(compute, Compute(), compute with { PushConstantRanges = [new(ShaderStages.Compute, 0, 32)] });
        AssertContent(compute, Compute(), compute with { RequestedSubgroupSize = 8 });
        // A constructor gives an empty array, and an initializer can leave null
        AssertContent(compute with { PushConstantRanges = [] }, compute with { PushConstantRanges = null! }, compute);

        static ResourceLayoutDescription Layout(ShaderStages stages) => new(new ResourceLayoutElementDescription("Texture", ResourceKind.TextureReadOnly, stages));

        ComputePipelineDescription Compute() => new(shader, resources, [new SpecializationConstant(1, 16u)]) { PushConstantRanges = [new(ShaderStages.Compute, 0, 16)] };

        static void AssertContent(object value, object same, object other)
        {
            Assert.IsTrue(value.Equals(same));
            Assert.AreEqual(value.GetHashCode(), same.GetHashCode());
            Assert.IsFalse(value.Equals(other));
        }
    }

    [TestMethod]
    public void Descriptions_OfNullTextures_AreRefused()
    {
        Assert.Throws<ArgumentNullException>(() => new TextureViewDescription(null!));
        Assert.Throws<ArgumentNullException>(() => new TextureViewDescription(null!, Color));
        Assert.Throws<ArgumentNullException>(() => new TextureViewDescription(null!, 0, 1, 0, 1));
        Assert.Throws<ArgumentNullException>(() => new TextureViewDescription(null!, Color, 0, 1, 0, 1));
        Assert.Throws<ArgumentNullException>(() => new FramebufferAttachmentDescription(null!, 0));
        Assert.Throws<ArgumentNullException>(() => new FramebufferDescription(null, [(Texture)null!]));

        // A framebuffer can have no color target
        var depth = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R16_UNorm, TextureUsage.DepthStencil));
        Assert.AreEqual(0, GD.CreateFramebuffer(new FramebufferDescription(depth, (Texture[]?)null)).ColorTargets.Length);
        Assert.AreEqual(0, GD.CreateFramebuffer(new FramebufferDescription(new FramebufferAttachmentDescription(depth, 0), null)).ColorTargets.Length);
    }

    [TestMethod]
    public void DefaultDescriptions_CanBeCompared()
    {
        Compare<TextureViewDescription>();
        Compare<VertexElementDescription>();
        Compare<VertexLayoutDescription>();
        Compare<FramebufferAttachmentDescription>();
        Compare<FramebufferDescription>();
        Compare<ResourceLayoutElementDescription>();
        Compare<ResourceLayoutDescription>();
        Compare<ResourceSetDescription>();
        Compare<ShaderSetDescription>();
        Compare<BlendStateDescription>();
        Compare<OutputDescription>();
        Compare<SamplerDescription>();
        Compare<TextureDescription>();
        Compare<GraphicsPipelineDescription>();
        Compare<ComputePipelineDescription>();

        static void Compare<T>() where T : struct, IEquatable<T>
        {
            Assert.IsTrue(default(T).Equals(default), typeof(T).Name);
            Assert.AreEqual(default(T).GetHashCode(), default(T).GetHashCode());
        }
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
                using var texture = GD.CreateTexture(TextureDescription.Texture2D(16, 16, Math.Min(2u, properties.MaxMipLevels), 1, format, usage));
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
    [DataRow(TextureKind.Texture1D, TextureUsage.Sampled)]
    [DataRow(TextureKind.Texture2D, TextureUsage.Sampled)]
    [DataRow(TextureKind.Texture2D, TextureUsage.Sampled | TextureUsage.Cubemap)]
    [DataRow(TextureKind.Texture2D, TextureUsage.RenderTarget)]
    [DataRow(TextureKind.Texture2D, TextureUsage.Storage)]
    [DataRow(TextureKind.Texture3D, TextureUsage.Sampled)]
    public void PixelFormatProperties_AreTheLimitsOfTheCreation(TextureKind kind, TextureUsage usage)
    {
        Assert.IsTrue(GD.GetPixelFormatSupport(Color, kind, usage, out var properties));
        var description = new TextureDescription(8, kind == TextureKind.Texture1D ? 1u : 8, 1, 1, 1, Color, usage, kind);
        if ((usage & TextureUsage.Cubemap) == 0)
        {
            // The faces of a cubemap would take too much memory
            var row = description with { Width = properties.MaxWidth, Height = 1 };
            GD.CreateTexture(row).Dispose();
            Assert.Throws<GraphicsException>(() => GD.CreateTexture(row with { Width = properties.MaxWidth + 1 }));
        }
        GD.CreateTexture(description with { ArrayLayers = properties.MaxArrayLayers }).Dispose();
        Assert.Throws<GraphicsException>(() => GD.CreateTexture(description with { ArrayLayers = properties.MaxArrayLayers + 1 }));
        foreach (var count in Enum.GetValues<TextureSampleCount>())
        {
            if (properties.IsSampleCountSupported(count)) GD.CreateTexture(description with { SampleCount = count }).Dispose();
            else Assert.Throws<GraphicsException>(() => GD.CreateTexture(description with { SampleCount = count }), $"{count}");
        }
    }

    [TestMethod]
    public void TexturesAboveTheGuaranteedLimits_DependOnTheirFormat()
    {
        // As an adapter whose formats support more than the limits that all of them have
        ref var limits = ref Unsafe.AsRef(in GD.Adapter.VkLimits);
        var actualLimits = limits;
        limits.maxImageDimension1D = limits.maxImageDimension2D = limits.maxImageDimension3D = limits.maxImageDimensionCube = 16;
        limits.maxImageArrayLayers = 2;
        try
        {
            GD.CreateTexture(TextureDescription.Texture1D(64, 1, 4, Color, TextureUsage.Sampled));
            GD.CreateTexture(TextureDescription.Texture2D(64, 64, 1, 4, Color, TextureUsage.RenderTarget));
            GD.CreateTexture(TextureDescription.Texture2D(64, 64, 1, 2, Color, TextureUsage.Sampled | TextureUsage.Cubemap));
            GD.CreateTexture(TextureDescription.Texture3D(64, 64, 64, 1, Color, TextureUsage.Sampled));
            Assert.Throws<GraphicsException>(() => GD.CreateTexture(TextureDescription.Texture2D(1 << 20, 1, 1, 1, Color, TextureUsage.Sampled)));
            Assert.Throws<GraphicsException>(() => GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1 << 20, Color, TextureUsage.Sampled)));
        }
        finally
        {
            limits = actualLimits;
        }
    }

    [TestMethod]
    [DataRow(ShaderStages.None)]
    [DataRow(ShaderStages.Geometry)]
    public void ResourceLayout_NeedsAnEnabledStage(ShaderStages stages)
    {
        using var device = GD.Adapter.CreateDevice(new GraphicsDeviceOptions { OptionalFeatures = GraphicsFeatures.None });
        Assert.Throws<GraphicsException>(() => device.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Data", ResourceKind.UniformBuffer, stages))));
    }

    [TestMethod]
    public void EmptyBuffer_IsRefused() => Assert.Throws<GraphicsException>(() => GD.CreateBuffer(new BufferDescription(0, BufferUsage.VertexBuffer)));

    [TestMethod]
    public void Commands_OutOfTheirBuffer_AreRefused()
    {
        var vertices = GD.CreateBuffer(new BufferDescription(64, BufferUsage.VertexBuffer));
        var indirect = GD.CreateBuffer(new BufferDescription(64, BufferUsage.IndirectBuffer));
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        Assert.Throws<GraphicsException>(() => cb.SetVertexBuffer(0, vertices, 65));
        Assert.Throws<GraphicsException>(() => cb.CopyBuffer(vertices, 0, vertices, 8, 16));
        cb.CopyBuffer(vertices, 0, vertices, 16, 16);
        Assert.Throws<GraphicsException>(() => cb.DispatchIndirect(indirect, 56));
        Assert.Throws<GraphicsException>(() => cb.DrawIndirect(indirect, 0, 5, 16));
        Assert.Throws<GraphicsException>(() => cb.DrawIndexedIndirect(indirect, 48, 1, 20));
        cb.End();
        GD.Submit(cb);
    }

    [TestMethod]
    public void PushConstants_AreGivenToTheShader()
    {
        var (pipeline, set, output) = CreatePushConstantPipeline();
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetPipeline(pipeline);
        cb.SetComputeResourceSet(0, set);
        cb.PushConstant(ShaderStages.Compute, new UInt4 { X = 1, Y = 2, Z = 3, W = 4 });
        cb.PushConstant(ShaderStages.Compute, 20u, 4);
        cb.Dispatch(1, 1, 1);
        cb.End();
        GD.Submit(cb);
        var readback = GetReadback(output);
        var values = GD.Map<uint>(readback, MapMode.Read);
        Assert.AreEqual((1u, 20u, 3u), (values[0], values[1], values[2]));
        GD.Unmap(readback);
    }

    [TestMethod]
    public void PushConstants_OutOfTheirRange_AreRefused()
    {
        var (pipeline, _, _) = CreatePushConstantPipeline();
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        Assert.Throws<GraphicsException>(() => cb.PushConstant(ShaderStages.Compute, new byte[4]));
        cb.SetPipeline(pipeline);
        Assert.Throws<GraphicsException>(() => cb.PushConstant(ShaderStages.Compute, new byte[4], 16));
        Assert.Throws<GraphicsException>(() => cb.PushConstant(ShaderStages.Compute, new byte[4], 2));
        Assert.Throws<GraphicsException>(() => cb.PushConstant(ShaderStages.Compute, new byte[3]));
        Assert.Throws<GraphicsException>(() => cb.PushConstant(ShaderStages.Compute, new byte[0]));
        Assert.Throws<GraphicsException>(() => cb.PushConstant(ShaderStages.Vertex, new byte[4]));
        cb.End();
    }

    [TestMethod]
    [DataRow(ShaderStages.Compute, 0u, 0u)]
    [DataRow(ShaderStages.Compute, 0u, 6u)]
    [DataRow(ShaderStages.Compute, 2u, 4u)]
    [DataRow(ShaderStages.Compute, 0u, 1u << 20)]
    [DataRow(ShaderStages.Compute, uint.MaxValue - 3, 8u)]
    [DataRow(ShaderStages.None, 0u, 4u)]
    public void PushConstantRange_IsChecked(ShaderStages stages, uint offset, uint size)
        => Assert.Throws<GraphicsException>(() => CreatePushConstantPipeline(new PushConstantRangeDescription(stages, offset, size)));

    [TestMethod]
    public void PushConstantRanges_HaveDifferentStages()
        => Assert.Throws<GraphicsException>(() => CreatePushConstantGraphicsPipeline(new PushConstantRangeDescription(ShaderStages.Vertex, 0, 8), new PushConstantRangeDescription(ShaderStages.Fragment | ShaderStages.Vertex, 8, 8)));

    [TestMethod]
    public void PushConstantRanges_HaveTheStagesOfTheirPipeline()
    {
        Assert.Throws<GraphicsException>(() => CreatePushConstantPipeline(new PushConstantRangeDescription(ShaderStages.Vertex, 0, 16)));
        Assert.Throws<GraphicsException>(() => CreatePushConstantPipeline(new PushConstantRangeDescription(ShaderStages.Compute | ShaderStages.Vertex, 0, 16)));
        Assert.Throws<GraphicsException>(() => CreatePushConstantGraphicsPipeline(new PushConstantRangeDescription(ShaderStages.Compute, 0, 16)));
        Assert.Throws<GraphicsException>(() => CreatePushConstantGraphicsPipeline(new PushConstantRangeDescription(ShaderStages.Compute | ShaderStages.Vertex, 0, 16)));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PushConstants_HaveAllTheStagesOfTheirBytes(bool isFragmentFirst)
    {
        var vertex = new PushConstantRangeDescription(ShaderStages.Vertex, 0, 16);
        var fragment = new PushConstantRangeDescription(ShaderStages.Fragment, 8, 16);
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetPipeline(isFragmentFirst ? CreatePushConstantGraphicsPipeline(fragment, vertex) : CreatePushConstantGraphicsPipeline(vertex, fragment));

        // The bytes from 8 to 16 are the ones of both stages
        cb.PushConstant(ShaderStages.Vertex, new byte[8]);
        cb.PushConstant(ShaderStages.Vertex | ShaderStages.Fragment, new byte[8], 8);
        cb.PushConstant(ShaderStages.Fragment, new byte[8], 16);
        AssertRefused(ShaderStages.Vertex, 0, 16);
        AssertRefused(ShaderStages.Vertex, 8, 8);
        AssertRefused(ShaderStages.Fragment, 8, 16);
        AssertRefused(ShaderStages.Vertex | ShaderStages.Fragment, 0, 16);
        AssertRefused(ShaderStages.Vertex | ShaderStages.Fragment, 0, 24);

        // No range has these ones
        AssertRefused(ShaderStages.None, 0, 8);
        AssertRefused(ShaderStages.None, 64, 8);
        cb.End();

        void AssertRefused(ShaderStages stages, uint offset, int size) => Assert.Throws<GraphicsException>(() => cb.PushConstant(stages, new byte[size], offset), $"{stages} {offset} {size}");
    }

    [TestMethod]
    public void Timestamp_OfADisabledStage_IsRefused()
    {
        using var device = GD.Adapter.CreateDevice(new GraphicsDeviceOptions { OptionalFeatures = GraphicsFeatures.None });
        using var pool = device.CreateTimestampQueryPool(1);
        using var cb = device.CreateCommandBuffer();
        cb.Begin();
        Assert.Throws<GraphicsException>(() => cb.WriteTimestamp(pool, 0, GraphicsPipelineStage.GeometryShader));
        cb.End();
    }

    [TestMethod]
    public void Samplers_OutOfTheLimits_AreRefused()
    {
        var sampler = SamplerDescription.Linear;
        Assert.Throws<GraphicsException>(() => GD.CreateSampler(sampler with { LodBias = 1000 }));
        Assert.Throws<GraphicsException>(() => GD.CreateSampler(sampler with { LodBias = int.MinValue }));
        Assert.Throws<GraphicsException>(() => GD.CreateSampler(sampler with { MinimumLod = 2, MaximumLod = 1 }));
        if ((GD.Features & GraphicsFeatures.SamplerAnisotropy) == 0) return;
        Assert.Throws<GraphicsException>(() => GD.CreateSampler(sampler with { Filter = SamplerFilter.Anisotropic, MaximumAnisotropy = 0 }));
        Assert.Throws<GraphicsException>(() => GD.CreateSampler(sampler with { Filter = SamplerFilter.Anisotropic, MaximumAnisotropy = 1000 }));
    }

    [TestMethod]
    public void Shaders_ThatAreNotValid_AreRefused()
    {
        var code = File.ReadAllBytes(TestShaders.GetPath("Increment", ShaderStages.Compute));
        Assert.Throws<ArgumentException>(() => GD.CreateShader(new ShaderDescription(ShaderStages.Compute, [])));
        Assert.Throws<ArgumentException>(() => GD.CreateShader(new ShaderDescription(ShaderStages.Compute, code.AsSpan(0, code.Length - 1))));
        Assert.Throws<ArgumentException>(() => GD.CreateShader(new ShaderDescription(ShaderStages.Compute, code.AsSpan(4))));
        Assert.Throws<ArgumentException>(() => GD.CreateShader(new ShaderDescription(ShaderStages.None, code)));
        Assert.Throws<ArgumentException>(() => GD.CreateShader(new ShaderDescription(ShaderStages.Compute | ShaderStages.Vertex, code)));
        Assert.Throws<ArgumentException>(() => GD.CreateShader(new ShaderDescription(ShaderStages.Compute, code, ""u8)));
        Assert.Throws<ArgumentException>(() => GD.CreateShader(new ShaderDescription(ShaderStages.Compute, code, "main\0"u8)));
    }

    [TestMethod]
    public void Pipelines_NeedTheirShaders()
    {
        var shaders = TestShaders.LoadVertexFragment(GD, "FullScreenUInt");
        var compute = TestShaders.LoadCompute(GD, "Increment");
        AssertRefused(shaders[1]);
        AssertRefused(shaders[0], shaders[0]);
        AssertRefused(shaders[0], shaders[1], compute);
        Assert.Throws<GraphicsException>(() => GD.CreateComputePipeline(new ComputePipelineDescription(shaders[0], Array.Empty<ResourceLayout>())));

        void AssertRefused(params Shader[] shaders) => Assert.Throws<GraphicsException>(() => GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone, PrimitiveTopology.TriangleList,
            new ShaderSetDescription([], shaders), Array.Empty<ResourceLayout>(), new OutputDescription(null, new OutputAttachmentDescription(PixelFormat.R32_G32_B32_A32_UInt)))));
    }

    [TestMethod]
    public void ComputePipeline_WithoutLayouts()
    {
        // The shader uses a set: only the checks before Vulkan matter here
        var layout = CreateOutputLayout();
        GD.CreateComputePipeline(new ComputePipelineDescription(TestShaders.LoadCompute(GD, "Increment"), layout));
        Assert.Throws<ArgumentNullException>(() => GD.CreateComputePipeline(default));
        Assert.Throws<ArgumentException>(() => GD.CreateGraphicsPipeline(default));
    }

    [TestMethod]
    public void CopyTexture_Between1DAndAnotherKind_IsRefused()
    {
        var line = GD.CreateTexture(TextureDescription.Texture1D(8, 1, 1, Color, TextureUsage.Sampled));
        var image = GD.CreateTexture(TextureDescription.Texture2D(8, 1, 1, 1, Color, TextureUsage.Sampled));
        var volume = GD.CreateTexture(TextureDescription.Texture3D(8, 1, 1, 1, Color, TextureUsage.Sampled));
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        Assert.Throws<GraphicsException>(() => cb.CopyTexture(line, image));
        Assert.Throws<GraphicsException>(() => cb.CopyTexture(image, line));
        Assert.Throws<GraphicsException>(() => cb.CopyTexture(line, volume));
        cb.CopyTexture(image, volume);
        cb.End();
        GD.Submit(cb);
    }

    [TestMethod]
    public void Updates_FromNull_AreRefused()
    {
        var buffer = GD.CreateBuffer(new BufferDescription(16, BufferUsage.VertexBuffer));
        var texture = GD.CreateTexture(TextureDescription.Texture2D(2, 2, 1, 1, Color, TextureUsage.Sampled));
        Assert.Throws<ArgumentNullException>(() => GD.UpdateBuffer(buffer, 0, (nint)0, 16));
        Assert.Throws<ArgumentNullException>(() => GD.UpdateTexture(texture, (nint)0, 16, 0, 0, 0, 2, 2, 1, 0, 0));
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        Assert.Throws<ArgumentNullException>(() => cb.UpdateBuffer(buffer, 0, (nint)0, 16));
        cb.UpdateBuffer(buffer, 0, (nint)0, 0);
        cb.End();
    }

    [TestMethod]
    public void SizeOfACompressedFormat_Throws() => Assert.Throws<GraphicsException>(() => FormatSizeHelpers.GetSizeInBytes(PixelFormat.BC1_Rgba_UNorm));

    [TestMethod]
    public void WindowHandles_CannotBeNull()
    {
        Assert.Throws<ArgumentException>(() => SwapchainSource.CreateXlib(0, 1));
        Assert.Throws<ArgumentException>(() => SwapchainSource.CreateXlib(1, 0));
        Assert.Throws<ArgumentException>(() => SwapchainSource.CreateWayland(0, 1));
        Assert.Throws<ArgumentException>(() => SwapchainSource.CreateWayland(1, 0));
    }

    [TestMethod]
    public void SpecializationConstant_HasNoUndefinedByte()
    {
        for (var i = 0; i < 100; i++)
        {
            FillStack();
            Assert.AreEqual(1ul, new SpecializationConstant(0, true).Data);
            FillStack();
            Assert.AreEqual(0xFFFFul, new SpecializationConstant(0, ushort.MaxValue).Data);
        }

        static void FillStack()
        {
            Span<byte> bytes = stackalloc byte[1024];
            bytes.Fill(0xCD);
            GC.KeepAlive(bytes[^1]);
        }
    }

    private void CreatePipeline(VertexLayoutDescription vertexLayout)
    {
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("InfoBuffer", ResourceKind.UniformBuffer, ShaderStages.Vertex),
            new ResourceLayoutElementDescription("Ortho", ResourceKind.UniformBuffer, ShaderStages.Vertex)));
        GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone, PrimitiveTopology.PointList,
            new ShaderSetDescription([vertexLayout], TestShaders.LoadVertexFragment(GD, "UIntVertexAttribs")), layout, new OutputDescription(null, new OutputAttachmentDescription(Color))));
    }

    private Pipeline CreatePushConstantGraphicsPipeline(params PushConstantRangeDescription[] ranges)
        => GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone, PrimitiveTopology.TriangleList,
            new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "FullScreenUInt")), Array.Empty<ResourceLayout>(), new OutputDescription(null, new OutputAttachmentDescription(PixelFormat.R32_G32_B32_A32_UInt)))
        { PushConstantRanges = ranges });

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
