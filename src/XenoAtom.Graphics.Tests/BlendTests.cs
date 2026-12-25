// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Draws a color on another one, and compares the texel with the formula of the blending.
/// </summary>
[TestClass]
public sealed class BlendTests : GraphicsDeviceTestBase
{
    private readonly record struct HalfTexel(Half X, Half Y, Half Z, Half W);

    private static readonly Vector4 Background = new(0.2f, 0.6f, 1.0f, 0.8f);

    [TestMethod]
    [DataRow(0.0f)]
    [DataRow(0.25f)]
    [DataRow(1.0f)]
    public void PremultipliedAlphaBlend_CoversByTheAlpha(float alpha)
    {
        var color = new Vector4(new Vector3(1.0f, 0.5f, 0.0f) * alpha, alpha);
        var texel = Draw(BlendStateDescription.SinglePremultipliedAlphaBlend, color);
        AssertTexel(color + Background * (1 - alpha), texel);
    }

    /// <summary>
    /// A float target keeps the colors outside of 0 to 1, and the precision of the small ones.
    /// </summary>
    [TestMethod]
    public void PremultipliedAlphaBlend_InAFloatTarget()
    {
        var color = new Vector4(3.0f, -0.5f, 0.001f, 0.25f);
        var texel = Draw<HalfTexel>(PixelFormat.R16_G16_B16_A16_Float, BlendStateDescription.SinglePremultipliedAlphaBlend, color, null);
        var expected = color + Background * 0.75f;
        var actual = new Vector4((float)texel.X, (float)texel.Y, (float)texel.Z, (float)texel.W);

        // Each term is rounded to the 11 bits of a half
        var tolerance = (Vector4.Abs(color) + Vector4.Abs(Background)) / 1024;
        for (var i = 0; i < 4; i++) Assert.IsLessThanOrEqualTo(tolerance[i], MathF.Abs(expected[i] - actual[i]), $"{expected} {actual}");
    }

    /// <summary>
    /// As the text on the sub-pixels of a screen: each channel has its own coverage.
    /// </summary>
    [TestMethod]
    public void SecondSource_HasACoverageForEachChannel()
    {
        RequireDualSourceBlend();
        var color = new Vector4(1.0f, 0.5f, 0.0f, 1.0f);
        var coverage = new Vector4(0.25f, 0.5f, 1.0f, 0.5f);
        var blend = Blend(BlendFactor.One, BlendFactor.InverseSource1Color, BlendFactor.One, BlendFactor.InverseSource1Alpha);
        var texel = Draw(blend, color * coverage, coverage);
        AssertTexel(color * coverage + Background * (Vector4.One - coverage), texel);
    }

    [TestMethod]
    [DataRow(BlendFactor.Source1Color)]
    [DataRow(BlendFactor.InverseSource1Color)]
    [DataRow(BlendFactor.Source1Alpha)]
    [DataRow(BlendFactor.InverseSource1Alpha)]
    public void SecondSource_IsEachFactor(BlendFactor factor)
    {
        RequireDualSourceBlend();
        var color = new Vector4(0.5f, 0.25f, 0.75f, 0.5f);
        var color1 = new Vector4(0.1f, 0.3f, 0.7f, 0.4f);
        var value = factor switch
        {
            BlendFactor.Source1Color => color1,
            BlendFactor.InverseSource1Color => Vector4.One - color1,
            BlendFactor.Source1Alpha => new Vector4(color1.W),
            _ => new Vector4(1 - color1.W)
        };
        AssertTexel(color * value, Draw(Blend(factor, BlendFactor.Zero, factor, BlendFactor.Zero), color, color1));
        AssertTexel(Background * value, Draw(Blend(BlendFactor.Zero, factor, BlendFactor.Zero, factor), color, color1));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public void SecondSource_NeedsItsFeature(int position)
    {
        using var device = GD.Adapter.CreateDevice(new GraphicsDeviceOptions { OptionalFeatures = GraphicsFeatures.Default & ~GraphicsFeatures.DualSourceBlend });
        Assert.AreEqual(GraphicsFeatures.None, device.Features & GraphicsFeatures.DualSourceBlend);
        BlendFactor[] factors = [BlendFactor.One, BlendFactor.Zero, BlendFactor.One, BlendFactor.Zero];
        CreatePipeline(device, Blend(factors[0], factors[1], factors[2], factors[3]), "FullScreenColor", 1).Dispose();

        factors[position] = BlendFactor.Source1Alpha;
        var exception = Assert.Throws<GraphicsException>(() => CreatePipeline(device, Blend(factors[0], factors[1], factors[2], factors[3]), "FullScreenTwoColors", 1));
        StringAssert.Contains(exception.Message, nameof(GraphicsFeatures.DualSourceBlend));
    }

    [TestMethod]
    public void SecondSource_IsRefusedWithSeveralColorTargets()
    {
        RequireDualSourceBlend();
        var blend = Blend(BlendFactor.One, BlendFactor.InverseSource1Color, BlendFactor.One, BlendFactor.InverseSource1Alpha);
        blend.AttachmentStates = [blend.AttachmentStates[0], blend.AttachmentStates[0]];
        var exception = Assert.Throws<GraphicsException>(() => CreatePipeline(GD, blend, "FullScreenTwoColors", 2));
        StringAssert.Contains(exception.Message, "one color target");
    }

    private void RequireDualSourceBlend()
    {
        if ((GD.Features & GraphicsFeatures.DualSourceBlend) == 0) Assert.Inconclusive("The adapter does not support the blending with two sources.");
    }

    private static BlendStateDescription Blend(BlendFactor sourceColor, BlendFactor destinationColor, BlendFactor sourceAlpha, BlendFactor destinationAlpha)
        => new(default, new BlendAttachmentDescription(true, sourceColor, destinationColor, BlendFunction.Add, sourceAlpha, destinationAlpha, BlendFunction.Add));

    private static Pipeline CreatePipeline(GraphicsDevice device, BlendStateDescription blend, string fragmentShader, int targetCount, PixelFormat format = PixelFormat.R8_G8_B8_A8_UNorm)
    {
        var targets = new OutputAttachmentDescription[targetCount];
        targets.AsSpan().Fill(new OutputAttachmentDescription(format));
        var shaders = TestShaders.LoadVertexFragment(device, "FullScreenUInt", fragmentShader);
        try
        {
            return device.CreateGraphicsPipeline(new GraphicsPipelineDescription(blend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone, PrimitiveTopology.TriangleList,
                new ShaderSetDescription([], shaders), Array.Empty<ResourceLayout>(), new OutputDescription(null, targets))
            {
                PushConstantRanges = [new PushConstantRangeDescription(ShaderStages.Fragment, 0, (uint)(Unsafe.SizeOf<Vector4>() * (fragmentShader == "FullScreenTwoColors" ? 2 : 1)))]
            });
        }
        finally
        {
            foreach (var shader in shaders) shader.Dispose();
        }
    }

    private RgbaByte Draw(BlendStateDescription blend, Vector4 color, Vector4? color1 = null) => Draw<RgbaByte>(PixelFormat.R8_G8_B8_A8_UNorm, blend, color, color1);

    private T Draw<T>(PixelFormat format, BlendStateDescription blend, Vector4 color, Vector4? color1) where T : unmanaged
    {
        var target = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, format, TextureUsage.RenderTarget));
        var staging = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, format, TextureUsage.Staging));
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, target));
        var pipeline = CreatePipeline(GD, blend, color1 is null ? "FullScreenColor" : "FullScreenTwoColors", 1, format);
        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, new RgbaFloat(Background.X, Background.Y, Background.Z, Background.W));
        commands.SetPipeline(pipeline);
        commands.PushConstant(ShaderStages.Fragment, color);
        if (color1 is { } second) commands.PushConstant(ShaderStages.Fragment, second, (uint)Unsafe.SizeOf<Vector4>());
        commands.Draw(3);
        commands.CopyTexture(target, staging);
        commands.End();
        GD.Submit(commands).Wait();
        var texel = GD.Map<T>(staging, MapMode.Read)[2, 1];
        GD.Unmap(staging);
        return texel;
    }

    private static void AssertTexel(Vector4 expected, RgbaByte texel)
    {
        expected = Vector4.Clamp(expected, Vector4.Zero, Vector4.One) * 255;
        var actual = new Vector4(texel.R, texel.G, texel.B, texel.A);

        // The background is rounded before the blending, and the result after it
        for (var i = 0; i < 4; i++) Assert.IsLessThanOrEqualTo(1.01f, MathF.Abs(expected[i] - actual[i]), $"{expected} {actual}");
    }
}
