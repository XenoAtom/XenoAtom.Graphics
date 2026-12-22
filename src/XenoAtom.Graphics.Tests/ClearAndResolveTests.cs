// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Tests the clears of each type of target, and the resolves of the multisample ones.
/// </summary>
[TestClass]
public class ClearAndResolveTests : GraphicsDeviceTestBase
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Clear_OfAnUnsignedTarget(bool isAfterDraw)
    {
        var target = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R32_G32_B32_A32_UInt, TextureUsage.RenderTarget));
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, target));
        var pipeline = GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone, PrimitiveTopology.TriangleList,
            new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "FullScreenUInt")), [], framebuffer.OutputDescription));

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetFramebuffer(framebuffer);
        if (isAfterDraw)
        {
            cb.SetPipeline(pipeline);
            cb.Draw(3);
        }
        cb.ClearColorTarget(0, new RgbaFloat(1, 2, 3, 400));
        cb.End();
        GD.Submit(cb);
        CollectionAssert.AreEqual(new uint[] { 1, 2, 3, 400 }, ReadFirstTexel<uint>(target, 0));
    }

    [TestMethod]
    public void Clear_OfASignedTarget()
    {
        var target = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R16_G16_B16_A16_SInt, TextureUsage.RenderTarget));
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetFramebuffer(GD.CreateFramebuffer(new FramebufferDescription(null, target)));
        cb.ClearColorTarget(0, new RgbaFloat(-1, 2, -300, 4));
        cb.End();
        GD.Submit(cb);
        CollectionAssert.AreEqual(new short[] { -1, 2, -300, 4 }, ReadFirstTexel<short>(target, 0));
    }

    [TestMethod]
    public void Resolve_CopiesAllTheLayers()
    {
        const PixelFormat format = PixelFormat.R8_G8_B8_A8_UNorm;
        var source = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 3, format, TextureUsage.RenderTarget, TextureSampleCount.Count4));
        var destination = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 3, format, TextureUsage.Sampled));
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        for (uint layer = 0; layer < 3; layer++)
        {
            cb.SetFramebuffer(GD.CreateFramebuffer(new FramebufferDescription(null, [new FramebufferAttachmentDescription(source, layer)])));
            cb.ClearColorTarget(0, new RgbaFloat(layer / 255f, 1, 0, 1));
        }
        cb.ResolveTexture(source, destination);
        cb.End();
        GD.Submit(cb);
        for (byte layer = 0; layer < 3; layer++) CollectionAssert.AreEqual(new byte[] { layer, 255, 0, 255 }, ReadFirstTexel<byte>(destination, layer));
    }

    [TestMethod]
    public void Resolve_RefusesOtherTextures()
    {
        const PixelFormat format = PixelFormat.R8_G8_B8_A8_UNorm;
        var description = TextureDescription.Texture2D(8, 8, 1, 1, format, TextureUsage.RenderTarget);
        var source = GD.CreateTexture(description with { SampleCount = TextureSampleCount.Count4 });
        var destination = GD.CreateTexture(description);
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        AssertRefused(destination, destination);
        AssertRefused(source, source);
        AssertRefused(source, GD.CreateTexture(description with { Width = 4 }));
        AssertRefused(source, GD.CreateTexture(description with { ArrayLayers = 2 }));
        AssertRefused(source, GD.CreateTexture(description with { Format = PixelFormat.B8_G8_R8_A8_UNorm }));
        AssertRefused(source, GD.CreateTexture(description with { Usage = TextureUsage.Staging }));
        AssertRefused(source, GD.CreateTexture(TextureDescription.Texture3D(8, 8, 2, 1, format, TextureUsage.Sampled)));
        var depth = TextureDescription.Texture2D(8, 8, 1, 1, PixelFormat.D32_Float_S8_UInt, TextureUsage.DepthStencil);
        AssertRefused(GD.CreateTexture(depth with { SampleCount = TextureSampleCount.Count4 }), GD.CreateTexture(depth));
        cb.ResolveTexture(source, destination);
        cb.End();

        void AssertRefused(Texture from, Texture to) => Assert.Throws<GraphicsException>(() => cb.ResolveTexture(from, to));
    }

    [TestMethod]
    public void MultisampleTexture_CannotBeUpdatedNorUsedAsStorage()
    {
        var description = TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget, TextureSampleCount.Count4);
        var texture = GD.CreateTexture(description);
        Assert.Throws<GraphicsException>(() => GD.UpdateTexture(texture, new uint[16], 0, 0, 0, 4, 4, 1, 0, 0));
        Assert.Throws<GraphicsException>(() => GD.CreateTexture(description with { Usage = TextureUsage.Storage }));
    }

    private T[] ReadFirstTexel<T>(Texture texture, uint layer) where T : unmanaged
    {
        var readback = GetReadback(texture);
        var texel = GD.Map(readback, MapMode.Read, layer);
        T[] values;
        unsafe
        {
            values = MemoryMarshal.CreateReadOnlySpan(ref *(T*)texel.Data, 4).ToArray();
        }
        GD.Unmap(readback, layer);
        return values;
    }
}
