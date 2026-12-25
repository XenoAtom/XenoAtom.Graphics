// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Draws with arrays of textures and of samplers: each texel of the target reads another texture.
/// </summary>
[TestClass]
public sealed class TextureArrayTests : GraphicsDeviceTestBase
{
    private const uint Columns = 40;
    private const GraphicsFeatures ShaderFeatures = GraphicsFeatures.SampledImageArrayNonUniformIndexing | GraphicsFeatures.RuntimeSizedArrays;

    private static readonly RgbaByte Background = new(1, 2, 3, 4);

    /// <summary>
    /// 1000 textures in one draw when the adapter can, and in as many draws as it needs otherwise.
    /// </summary>
    [TestMethod]
    [DataRow(uint.MaxValue, true)]
    [DataRow(uint.MaxValue, false)]
    [DataRow(300u, true)]
    [DataRow(300u, false)]
    [DataRow(16u, false)]
    [DataRow(uint.MaxValue, false, 128u)]
    public void ThousandTextures_AreDrawn(uint maxTexturesPerStage, bool usesSets, uint maxResourcesPerStage = uint.MaxValue)
    {
        const int TextureCount = 1000;
        RequireArrays(GraphicsFeatures.PartiallyBoundArrays);
        var limits = GD.Adapter.Limits;
        GD.Adapter.Limits = limits with
        {
            MaxTexturesPerStage = Math.Min(limits.MaxTexturesPerStage, maxTexturesPerStage),
            MaxResourcesPerStage = Math.Min(limits.MaxResourcesPerStage, maxResourcesPerStage)
        };

        var arraySize = (int)Math.Min(TextureCount, MaxTextureCount);
        var textures = CreateTextures(TextureCount);
        var scene = new Scene(GD, TextureCount, (uint)arraySize);
        var expectedDrawCount = (TextureCount + arraySize - 1) / arraySize;
        var drawCount = 0;
        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        scene.Begin(commands);
        for (var first = 0; first < TextureCount; first += arraySize)
        {
            // The last draw may have less textures than the array
            BindableResource[] resources = [GD.PointSampler, .. textures.Skip(first).Take(arraySize)];
            if (usesSets) commands.SetGraphicsResourceSet(0, GD.CreateResourceSet(new ResourceSetDescription(scene.Layout, resources)));
            else commands.SetGraphicsResources(0, resources);
            scene.Draw(commands, first, resources.Length - 1);
            drawCount++;
        }
        commands.End();
        GD.Submit(commands);

        TestContext!.WriteLine($"{drawCount} draws with arrays of {arraySize} textures");
        Assert.AreEqual(expectedDrawCount, drawCount);
        var texels = scene.ReadTexels();
        for (var i = 0; i < TextureCount; i++) Assert.AreEqual(GetColor(i), texels[i], $"Texture {i}");
    }

    /// <summary>
    /// More holes than the writes that are given together to Vulkan.
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PlacesWithoutResource_AreNotUsed(bool usesSets)
    {
        const int TextureCount = 200;
        RequireArrays(GraphicsFeatures.PartiallyBoundArrays, TextureCount + 50);
        var textures = CreateTextures(TextureCount);
        var scene = new Scene(GD, TextureCount, TextureCount + 50);

        // The same objects have used other textures, which do not exist any more
        using var commands = GD.CreateCommandBuffer();
        var oldTextures = CreateTextures(TextureCount);
        BindableResource[] oldResources = [GD.PointSampler, .. oldTextures];
        commands.Begin();
        scene.Begin(commands);
        commands.SetGraphicsResources(0, oldResources);
        scene.Draw(commands, 0, TextureCount);
        commands.End();
        GD.Submit(commands).Wait();
        commands.Reset();
        GD.CreateResourceSet(new ResourceSetDescription(scene.Layout, oldResources)).Dispose();
        foreach (var texture in oldTextures) texture.Dispose();
        GD.Refresh();

        var resources = new BindableResource[1 + TextureCount];
        resources[0] = GD.PointSampler;
        for (var i = 0; i < TextureCount; i++)
        {
            if (i % 3 != 0) resources[1 + i] = textures[i];
        }

        commands.Begin();
        scene.Begin(commands);
        if (usesSets) commands.SetGraphicsResourceSet(0, GD.CreateResourceSet(new ResourceSetDescription(scene.Layout, resources)));
        else commands.SetGraphicsResources(0, resources);

        // The holes are covered by draws that do not use them
        for (var i = 0; i < TextureCount; i++)
        {
            if (i % 3 == 0) continue;
            scene.Draw(commands, 0, 1, firstIndex: i);
        }
        commands.End();
        GD.Submit(commands);
        var texels = scene.ReadTexels();
        for (var i = 0; i < TextureCount; i++) Assert.AreEqual(i % 3 == 0 ? Background : GetColor(i), texels[i], $"Texture {i}");
    }

    /// <summary>
    /// The recording itself writes the textures of the array, before and between the draws.
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void WrittenTextures_AreSeenByTheNextDraw(bool usesSets)
    {
        const int TextureCount = 64;
        RequireArrays(textureCount: TextureCount);
        var textures = CreateTextures(TextureCount, TextureUsage.Sampled | TextureUsage.RenderTarget);
        var framebuffers = Array.ConvertAll(textures, texture => GD.CreateFramebuffer(new FramebufferDescription(null, texture)));
        var source = GD.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
        GD.UpdateTexture(source, [RgbaByte.Blue], 0, 0, 0, 1, 1, 1, 0, 0);
        var first = new Scene(GD, TextureCount, TextureCount);
        var second = new Scene(GD, TextureCount, TextureCount);
        BindableResource[] resources = [GD.PointSampler, .. textures];
        var set = GD.CreateResourceSet(new ResourceSetDescription(first.Layout, resources));

        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        for (var i = 0; i < TextureCount; i += 2)
        {
            commands.SetFramebuffer(framebuffers[i]);
            commands.ClearColorTarget(0, RgbaFloat.Red);
        }
        Draw(first);

        // Two textures have other colors for the second draw, by a copy and as a target
        commands.CopyTexture(source, textures[1]);
        commands.SetFramebuffer(framebuffers[TextureCount - 1]);
        commands.ClearColorTarget(0, RgbaFloat.Green);
        Draw(second);
        commands.End();
        GD.Submit(commands);

        var texels = first.ReadTexels();
        for (var i = 0; i < TextureCount; i++) Assert.AreEqual(i % 2 == 0 ? RgbaByte.Red : GetColor(i), texels[i], $"Texture {i}");
        texels = second.ReadTexels();
        for (var i = 0; i < TextureCount; i++)
        {
            Assert.AreEqual(i == 1 ? RgbaByte.Blue : i == TextureCount - 1 ? RgbaByte.Green : i % 2 == 0 ? RgbaByte.Red : GetColor(i), texels[i], $"Texture {i}");
        }

        void Draw(Scene scene)
        {
            scene.Begin(commands);
            if (usesSets) commands.SetGraphicsResourceSet(0, set);
            else commands.SetGraphicsResources(0, resources);
            scene.Draw(commands, 0, TextureCount);
        }
    }

    /// <summary>
    /// No pass makes all the writes visible before a dispatch: the barriers come from the resources of the array.
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void WrittenTextures_AreSeenByTheNextDispatch(bool usesSets)
    {
        const int TextureCount = 64;
        RequireArrays(textureCount: TextureCount);
        var textures = CreateTextures(TextureCount);
        var newTextures = CreateTextures(TextureCount * 2)[TextureCount..];
        var arrayLayout = GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Textures", ResourceKind.TextureReadOnly, ShaderStages.Compute) { Count = TextureCount }));
        var bufferLayout = GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Destination", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute)));
        var pipeline = GD.CreateComputePipeline(new ComputePipelineDescription(TestShaders.LoadCompute(GD, "TextureArray"), [arrayLayout, bufferLayout]));
        var destination = GD.CreateBuffer(new BufferDescription(TextureCount * 4, BufferUsage.StructuredBufferReadWrite));
        var resources = Array.ConvertAll(textures, texture => (BindableResource)texture);
        var set = GD.CreateResourceSet(new ResourceSetDescription(arrayLayout, resources));
        Assert.AreEqual(TextureCount, set.Uses.Reads.Length); // The validation layers do not check the layouts in an array that a shader indexes

        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.SetPipeline(pipeline);
        for (var i = 0; i < 2; i++)
        {
            if (usesSets) commands.SetComputeResourceSet(0, set);
            else commands.SetComputeResources(0, resources);
            commands.SetComputeResources(1, destination);
            commands.Dispatch(TextureCount, 1, 1);
            if (i == 0)
            {
                for (var j = 0; j < TextureCount; j += 3) commands.CopyTexture(newTextures[j], textures[j]);
            }
        }
        commands.End();
        GD.Submit(commands);

        var readback = GetReadback(destination);
        var texels = GD.Map<RgbaByte>(readback, MapMode.Read);
        for (var i = 0; i < TextureCount; i++) Assert.AreEqual(GetColor(i % 3 == 0 ? TextureCount + i : i), texels[i], $"Texture {i}");
        GD.Unmap(readback);
    }

    [TestMethod]
    public void TargetOfTheFramebuffer_CannotBeInTheArray()
    {
        RequireArrays(GraphicsFeatures.PartiallyBoundArrays);
        var scene = new Scene(GD, 4, 4);
        var textures = CreateTextures(3);
        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        scene.Begin(commands);
        commands.SetGraphicsResources(0, [GD.PointSampler, .. textures, scene.Target]);
        Assert.Throws<GraphicsException>(() => scene.Draw(commands, 0, 3));

        // Its place can be left empty
        commands.Begin();
        scene.Begin(commands);
        commands.SetGraphicsResources(0, [GD.PointSampler, .. textures, default]);
        scene.Draw(commands, 0, 3);
        commands.End();
        GD.Submit(commands);
        var texels = scene.ReadTexels();
        for (var i = 0; i < 4; i++) Assert.AreEqual(i == 3 ? Background : GetColor(i), texels[i]);
    }

    [TestMethod]
    public void SameTexture_InAllThePlaces()
    {
        const int Count = 100;
        RequireArrays(textureCount: Count);
        var textures = CreateTextures(2);
        var scene = new Scene(GD, Count, Count);
        var set = GD.CreateResourceSet(new ResourceSetDescription(scene.Layout, [GD.PointSampler, .. Enumerable.Range(0, Count).Select(i => (BindableResource)textures[i == 50 ? 0 : 1])]));
        Assert.AreEqual(3, set.Uses.Reads.Length);

        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        scene.Begin(commands);
        commands.SetGraphicsResourceSet(0, set);
        scene.Draw(commands, 0, Count);
        commands.End();
        GD.Submit(commands);
        var texels = scene.ReadTexels();
        for (var i = 0; i < Count; i++) Assert.AreEqual(GetColor(i == 50 ? 0 : 1), texels[i]);
    }

    /// <summary>
    /// The elements after an array have their own places, and their dynamic offsets.
    /// </summary>
    [TestMethod]
    public void SamplersAndBufferAfterAnArray_AreFound()
    {
        RequireArrays();
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Samplers", ResourceKind.Sampler, ShaderStages.Fragment) { Count = 2 },
            new ResourceLayoutElementDescription("Textures", ResourceKind.TextureReadOnly, ShaderStages.Fragment) { Count = 3 },
            new ResourceLayoutElementDescription("Offset", ResourceKind.UniformBuffer, ShaderStages.Fragment, ResourceLayoutElementOptions.DynamicBinding)));
        var textures = new Texture[3];
        for (var i = 0; i < textures.Length; i++)
        {
            textures[i] = GD.CreateTexture(TextureDescription.Texture2D(2, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
            GD.UpdateTexture(textures[i], [new RgbaByte(0, (byte)(i * 20), 0, 0), new RgbaByte(200, (byte)(i * 20), 0, 0)], 0, 0, 0, 2, 1, 1, 0, 0);
        }
        var alignment = Math.Max(GD.UniformBufferMinOffsetAlignment, 16);
        var buffer = GD.CreateBuffer(new BufferDescription(alignment * 2, BufferUsage.UniformBuffer));
        GD.UpdateBuffer(buffer, 0, RgbaFloat.Black);
        GD.UpdateBuffer(buffer, alignment, new RgbaFloat(0, 0, 1, 1));
        var linearSampler = GD.CreateSampler(new SamplerDescription(SamplerAddressMode.Clamp, SamplerAddressMode.Clamp, SamplerAddressMode.Clamp, SamplerFilter.MinLinear_MagLinear_MipPoint, null, 0, 0, 0, 0,
            SamplerBorderColor.TransparentBlack));
        var scene = new Scene(GD, 6, 0, layout, "SamplerArray");
        var set = GD.CreateResourceSet(new ResourceSetDescription(layout, GD.PointSampler, linearSampler, textures[0], textures[1], textures[2], new DeviceBufferRange(buffer, 0, 16)));

        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        scene.Begin(commands);
        Assert.Throws<GraphicsException>(() => commands.SetGraphicsResourceSet(0, set, alignment + 1));
        Assert.Throws<GraphicsException>(() => commands.SetGraphicsResourceSet(0, set, alignment * 2));
        commands.SetGraphicsResourceSet(0, set, alignment);
        scene.Draw(commands, 0, 6);
        commands.End();
        GD.Submit(commands);
        var texels = scene.ReadTexels();
        for (var i = 0; i < 6; i++)
        {
            var isLinear = i % 2 == 1;
            Assert.AreEqual(i / 2 * 20, texels[i].G);
            Assert.AreEqual(255, texels[i].B);
            if (isLinear) Assert.AreEqual(100, texels[i].R, 2);
            else Assert.IsTrue(texels[i].R is 0 or 200, texels[i].ToString());
        }
    }

    [TestMethod]
    public void Resources_MustMatchTheArrays()
    {
        var layout = CreateLayout(GD, 4);
        var textures = CreateTextures(5);
        var hasPartiallyBound = (GD.Features & GraphicsFeatures.PartiallyBoundArrays) != 0;
        GD.CreateResourceSet(new ResourceSetDescription(layout, [GD.PointSampler, .. textures[..4]]));
        AssertRefused(layout, GD.PointSampler, textures[0], textures[1], textures[2], textures[3], textures[4]);
        AssertRefused(layout);
        AssertRefused(layout, default, textures[0], textures[1], textures[2], textures[3]);
        AssertRefused(layout, GD.PointSampler, textures[0], textures[1], textures[2], GD.PointSampler);
        AssertRefused(layout, textures[0], textures[1], textures[2], textures[3], GD.PointSampler);
        if (hasPartiallyBound) GD.CreateResourceSet(new ResourceSetDescription(layout, GD.PointSampler));

        // Only the last element can be omitted
        var last = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Textures", ResourceKind.TextureReadOnly, ShaderStages.Fragment) { Count = 2 },
            new ResourceLayoutElementDescription("Sampler", ResourceKind.Sampler, ShaderStages.Fragment)));
        AssertRefused(last, textures[0]);
        AssertRefused(last, textures[0], textures[1]);
        AssertRefused(last, textures[0], GD.PointSampler);

        void AssertRefused(ResourceLayout resourceLayout, params BindableResource[] resources)
            => Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(resourceLayout, resources)));
    }

    [TestMethod]
    public void PlacesWithoutResource_NeedTheirFeature()
    {
        using var device = GD.Adapter.CreateDevice(new GraphicsDeviceOptions { OptionalFeatures = GraphicsFeatures.Default & ~GraphicsFeatures.PartiallyBoundArrays });
        using var layout = CreateLayout(device, 2);
        using var texture = device.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
        device.CreateResourceSet(new ResourceSetDescription(layout, device.PointSampler, texture, texture)).Dispose();
        Assert.Throws<GraphicsException>(() => device.CreateResourceSet(new ResourceSetDescription(layout, device.PointSampler, texture)));
        var exception = Assert.Throws<GraphicsException>(() => device.CreateResourceSet(new ResourceSetDescription(layout, device.PointSampler, texture, default)));
        StringAssert.Contains(exception.Message, nameof(GraphicsFeatures.PartiallyBoundArrays));
    }

    private static void AssertRefused(Action action, string message) => StringAssert.Contains(Assert.Throws<GraphicsException>(action).Message, message);

    private ResourceLayout CreateLayout(ResourceKind kind, ShaderStages stages, uint count)
        => GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Array", kind, stages) { Count = count }));

    [TestMethod]
    public void Layout_IsLimited()
    {
        GD.Adapter.Limits = GD.Adapter.Limits with { MaxTexturesPerStage = 16, MaxTexturesPerPipeline = 26, MaxSamplersPerStage = 5, MaxSamplersPerPipeline = 7, MaxResourcesPerStage = 20 };
        var textures = CreateLayout(ResourceKind.TextureReadOnly, ShaderStages.Fragment, 16);
        AssertRefused(() => CreateLayout(ResourceKind.TextureReadOnly, ShaderStages.Fragment, 17), nameof(GraphicsLimits.MaxTexturesPerStage));
        AssertRefused(() => CreateLayout(ResourceKind.TextureReadOnly, ShaderStages.Fragment, uint.MaxValue), nameof(GraphicsLimits.MaxTexturesPerStage));
        AssertRefused(() => CreateLayout(ResourceKind.Sampler, ShaderStages.Vertex, 6), nameof(GraphicsLimits.MaxSamplersPerStage));

        // The sum of the layouts matters for a pipeline
        var target = new OutputDescription(null, new OutputAttachmentDescription(PixelFormat.R8_G8_B8_A8_UNorm));
        CreatePipeline(target, textures, CreateLayout(ResourceKind.TextureReadOnly, ShaderStages.Vertex, 10));
        AssertRefused(() => CreatePipeline(target, textures, CreateLayout(ResourceKind.TextureReadOnly, ShaderStages.Fragment, 1)), nameof(GraphicsLimits.MaxTexturesPerStage));
        AssertRefused(() => CreatePipeline(target, textures, CreateLayout(ResourceKind.TextureReadOnly, ShaderStages.Vertex, 11)), nameof(GraphicsLimits.MaxTexturesPerPipeline));
        AssertRefused(() => CreatePipeline(target, CreateLayout(ResourceKind.Sampler, ShaderStages.Vertex, 5), CreateLayout(ResourceKind.Sampler, ShaderStages.Fragment, 3)), nameof(GraphicsLimits.MaxSamplersPerPipeline));

        // 16 textures, 3 buffers and the target
        var buffers = GD.CreateResourceLayout(new ResourceLayoutDescription(
            [.. Enumerable.Range(0, 3).Select(i => new ResourceLayoutElementDescription($"Buffer{i}", ResourceKind.UniformBuffer, ShaderStages.Fragment))]));
        CreatePipeline(target, textures, buffers, CreateLayout(ResourceKind.Sampler, ShaderStages.Fragment, 5));
        AssertRefused(() => CreatePipeline(new OutputDescription(null, target.ColorAttachments[0], target.ColorAttachments[0]), textures, buffers), nameof(GraphicsLimits.MaxResourcesPerStage));

        // The limit on resources is for stages that the pipeline runs, not every stage of a shared layout.
        GD.Adapter.Limits = GD.Adapter.Limits with { MaxResourcesPerStage = 1 };
        var compute = CreateLayout(ResourceKind.TextureReadOnly, ShaderStages.Compute, 2);
        CreatePipeline(target, compute);
        AssertRefused(() => CreatePipeline(target, textures), nameof(GraphicsLimits.MaxResourcesPerStage));

        void CreatePipeline(OutputDescription outputs, params ResourceLayout[] layouts)
            => GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
                new BlendStateDescription(RgbaFloat.Black, [.. Enumerable.Repeat(BlendAttachmentDescription.OverrideBlend, outputs.ColorAttachments.Length)]),
                DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone, PrimitiveTopology.TriangleList,
                new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "FullScreenUInt", "FullScreenColor")), layouts, outputs)
            {
                PushConstantRanges = [new PushConstantRangeDescription(ShaderStages.Fragment, 0, 16)]
            });
    }

    [TestMethod]
    public void Layout_IsLimited_WhenTheAdapterHasNoLimit()
    {
        // Some drivers have the largest value for all of them: the sum of the counts then does not fit in an integer
        GD.Adapter.Limits = GD.Adapter.Limits with
        {
            MaxTexturesPerStage = uint.MaxValue, MaxTexturesPerPipeline = uint.MaxValue, MaxSamplersPerStage = uint.MaxValue, MaxSamplersPerPipeline = uint.MaxValue, MaxResourcesPerStage = uint.MaxValue
        };
        AssertRefused(() => CreateLayout(ResourceKind.TextureReadOnly, ShaderStages.Fragment, uint.MaxValue), "more resources than a set can have");
        AssertRefused(() => GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Textures", ResourceKind.TextureReadOnly, ShaderStages.Fragment) { Count = 1u << 31 },
            new ResourceLayoutElementDescription("Samplers", ResourceKind.Sampler, ShaderStages.Fragment) { Count = 1u << 31 })), "more resources than a set can have");
    }

    [TestMethod]
    [DataRow(ResourceKind.UniformBuffer)]
    [DataRow(ResourceKind.StructuredBufferReadOnly)]
    [DataRow(ResourceKind.StructuredBufferReadWrite)]
    [DataRow(ResourceKind.TextureReadWrite)]
    public void ArrayOfAnotherKind_IsRefused(ResourceKind kind)
        => Assert.Throws<GraphicsException>(() => GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Array", kind, ShaderStages.Compute) { Count = 2 })));

    [TestMethod]
    public void ElementDescription_HasOneResourceByDefault()
    {
        var element = new ResourceLayoutElementDescription("Texture", ResourceKind.TextureReadOnly, ShaderStages.Fragment);
        Assert.AreEqual(1u, element.Count);
        Assert.AreEqual(1u, default(ResourceLayoutElementDescription).Count);
        Assert.AreEqual(element, element with { Count = 1 });
        Assert.AreNotEqual(element, element with { Count = 2 });
        Assert.Throws<ArgumentOutOfRangeException>(() => element.Count = 0);

        var layout = CreateLayout(GD, 3);
        Assert.IsTrue(layout.IsCompatibleWith(CreateLayout(GD, 3)));
        Assert.IsFalse(layout.IsCompatibleWith(CreateLayout(GD, 4)));
    }

    [TestMethod]
    public void RecordAndSubmit_DoNotAllocate()
    {
        const int TextureCount = 500;
        RequireArrays(GraphicsFeatures.PartiallyBoundArrays, TextureCount);
        var scene = new Scene(GD, TextureCount, TextureCount);
        BindableResource[] full = [GD.PointSampler, .. CreateTextures(TextureCount)];
        var partial = full[..^10];
        partial[20] = default;
        var set = GD.CreateResourceSet(new ResourceSetDescription(scene.Layout, full));
        using var commands = GD.CreateCommandBuffer();

        void Frame()
        {
            commands.Begin();
            scene.Begin(commands);
            commands.SetGraphicsResources(0, full);
            scene.Draw(commands, 0, TextureCount);
            commands.SetGraphicsResources(0, partial);
            scene.Draw(commands, 0, 10);
            commands.SetGraphicsResourceSet(0, set);
            scene.Draw(commands, 0, TextureCount);
            commands.End();
            GD.Submit(commands).Wait();
        }

        for (var i = 0; i < 50; i++) Frame();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 50; i++) Frame();
        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    // The target of a draw, or the destination buffer of a dispatch, counts as one more resource.
    private uint MaxTextureCount => Math.Min(GD.Adapter.Limits.MaxResourcesPerStage - 1, Math.Min(GD.Adapter.Limits.MaxTexturesPerStage, GD.Adapter.Limits.MaxTexturesPerPipeline));

    private void RequireArrays(GraphicsFeatures features = GraphicsFeatures.None, uint textureCount = 0)
    {
        if (textureCount > MaxTextureCount) Assert.Inconclusive($"The adapter supports {MaxTextureCount} textures, not {textureCount}.");
        features |= ShaderFeatures;
        if ((GD.Features & features) != features) Assert.Inconclusive($"{features & ~GD.Features} is not supported.");
    }

    private static RgbaByte GetColor(int index) => new((byte)index, (byte)(index >> 8), (byte)(255 - index % 251), 255);

    private Texture[] CreateTextures(int count, TextureUsage usage = TextureUsage.Sampled)
    {
        var textures = new Texture[count];
        for (var i = 0; i < count; i++)
        {
            textures[i] = GD.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, usage));
            GD.UpdateTexture(textures[i], [GetColor(i)], 0, 0, 0, 1, 1, 1, 0, 0);
        }
        return textures;
    }

    private static ResourceLayout CreateLayout(GraphicsDevice device, uint textureCount) => device.CreateResourceLayout(new ResourceLayoutDescription(
        new ResourceLayoutElementDescription("Sampler", ResourceKind.Sampler, ShaderStages.Fragment),
        new ResourceLayoutElementDescription("Textures", ResourceKind.TextureReadOnly, ShaderStages.Fragment) { Count = textureCount }));

    /// <summary>
    /// A target with one texel per texture.
    /// </summary>
    private sealed class Scene
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Constants
        {
            public uint FirstCell;
            public uint Columns;
            public uint Rows;
        }

        private readonly GraphicsDevice _device;
        private readonly Framebuffer _framebuffer;
        private readonly Pipeline _pipeline;

        public Scene(GraphicsDevice device, int cellCount, uint arraySize, ResourceLayout? layout = null, string fragmentShader = "TextureArray")
        {
            _device = device;
            var rows = ((uint)cellCount + Columns - 1) / Columns;
            Layout = layout ?? CreateLayout(device, arraySize);
            Target = device.CreateTexture(TextureDescription.Texture2D(Columns, rows, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget | TextureUsage.Sampled));
            _framebuffer = device.CreateFramebuffer(new FramebufferDescription(null, Target));
            _pipeline = device.CreateGraphicsPipeline(new GraphicsPipelineDescription(BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone,
                PrimitiveTopology.TriangleList, new ShaderSetDescription([], TestShaders.LoadVertexFragment(device, "TextureArray", fragmentShader)), [Layout], _framebuffer.OutputDescription)
            {
                PushConstantRanges = [new PushConstantRangeDescription(ShaderStages.Vertex, 0, 12)]
            });
        }

        public ResourceLayout Layout { get; }

        public Texture Target { get; }

        public void Begin(CommandBuffer commands)
        {
            commands.SetFramebuffer(_framebuffer);
            commands.ClearColorTarget(0, new RgbaFloat(Background.R / 255f, Background.G / 255f, Background.B / 255f, Background.A / 255f));
            commands.SetPipeline(_pipeline);
        }

        public void Draw(CommandBuffer commands, int firstCell, int count, int firstIndex = 0)
        {
            commands.PushConstant(ShaderStages.Vertex, new Constants { FirstCell = (uint)firstCell, Columns = Columns, Rows = Target.Height });
            commands.Draw(6, (uint)count, 0, (uint)firstIndex);
        }

        public RgbaByte[] ReadTexels()
        {
            var staging = _device.CreateTexture(TextureDescription.Texture2D(Target.Width, Target.Height, 1, 1, Target.Format, TextureUsage.Staging));
            using var commands = _device.CreateCommandBuffer();
            commands.Begin();
            commands.CopyTexture(Target, staging);
            commands.End();
            _device.Submit(commands).Wait();
            var map = _device.Map<RgbaByte>(staging, MapMode.Read);
            var texels = new RgbaByte[Target.Width * Target.Height];
            for (var i = 0; i < texels.Length; i++) texels[i] = map[(uint)i % Columns, (uint)i / Columns];
            _device.Unmap(staging);
            return texels;
        }
    }
}
