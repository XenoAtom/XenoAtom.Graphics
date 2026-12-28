// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Renders and reads textures in another format than their own.
/// </summary>
[TestClass]
public sealed class FormatViewTests : GraphicsDeviceTestBase
{
    private const TextureUsage MutableTarget = TextureUsage.RenderTarget | TextureUsage.MutableFormat;

    [TestMethod]
    [DataRow(PixelFormat.R8_G8_B8_A8_UNorm)]
    [DataRow(PixelFormat.R8_G8_B8_A8_UNorm_SRgb)]
    public void MutableSrgb_OnlyAllowsThePairForViewsAndTargets(PixelFormat format)
    {
        const TextureUsage usage = TextureUsage.MutableSrgb | TextureUsage.Sampled | TextureUsage.RenderTarget | TextureUsage.Storage;
        const PixelFormat linear = PixelFormat.R8_G8_B8_A8_UNorm, srgb = PixelFormat.R8_G8_B8_A8_UNorm_SRgb, other = PixelFormat.R8_G8_B8_A8_UInt;
        Assert.IsTrue(GD.GetPixelFormatSupport(format, TextureKind.Texture2D, usage));
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, format, usage));
        var bytes = GD.CreateTextureView(new TextureViewDescription(texture, linear));
        var decoded = GD.CreateTextureView(new TextureViewDescription(texture, srgb));
        Assert.Throws<GraphicsException>(() => GD.CreateTextureView(new TextureViewDescription(texture, other)));
        Assert.Throws<GraphicsException>(() => Target(other));
        var write = GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Output", ResourceKind.TextureReadWrite, ShaderStages.Compute)));
        GD.CreateResourceSet(new ResourceSetDescription(write, bytes));
        Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(write, decoded)));
        if (format == srgb) Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(write, texture)));
        else GD.CreateResourceSet(new ResourceSetDescription(write, texture));

        using var commands = GD.CreateCommandBuffer();
        foreach (var target in new[] { Target(linear), Target(srgb) })
        {
            commands.Begin();
            commands.SetFramebuffer(target);
            commands.ClearColorTarget(0, new RgbaFloat(0.5f, 0.5f, 0.5f, 1));
            commands.End();
            GD.Submit(commands);
            var encoded = target.ColorTargets[0].Format == srgb;
            AssertTexel(encoded ? 188 : 128, 255, ReadThroughAShader(bytes));
            AssertTexel(encoded ? 128 : 55, 255, ReadThroughAShader(decoded));
        }

        Framebuffer Target(PixelFormat viewFormat) => GD.CreateFramebuffer(new FramebufferDescription(null,
            [new FramebufferAttachmentDescription(texture, 0) { Format = viewFormat }]));
    }

    [TestMethod]
    [DataRow(PixelFormat.R8_G8_B8_A8_UNorm)]
    [DataRow(PixelFormat.R8_G8_B8_A8_UNorm_SRgb)]
    public void MutableSrgb_StorageAloneNeedsAViewWithoutSrgb(PixelFormat format)
    {
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, format, TextureUsage.MutableSrgb | TextureUsage.Storage));
        GD.CreateTextureView(new TextureViewDescription(texture, PixelFormat.R8_G8_B8_A8_UNorm));
        Assert.Throws<GraphicsException>(() => GD.CreateTextureView(new TextureViewDescription(texture, PixelFormat.R8_G8_B8_A8_UNorm_SRgb)));
    }

    [TestMethod]
    [DataRow(PixelFormat.R32_Float, TextureUsage.Sampled)]
    [DataRow(PixelFormat.NV12, TextureUsage.Sampled)]
    [DataRow(PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled | TextureUsage.MutableFormat)]
    [DataRow(PixelFormat.BC3_UNorm_SRgb, TextureUsage.Storage)]
    public void MutableSrgb_RejectsInvalidDescriptions(PixelFormat format, TextureUsage usage)
    {
        var description = TextureDescription.Texture2D(4, 4, 1, 1, format, usage | TextureUsage.MutableSrgb);
        Assert.IsFalse(GD.GetPixelFormatSupport(format, description.Kind, description.Usage));
        Assert.Throws<GraphicsException>(() => GD.CreateTexture(description));
        Assert.Throws<GraphicsException>(() => GD.WrapTexture(description, 1));
    }

    /// <summary>
    /// A linear 0.5 is 188 in sRGB. The blending of the encoded values would give 128.
    /// </summary>
    [TestMethod]
    [DataRow(PixelFormat.R8_G8_B8_A8_UNorm, PixelFormat.R8_G8_B8_A8_UNorm_SRgb, 188)]
    [DataRow(PixelFormat.B8_G8_R8_A8_UNorm, PixelFormat.B8_G8_R8_A8_UNorm_SRgb, 188)]
    [DataRow(PixelFormat.R8_G8_B8_A8_UNorm, null, 128)]
    [DataRow(PixelFormat.R8_G8_B8_A8_UNorm_SRgb, null, 188)]
    [DataRow(PixelFormat.R8_G8_B8_A8_UNorm_SRgb, PixelFormat.R8_G8_B8_A8_UNorm, 128)]
    public void HalfWhiteOnBlack_IsBlendedInTheFormatOfTheTarget(PixelFormat textureFormat, PixelFormat? targetFormat, int expected)
    {
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, textureFormat, MutableTarget));
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, [new FramebufferAttachmentDescription(texture, 0) { Format = targetFormat }]));
        Assert.AreEqual(targetFormat ?? textureFormat, framebuffer.ColorTargets[0].Format);
        Assert.AreEqual(targetFormat ?? textureFormat, framebuffer.OutputDescription.ColorAttachments[0].Format);

        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, RgbaFloat.Black);
        commands.SetPipeline(CreatePipeline(framebuffer.OutputDescription));
        commands.PushConstant(ShaderStages.Fragment, new Vector4(0.5f));
        commands.Draw(3);
        commands.End();
        GD.Submit(commands);
        AssertTexel(expected, 255, ReadTexel(texture));
    }

    [TestMethod]
    public void Clear_HasALinearColor()
    {
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, MutableTarget));
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, [new FramebufferAttachmentDescription(texture, 0) { Format = PixelFormat.R8_G8_B8_A8_UNorm_SRgb }]));
        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, new RgbaFloat(0.5f, 0.5f, 0.5f, 0.5f));
        commands.End();
        GD.Submit(commands);
        AssertTexel(188, 128, ReadTexel(texture));
    }

    /// <summary>
    /// The clear of an integer target takes other values than the one of a normalized one.
    /// </summary>
    [TestMethod]
    public void Clear_HasTheKindOfTheFormatOfTheTarget()
    {
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, MutableTarget));
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, [new FramebufferAttachmentDescription(texture, 0) { Format = PixelFormat.R8_G8_B8_A8_UInt }]));
        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, new RgbaFloat(7, 7, 7, 9));
        commands.End();
        GD.Submit(commands);
        AssertTexel(7, 9, ReadTexel(texture), tolerance: 0);
    }

    [TestMethod]
    public void Pipeline_MustHaveTheFormatOfTheTarget()
    {
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, MutableTarget));
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, [new FramebufferAttachmentDescription(texture, 0) { Format = PixelFormat.R8_G8_B8_A8_UNorm_SRgb }]));
        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.SetPipeline(CreatePipeline(new OutputDescription(null, new OutputAttachmentDescription(texture.Format))));
        commands.PushConstant(ShaderStages.Fragment, Vector4.One);
        Assert.Throws<GraphicsException>(() => commands.Draw(3));
    }

    [TestMethod]
    public void Target_WithAnImpossibleFormat_IsRefused()
    {
        var description = TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, MutableTarget);
        AssertRefused(GD.CreateTexture(description with { Usage = TextureUsage.RenderTarget }), PixelFormat.R8_G8_B8_A8_UNorm_SRgb, nameof(TextureUsage.MutableFormat));
        AssertRefused(GD.CreateTexture(description), PixelFormat.B8_G8_R8_A8_UNorm, "not compatible");
        AssertRefused(GD.CreateTexture(description), PixelFormat.R32_Float, "not compatible");

        // Its own format needs nothing
        using var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null,
            [new FramebufferAttachmentDescription(GD.CreateTexture(description with { Usage = TextureUsage.RenderTarget }), 0) { Format = description.Format }]));

        var depth = GD.CreateTexture(description with { Format = PixelFormat.R32_Float, Usage = TextureUsage.DepthStencil });
        Assert.Throws<GraphicsException>(() => GD.CreateFramebuffer(new FramebufferDescription(new FramebufferAttachmentDescription(depth, 0) { Format = PixelFormat.R32_UInt }, [])));

        void AssertRefused(Texture texture, PixelFormat format, string message)
        {
            var exception = Assert.Throws<GraphicsException>(() => GD.CreateFramebuffer(new FramebufferDescription(null, [new FramebufferAttachmentDescription(texture, 0) { Format = format }])));
            StringAssert.Contains(exception.Message, message);
        }
    }

    /// <summary>
    /// Many adapters cannot write an sRGB format with a shader: the view is then only for the reads.
    /// </summary>
    [TestMethod]
    public void View_CanDoWhatItsFormatSupports()
    {
        const PixelFormat ViewFormat = PixelFormat.R8_G8_B8_A8_UNorm_SRgb;
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled | TextureUsage.Storage | MutableTarget));
        var view = GD.CreateTextureView(new TextureViewDescription(texture, ViewFormat));
        var readLayout = GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Texture", ResourceKind.TextureReadOnly, ShaderStages.Compute)));
        var writeLayout = GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Texture", ResourceKind.TextureReadWrite, ShaderStages.Compute)));
        GD.CreateResourceSet(new ResourceSetDescription(readLayout, view));
        GD.CreateResourceSet(new ResourceSetDescription(writeLayout, texture));
        if (GD.GetPixelFormatSupport(ViewFormat, TextureKind.Texture2D, TextureUsage.Storage)) GD.CreateResourceSet(new ResourceSetDescription(writeLayout, view));
        else Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(writeLayout, view)));
    }

    [TestMethod]
    [DataRow(PixelFormat.R8_G8_B8_A8_UNorm)]
    [DataRow(PixelFormat.B8_G8_R8_A8_UNorm)]
    public void ViewWithASwizzle_IsReadWithIt(PixelFormat format)
    {
        // The shader reads the components of the format, in whatever order they are in memory
        var color = new RgbaByte(10, 20, 30, 40);
        AssertRead(default, color);
        AssertRead(new(TextureComponent.Red, TextureComponent.Identity, TextureComponent.Blue, TextureComponent.Alpha), color);
        AssertRead(TextureSwizzle.Opaque, new(10, 20, 30, 255));
        AssertRead(new(TextureComponent.Blue, TextureComponent.Zero, TextureComponent.Alpha, TextureComponent.Green), new(30, 0, 40, 20));

        void AssertRead(TextureSwizzle swizzle, RgbaByte expected)
        {
            var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, format, TextureUsage.Sampled));
            var texels = new RgbaByte[16];
            Array.Fill(texels, format == PixelFormat.R8_G8_B8_A8_UNorm ? color : new RgbaByte(color.B, color.G, color.R, color.A));
            GD.UpdateTexture(texture, texels, 0, 0, 0, 4, 4, 1, 0, 0);
            var view = GD.CreateTextureView(new TextureViewDescription(texture) { Swizzle = swizzle });
            Assert.AreEqual(swizzle, view.Swizzle);
            Assert.AreEqual(expected, ReadThroughAShader(view), $"{swizzle}");
        }
    }

    [TestMethod]
    public void ViewWithASwizzle_CanOnlyBeRead()
    {
        var description = TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled | TextureUsage.Storage);
        var texture = GD.CreateTexture(description);
        var writeLayout = GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Texture", ResourceKind.TextureReadWrite, ShaderStages.Compute)));
        var opaque = GD.CreateTextureView(new TextureViewDescription(texture) { Swizzle = TextureSwizzle.Opaque });
        var exception = Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(writeLayout, opaque)));
        StringAssert.Contains(exception.Message, "swizzle");

        // Each component is itself: this is no swizzle
        var same = new TextureSwizzle(TextureComponent.Red, TextureComponent.Green, TextureComponent.Blue, TextureComponent.Alpha);
        Assert.IsTrue(same.IsIdentity);
        GD.CreateResourceSet(new ResourceSetDescription(writeLayout, GD.CreateTextureView(new TextureViewDescription(texture) { Swizzle = same })));

        var storage = GD.CreateTexture(description with { Usage = TextureUsage.Storage });
        exception = Assert.Throws<GraphicsException>(() => GD.CreateTextureView(new TextureViewDescription(storage) { Swizzle = TextureSwizzle.Opaque }));
        StringAssert.Contains(exception.Message, nameof(TextureUsage.Sampled));
        Assert.Throws<GraphicsException>(() => GD.CreateTextureView(new TextureViewDescription(texture) { Swizzle = default(TextureSwizzle) with { Green = (TextureComponent)7 } }));
    }

    [TestMethod]
    public void ViewDescription_ComparesItsSwizzle()
    {
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
        var description = new TextureViewDescription(texture);
        Assert.IsTrue(description.Swizzle.IsIdentity);
        Assert.IsFalse(TextureSwizzle.Opaque.IsIdentity);
        Assert.AreEqual(description with { Swizzle = TextureSwizzle.Opaque }, description with { Swizzle = TextureSwizzle.Opaque });
        Assert.AreNotEqual(description, description with { Swizzle = TextureSwizzle.Opaque });
    }

    /// <summary>
    /// The other side of a shared texture must know all its formats: they are the ones with and without sRGB.
    /// </summary>
    [TestMethod]
    public void ExternalTexture_HasOnlyViewsWithAndWithoutSrgb()
    {
        // The image does not exist: the checks come before its use
        var description = TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled | MutableTarget);
        var texture = GD.WrapTexture(description, 1);
        Assert.Throws<GraphicsException>(() => GD.CreateTextureView(new TextureViewDescription(texture, PixelFormat.R8_G8_B8_A8_UInt)));
        Assert.Throws<GraphicsException>(() => GD.CreateFramebuffer(new FramebufferDescription(null, [new FramebufferAttachmentDescription(texture, 0) { Format = PixelFormat.R8_G8_B8_A8_UInt }])));
        Assert.Throws<GraphicsException>(() => GD.WrapTexture(description with { Format = PixelFormat.R32_Float }, 1));
        Assert.IsFalse(GD.Adapter.TryGetExternalTextureProperties(description with { Format = PixelFormat.R32_Float }, ExternalMemoryHandleType.OpaqueFd, null, out _));
    }

    [TestMethod]
    public void ColorTarget_InItsOwnFormat_EqualsTheOriginalAttachment()
    {
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, MutableTarget));
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, texture));
        var attachment = new FramebufferAttachment(texture, 0);
        Assert.AreEqual(attachment, framebuffer.ColorTargets[0]);
        Assert.AreEqual(attachment, attachment with { Format = texture.Format });
        Assert.AreNotEqual(attachment, attachment with { Format = PixelFormat.R8_G8_B8_A8_UNorm_SRgb });
    }

    [TestMethod]
    public void AttachmentDescription_ComparesItsFormat()
    {
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, MutableTarget));
        var description = new FramebufferAttachmentDescription(texture, 0);
        Assert.AreEqual(description, new FramebufferAttachmentDescription(texture, 0));
        Assert.AreNotEqual(description, description with { Format = PixelFormat.R8_G8_B8_A8_UNorm_SRgb });
        Assert.AreEqual(texture.Format, new FramebufferAttachment(texture, 0).Format);
    }

    private Pipeline CreatePipeline(OutputDescription outputs)
        => GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(BlendStateDescription.SinglePremultipliedAlphaBlend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone,
            PrimitiveTopology.TriangleList, new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "FullScreenUInt", "FullScreenColor")), Array.Empty<ResourceLayout>(), outputs)
        {
            PushConstantRanges = [new PushConstantRangeDescription(ShaderStages.Fragment, 0, 16)]
        });

    private RgbaByte ReadThroughAShader(TextureView view)
    {
        var target = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, target));
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Input", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("InputSampler", ResourceKind.Sampler, ShaderStages.Fragment)));
        var pipeline = GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled,
            RasterizerStateDescription.CullNone, PrimitiveTopology.TriangleStrip, new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "FullScreenBlit")), layout,
            framebuffer.OutputDescription));
        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.SetPipeline(pipeline);
        commands.SetGraphicsResourceSet(0, GD.CreateResourceSet(new ResourceSetDescription(layout, view, GD.PointSampler)));
        commands.Draw(4);
        commands.End();
        GD.Submit(commands);
        return ReadTexel(target);
    }

    private RgbaByte ReadTexel(Texture texture)
    {
        var staging = GD.CreateTexture(TextureDescription.Texture2D(texture.Width, texture.Height, 1, 1, texture.Format, TextureUsage.Staging));
        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.CopyTexture(texture, staging);
        commands.End();
        GD.Submit(commands).Wait();
        var texel = GD.Map<RgbaByte>(staging, MapMode.Read)[1, 2];
        GD.Unmap(staging);
        return texel;
    }

    private static void AssertTexel(int expectedColor, int expectedAlpha, RgbaByte texel, int tolerance = 1)
    {
        Assert.AreEqual(expectedColor, texel.R, tolerance, texel.ToString());
        Assert.AreEqual(expectedColor, texel.G, tolerance, texel.ToString());
        Assert.AreEqual(expectedColor, texel.B, tolerance, texel.ToString());
        Assert.AreEqual(expectedAlpha, texel.A, tolerance, texel.ToString());
    }
}
