// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Tests multi-planar NV12 and P010 textures and <see cref="GraphicsDevice.CreatePlaneView(Texture, int, uint)"/>.
/// </summary>
[TestClass]
public sealed class PlanarTextureTests : GraphicsDeviceTestBase
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct RgbaUInt16(ushort R, ushort G, ushort B, ushort A);

    [TestMethod]
    public void NV12_CreatePlaneView_SamplesLumaAndHalfSizeChroma()
    {
        if (!GD.GetPixelFormatSupport(PixelFormat.NV12, TextureKind.Texture2D, TextureUsage.Sampled, out var props))
        {
            Assert.Inconclusive("The adapter does not support PixelFormat.NV12.");
        }
        Assert.AreEqual(1u, props.MaxMipLevels);
        Assert.IsTrue(props.IsSampleCountSupported(TextureSampleCount.Count1));
        Assert.IsFalse(props.IsSampleCountSupported(TextureSampleCount.Count2));

        const uint Width = 4;
        const uint Height = 4;
        var layers = Math.Min(2u, props.MaxArrayLayers);
        using var texture = GD.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, layers, PixelFormat.NV12, TextureUsage.Sampled));
        Assert.AreEqual(0, texture.PlaneCount);

        for (uint slice = 0; slice < layers; slice++)
        {
            var data = BuildNV12Pattern(Width, Height, slice);
            GD.UpdateTexture(texture, data, 0, 0, 0, Width, Height, 1, 0, slice);
        }

        for (uint slice = 0; slice < layers; slice++)
        {
            using var yView = GD.CreatePlaneView(texture, 0, slice);
            using var uvView = GD.CreatePlaneView(texture, 1, slice);
            Assert.AreEqual(PixelFormat.R8_UNorm, yView.Format);
            Assert.AreEqual(PixelFormat.R8_G8_UNorm, uvView.Format);
            Assert.AreEqual(slice, yView.BaseArrayLayer);
            Assert.AreEqual(1u, yView.ArrayLayers);
            Assert.AreEqual(0u, yView.BaseMipLevel);
            Assert.AreEqual(1u, yView.MipLevels);
            Assert.AreSame(texture, yView.Target);
            Assert.AreEqual(slice, uvView.BaseArrayLayer);

            var pixels = SamplePlanesToRgba8(yView, uvView, Width, Height);
            for (uint py = 0; py < Height; py++)
            {
                for (uint px = 0; px < Width; px++)
                {
                    var expectedY = (byte)(20 + slice * 40 + py * 16 + px * 4);
                    var cx = px / 2;
                    var cy = py / 2;
                    var expectedU = (byte)(60 + slice * 30 + cy * 20 + cx * 10);
                    var expectedV = (byte)(150 + slice * 20 + cy * 15 + cx * 7);
                    var actual = pixels[py * Width + px];
                    Assert.AreEqual(expectedY, actual.R, 1, $"slice={slice} ({px},{py}) Y");
                    Assert.AreEqual(expectedU, actual.G, 1, $"slice={slice} ({px},{py}) U");
                    Assert.AreEqual(expectedV, actual.B, 1, $"slice={slice} ({px},{py}) V");
                    Assert.AreEqual(255, actual.A);
                }
            }
        }
    }

    [TestMethod]
    public void P010_CreatePlaneView_KeepsHigh10BitsIntact()
    {
        if (!GD.GetPixelFormatSupport(PixelFormat.P010, TextureKind.Texture2D, TextureUsage.Sampled, out var props))
        {
            Assert.Inconclusive("The adapter does not support PixelFormat.P010.");
        }
        Assert.AreEqual(1u, props.MaxMipLevels);
        Assert.IsTrue(props.IsSampleCountSupported(TextureSampleCount.Count1));
        Assert.IsFalse(props.IsSampleCountSupported(TextureSampleCount.Count2));

        const uint Width = 4;
        const uint Height = 4;
        var layers = Math.Min(2u, props.MaxArrayLayers);
        using var texture = GD.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, layers, PixelFormat.P010, TextureUsage.Sampled));
        Assert.AreEqual(0, texture.PlaneCount);

        for (uint slice = 0; slice < layers; slice++)
        {
            var data = BuildP010Pattern(Width, Height, slice);
            GD.UpdateTexture(texture, data, 0, 0, 0, Width, Height, 1, 0, slice);
        }

        for (uint slice = 0; slice < layers; slice++)
        {
            using var yView = GD.CreatePlaneView(texture, 0, slice);
            using var uvView = GD.CreatePlaneView(texture, 1, slice);
            Assert.AreEqual(PixelFormat.R16_UNorm, yView.Format);
            Assert.AreEqual(PixelFormat.R16_G16_UNorm, uvView.Format);

            var pixels = SamplePlanesToRgba16(yView, uvView, Width, Height);
            for (uint py = 0; py < Height; py++)
            {
                for (uint px = 0; px < Width; px++)
                {
                    // High 10 bits shifted left by 6
                    var expectedY = (ushort)((100 + slice * 200 + py * 40 + px * 10) << 6);
                    var cx = px / 2;
                    var cy = py / 2;
                    var expectedU = (ushort)((250 + slice * 100 + cy * 50 + cx * 25) << 6);
                    var expectedV = (ushort)((600 + slice * 80 + cy * 40 + cx * 20) << 6);
                    var actual = pixels[py * Width + px];
                    Assert.AreEqual(expectedY, actual.R, 64, $"slice={slice} ({px},{py}) Y");
                    Assert.AreEqual(expectedU, actual.G, 64, $"slice={slice} ({px},{py}) U");
                    Assert.AreEqual(expectedV, actual.B, 64, $"slice={slice} ({px},{py}) V");
                    Assert.AreEqual(65535, actual.A);
                }
            }
        }
    }

    [TestMethod]
    public void NV12_CopyTexture_CopiesBothPlanes()
    {
        if (!GD.GetPixelFormatSupport(PixelFormat.NV12, TextureKind.Texture2D, TextureUsage.Sampled))
        {
            Assert.Inconclusive("The adapter does not support PixelFormat.NV12.");
        }

        const uint Width = 4;
        const uint Height = 4;
        var description = TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.NV12, TextureUsage.Sampled);
        using var source = GD.CreateTexture(description);
        using var destination = GD.CreateTexture(description);
        GD.UpdateTexture(source, BuildNV12Pattern(Width, Height, 0), 0, 0, 0, Width, Height, 1, 0, 0);

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.CopyTexture(source, destination);
        cb.End();
        GD.Submit(cb);

        using var yView = GD.CreatePlaneView(destination, 0);
        using var uvView = GD.CreatePlaneView(destination, 1);
        var pixels = SamplePlanesToRgba8(yView, uvView, Width, Height);
        for (uint py = 0; py < Height; py++)
        {
            for (uint px = 0; px < Width; px++)
            {
                var expectedY = (byte)(20 + py * 16 + px * 4);
                var expectedU = (byte)(60 + (py / 2) * 20 + (px / 2) * 10);
                var expectedV = (byte)(150 + (py / 2) * 15 + (px / 2) * 7);
                var actual = pixels[py * Width + px];
                Assert.AreEqual(expectedY, actual.R, 1);
                Assert.AreEqual(expectedU, actual.G, 1);
                Assert.AreEqual(expectedV, actual.B, 1);
            }
        }
    }

    [TestMethod]
    public void PlanarTexture_Validation_RefusesInvalidUse()
    {
        Assert.Throws<ArgumentNullException>(() => GD.CreatePlaneView(null!, 0, 0));

        using var rgba = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
        Assert.Throws<GraphicsException>(() => GD.CreatePlaneView(rgba, 0, 0));

        foreach (var format in new[] { PixelFormat.NV12, PixelFormat.P010 })
        {
            Assert.IsFalse(GD.GetPixelFormatSupport(format, TextureKind.Texture1D, TextureUsage.Sampled));
            Assert.IsFalse(GD.GetPixelFormatSupport(format, TextureKind.Texture3D, TextureUsage.Sampled));
            Assert.IsFalse(GD.GetPixelFormatSupport(format, TextureKind.Texture2D, TextureUsage.Staging));
            Assert.IsFalse(GD.GetPixelFormatSupport(format, TextureKind.Texture2D, TextureUsage.RenderTarget));
            Assert.IsFalse(GD.GetPixelFormatSupport(format, TextureKind.Texture2D, TextureUsage.Sampled | TextureUsage.Storage));
            Assert.IsFalse(GD.GetPixelFormatSupport(format, TextureKind.Texture2D, TextureUsage.Sampled | TextureUsage.Cubemap));
            Assert.IsFalse(GD.GetPixelFormatSupport(format, TextureKind.Texture2D, TextureUsage.Sampled | TextureUsage.GenerateMipmaps));
            Assert.IsFalse(GD.GetPixelFormatSupport(format, TextureKind.Texture2D, TextureUsage.TransferSource));
            Assert.AreEqual(TextureSampleCount.Count1, GD.GetSampleCountLimit(format, false));

            Assert.Throws<GraphicsException>(() => GD.CreateTexture(TextureDescription.Texture2D(3, 4, 1, 1, format, TextureUsage.Sampled)));
            Assert.Throws<GraphicsException>(() => GD.CreateTexture(TextureDescription.Texture2D(4, 3, 1, 1, format, TextureUsage.Sampled)));
            Assert.Throws<GraphicsException>(() => GD.CreateTexture(TextureDescription.Texture2D(4, 4, 2, 1, format, TextureUsage.Sampled)));
            Assert.Throws<GraphicsException>(() => GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, format, TextureUsage.Sampled, TextureSampleCount.Count2)));
            Assert.Throws<GraphicsException>(() => GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, format, TextureUsage.Staging)));
        }

        // Graphics pipelines must reject planar attachments before native creation
        using var planeLayout = CreatePlaneLayout();
        Assert.Throws<GraphicsException>(() => CreatePlanePipeline(planeLayout, new OutputDescription(null, new OutputAttachmentDescription(PixelFormat.NV12))));
        Assert.Throws<GraphicsException>(() => CreatePlanePipeline(planeLayout, new OutputDescription(new OutputAttachmentDescription(PixelFormat.P010))));

        if (!GD.GetPixelFormatSupport(PixelFormat.NV12, TextureKind.Texture2D, TextureUsage.Sampled, out var nv12Props))
        {
            return;
        }

        var nv12Layers = Math.Min(2u, nv12Props.MaxArrayLayers);
        using var nv12 = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, nv12Layers, PixelFormat.NV12, TextureUsage.Sampled | TextureUsage.MutableFormat));
        Assert.Throws<ArgumentOutOfRangeException>(() => GD.CreatePlaneView(nv12, -1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => GD.CreatePlaneView(nv12, 2, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => GD.CreatePlaneView(nv12, 0, nv12Layers));
        Assert.Throws<GraphicsException>(() => GD.CreateTextureView(nv12));
        Assert.Throws<GraphicsException>(() => GD.CreateTextureView(new TextureViewDescription(nv12, PixelFormat.R8_UNorm)));

        using var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Tex", ResourceKind.TextureReadOnly, ShaderStages.Fragment)));
        Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(layout, nv12)));

        // Odd region updates and clears are refused
        Assert.Throws<GraphicsException>(() => GD.UpdateTexture(nv12, new byte[24], 1, 0, 0, 2, 2, 1, 0, 0));
        Assert.Throws<GraphicsException>(() => GD.UpdateTexture(nv12, new byte[24], 0, 0, 0, 3, 2, 1, 0, 0));
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        Assert.Throws<GraphicsException>(() => cb.ClearTexture(nv12));
        Assert.Throws<GraphicsException>(() => cb.CopyTexture(nv12, rgba));
        cb.End();
    }

    [TestMethod]
    public void NV12_PlaneViews_SteadyState_DoesNotAllocate()
    {
        if (!GD.GetPixelFormatSupport(PixelFormat.NV12, TextureKind.Texture2D, TextureUsage.Sampled))
        {
            Assert.Inconclusive("The adapter does not support PixelFormat.NV12.");
        }

        const uint Width = 4;
        const uint Height = 4;
        using var texture = GD.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.NV12, TextureUsage.Sampled));
        GD.UpdateTexture(texture, BuildNV12Pattern(Width, Height, 0), 0, 0, 0, Width, Height, 1, 0, 0);
        using var yView = GD.CreatePlaneView(texture, 0);
        using var uvView = GD.CreatePlaneView(texture, 1);

        using var target = GD.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        using var fb = GD.CreateFramebuffer(new FramebufferDescription(null, target));
        using var layout = CreatePlaneLayout();
        using var set = GD.CreateResourceSet(new ResourceSetDescription(layout, yView, uvView, GD.PointSampler));
        using var pipeline = CreatePlanePipeline(layout, fb.OutputDescription);
        using var cb = GD.CreateCommandBuffer();

        for (var i = 0; i < 4; i++)
        {
            RecordAndSubmit();
        }
        GD.WaitForIdle();

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10; i++)
        {
            RecordAndSubmit();
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        GD.WaitForIdle();
        Assert.AreEqual(0L, allocated);

        void RecordAndSubmit()
        {
            cb.Begin(CommandBufferBeginFlags.OneTime);
            cb.SetFramebuffer(fb);
            cb.SetPipeline(pipeline);
            cb.SetGraphicsResourceSet(0, set);
            cb.Draw(4);
            cb.End();
            GD.Submit(cb).Wait();
        }
    }

    private static byte[] BuildNV12Pattern(uint width, uint height, uint slice)
    {
        var ySize = (int)(width * height);
        var uvSize = (int)((width / 2) * (height / 2) * 2);
        var data = new byte[ySize + uvSize];
        for (uint py = 0; py < height; py++)
        {
            for (uint px = 0; px < width; px++)
            {
                data[py * width + px] = (byte)(20 + slice * 40 + py * 16 + px * 4);
            }
        }
        for (uint cy = 0; cy < height / 2; cy++)
        {
            for (uint cx = 0; cx < width / 2; cx++)
            {
                var idx = ySize + (int)((cy * (width / 2) + cx) * 2);
                data[idx] = (byte)(60 + slice * 30 + cy * 20 + cx * 10);
                data[idx + 1] = (byte)(150 + slice * 20 + cy * 15 + cx * 7);
            }
        }
        return data;
    }

    private static ushort[] BuildP010Pattern(uint width, uint height, uint slice)
    {
        var yCount = (int)(width * height);
        var uvCount = (int)((width / 2) * (height / 2) * 2);
        var data = new ushort[yCount + uvCount];
        for (uint py = 0; py < height; py++)
        {
            for (uint px = 0; px < width; px++)
            {
                data[py * width + px] = (ushort)((100 + slice * 200 + py * 40 + px * 10) << 6);
            }
        }
        for (uint cy = 0; cy < height / 2; cy++)
        {
            for (uint cx = 0; cx < width / 2; cx++)
            {
                var idx = yCount + (int)((cy * (width / 2) + cx) * 2);
                data[idx] = (ushort)((250 + slice * 100 + cy * 50 + cx * 25) << 6);
                data[idx + 1] = (ushort)((600 + slice * 80 + cy * 40 + cx * 20) << 6);
            }
        }
        return data;
    }

    private ResourceLayout CreatePlaneLayout() => GD.CreateResourceLayout(new ResourceLayoutDescription(
        new ResourceLayoutElementDescription("PlaneY", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
        new ResourceLayoutElementDescription("PlaneUV", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
        new ResourceLayoutElementDescription("PlaneSampler", ResourceKind.Sampler, ShaderStages.Fragment)));

    private Pipeline CreatePlanePipeline(ResourceLayout layout, OutputDescription outputs) => GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
        BlendStateDescription.SingleOverrideBlend,
        DepthStencilStateDescription.Disabled,
        RasterizerStateDescription.CullNone,
        PrimitiveTopology.TriangleStrip,
        new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "FullScreenBlit", "SampleTwoPlanes")),
        layout,
        outputs));

    private RgbaByte[] SamplePlanesToRgba8(TextureView yView, TextureView uvView, uint width, uint height)
    {
        using var target = GD.CreateTexture(TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        using var staging = GD.CreateTexture(TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Staging));
        RenderPlanes(yView, uvView, target, staging);
        var map = GD.Map<RgbaByte>(staging, MapMode.Read);
        var result = new RgbaByte[width * height];
        for (uint py = 0; py < height; py++)
        {
            for (uint px = 0; px < width; px++) result[py * width + px] = map[px, py];
        }
        GD.Unmap(staging);
        return result;
    }

    private RgbaUInt16[] SamplePlanesToRgba16(TextureView yView, TextureView uvView, uint width, uint height)
    {
        if (GD.GetPixelFormatSupport(PixelFormat.R16_G16_B16_A16_UNorm, TextureKind.Texture2D, TextureUsage.RenderTarget))
        {
            using var target = GD.CreateTexture(TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.R16_G16_B16_A16_UNorm, TextureUsage.RenderTarget));
            using var staging = GD.CreateTexture(TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.R16_G16_B16_A16_UNorm, TextureUsage.Staging));
            RenderPlanes(yView, uvView, target, staging);
            var map = GD.Map<RgbaUInt16>(staging, MapMode.Read);
            var result = new RgbaUInt16[width * height];
            for (uint py = 0; py < height; py++)
            {
                for (uint px = 0; px < width; px++) result[py * width + px] = map[px, py];
            }
            GD.Unmap(staging);
            return result;
        }

        using var floatTarget = GD.CreateTexture(TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.R32_G32_B32_A32_Float, TextureUsage.RenderTarget));
        using var floatStaging = GD.CreateTexture(TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.R32_G32_B32_A32_Float, TextureUsage.Staging));
        RenderPlanes(yView, uvView, floatTarget, floatStaging);
        var floatMap = GD.Map<RgbaFloat>(floatStaging, MapMode.Read);
        var converted = new RgbaUInt16[width * height];
        for (uint py = 0; py < height; py++)
        {
            for (uint px = 0; px < width; px++)
            {
                var c = floatMap[px, py];
                converted[py * width + px] = new RgbaUInt16(
                    (ushort)MathF.Round(c.R * 65535f),
                    (ushort)MathF.Round(c.G * 65535f),
                    (ushort)MathF.Round(c.B * 65535f),
                    (ushort)MathF.Round(c.A * 65535f));
            }
        }
        GD.Unmap(floatStaging);
        return converted;
    }

    private void RenderPlanes(TextureView yView, TextureView uvView, Texture target, Texture staging)
    {
        using var fb = GD.CreateFramebuffer(new FramebufferDescription(null, target));
        using var layout = CreatePlaneLayout();
        using var set = GD.CreateResourceSet(new ResourceSetDescription(layout, yView, uvView, GD.PointSampler));
        using var pipeline = CreatePlanePipeline(layout, fb.OutputDescription);
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetFramebuffer(fb);
        cb.SetPipeline(pipeline);
        cb.SetGraphicsResourceSet(0, set);
        cb.Draw(4);
        cb.CopyTexture(target, staging);
        cb.End();
        GD.Submit(cb).Wait();
    }
}
