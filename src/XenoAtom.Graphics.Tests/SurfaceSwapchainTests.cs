// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Tests the built-in swapchain with a hidden window on Windows, and with a surface that is not shown elsewhere.
/// </summary>
[TestClass]
public sealed partial class SurfaceSwapchainTests : GraphicsDeviceTestBase
{
    private const int InitialWidth = 200;
    private const int InitialHeight = 150;

    private IntPtr _window;
    private nint _layer;

    [TestCleanup]
    public void DestroyWindow()
    {
        if (_window != 0) DestroyWindow(_window);
        if (_layer != 0) objc_release(_layer);
    }

    [TestMethod]
    public void PreferredFormat_FallsBackToTheOriginalSrgbChoice()
    {
        var source = CreateSource();
        var formats = GD.Adapter.GetSwapchainFormats(source);
        var missing = new SwapchainFormat(PixelFormat.R8_UNorm, SwapchainColorSpace.DisplayP3);
        using var s = GD.CreateSwapchain(new SwapchainDescription(source, InitialWidth, InitialHeight, null, true) { PreferredFormat = missing });
        Assert.AreEqual(missing, s.PreferredFormat);
        Assert.IsTrue(s.ActiveFormat.HasValue);
        var active = s.ActiveFormat.Value;
        Assert.AreEqual(SwapchainColorSpace.Srgb, active.ColorSpace);
        CollectionAssert.Contains(formats, active);
        Assert.IsFalse(s.TrySetHdrMetadata(default));
        Assert.IsTrue(s.OutputDescription.ColorAttachments[0].Format is PixelFormat.R8_G8_B8_A8_UNorm_SRgb or PixelFormat.B8_G8_R8_A8_UNorm_SRgb);

        // Query the same window while its images are in use. An exact choice takes priority over ColorSrgb.
        RenderFrame(s, RgbaFloat.Blue);
        var next = GD.Adapter.GetSwapchainFormats(source).First(f => f.ColorSpace == SwapchainColorSpace.Srgb);
        s.PreferredFormat = next;
        Assert.AreEqual(active, s.ActiveFormat);
        Assert.AreEqual(SwapchainStatus.Success, s.Acquire());
        Assert.AreEqual(next, s.ActiveFormat);
        Assert.AreEqual(next.Format, s.OutputDescription.ColorAttachments[0].Format);
        Assert.AreEqual(SwapchainStatus.Success, s.Present());
    }

    [TestMethod]
    [DataRow(SwapchainAlpha.Opaque, VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR | VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR, SwapchainAlpha.Opaque)]
    [DataRow(SwapchainAlpha.Premultiplied, VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR | VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR, SwapchainAlpha.Premultiplied)]
    [DataRow(SwapchainAlpha.Straight, VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR | VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR, SwapchainAlpha.Straight)]
    [DataRow(SwapchainAlpha.Premultiplied, VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR | VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR, SwapchainAlpha.Inherited)]
    [DataRow(SwapchainAlpha.Premultiplied, VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR, SwapchainAlpha.Opaque)]
    [DataRow(SwapchainAlpha.Opaque, VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR | VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR, SwapchainAlpha.Inherited)]
    [DataRow(SwapchainAlpha.Opaque, VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR, SwapchainAlpha.Straight)]
    public void Alpha_FallsBackToWhatTheSurfaceSupports(SwapchainAlpha wanted, VkCompositeAlphaFlagsKHR supported, SwapchainAlpha expected)
    {
        var (flag, alpha) = SurfaceSwapchain.ChooseCompositeAlpha(wanted, supported);
        Assert.AreEqual(expected, alpha);
        Assert.AreNotEqual(default, supported & flag);
    }

    [TestMethod]
    [DataRow(SwapchainAlpha.Opaque)]
    [DataRow(SwapchainAlpha.Premultiplied)]
    public void Alpha_StaysAfterAResize(SwapchainAlpha wanted)
    {
        using var s = GD.CreateSwapchain(new SwapchainDescription(CreateSource(), 0, 0, null, true) { Alpha = wanted });
        Assert.IsNull(s.ActiveAlpha);
        s.Resize(InitialWidth, InitialHeight);
        var alpha = s.ActiveAlpha;
        Assert.IsNotNull(alpha);
        if (OperatingSystem.IsMacOS())
        {
            // MoltenVK has no premultiplied alpha, and the library then takes the inherited one
            Assert.AreEqual(wanted == SwapchainAlpha.Premultiplied && GD.Adapter.IsMoltenVK ? SwapchainAlpha.Inherited : wanted, alpha);
        }
        RenderFrame(s, RgbaFloat.Blue);
        s.Resize(InitialWidth / 2, InitialHeight / 2);
        Assert.AreEqual(alpha, s.ActiveAlpha);
    }

    [TestMethod]
    public void MetalLayer_ChangesColorWhilePresenting()
    {
        if (!OperatingSystem.IsMacOS()) Assert.Inconclusive("Needs a CAMetalLayer.");
        Assert.Throws<ArgumentException>(() => SwapchainSource.CreateMetalLayer(0));
        var source = CreateSource();
        var formats = GD.Adapter.GetSwapchainFormats(source);
        SwapchainFormat[] requests =
        [
            new(PixelFormat.B8_G8_R8_A8_UNorm_SRgb, SwapchainColorSpace.Srgb),
            new(PixelFormat.B8_G8_R8_A8_UNorm, SwapchainColorSpace.DisplayP3),
            new(PixelFormat.R16_G16_B16_A16_Float, SwapchainColorSpace.ScRgb),
            new(PixelFormat.R16_G16_B16_A16_Float, SwapchainColorSpace.Rec2020Pq),
            new(PixelFormat.R16_G16_B16_A16_Float, SwapchainColorSpace.Rec2020Hlg),
            new(PixelFormat.B10_G10_R10_A2_UNorm, SwapchainColorSpace.Rec2020Pq),
            new(PixelFormat.R8_G8_B8_A8_UNorm, SwapchainColorSpace.Rec2020Pq),
        ];
        using var s = GD.CreateSwapchain(new SwapchainDescription(source, 0, 0, null, true));
        Assert.IsNull(s.ActiveFormat);
        s.Resize(InitialWidth, InitialHeight);
        Assert.IsNotNull(s.ActiveFormat);
        var fallback = s.ActiveFormat.Value;
        Assert.AreEqual(SwapchainColorSpace.Srgb, fallback.ColorSpace);
        var fallbackView = s.OutputDescription.ColorAttachments[0].Format;
        using var commands = GD.CreateCommandBuffer();
        var metadata = new HdrMetadata
        {
            Red = new(.68f, .32f),
            Green = new(.265f, .69f),
            Blue = new(.15f, .06f),
            WhitePoint = new(.3127f, .329f),
            MinLuminance = .01f,
            MaxLuminance = 1000,
            MaxContentLightLevel = 950,
            MaxFrameAverageLightLevel = 350
        };
        foreach (var choice in formats.Union(requests))
        {
            var supported = formats.Contains(choice);
            var expected = supported ? choice : fallback;
            s.PreferredFormat = choice;
            s.Resize(s.Width, s.Height);
            Assert.AreEqual(expected, s.ActiveFormat);
            Assert.AreEqual(supported ? choice.Format : fallbackView, s.OutputDescription.ColorAttachments[0].Format);
            var hdr = expected.ColorSpace is SwapchainColorSpace.ScRgb or SwapchainColorSpace.Rec2020Pq or SwapchainColorSpace.Rec2020Hlg;
            var hasMetadata = hdr && GD.EnabledExtensions.Contains("VK_EXT_hdr_metadata");
            Assert.AreEqual(hasMetadata, s.TrySetHdrMetadata(metadata));
            if (hasMetadata) Assert.Throws<ArgumentException>(() => s.TrySetHdrMetadata(metadata with { Red = new(float.NaN, 0) }));
            if (expected.ColorSpace == SwapchainColorSpace.Rec2020Pq && s.Width == InitialWidth)
            {
                ResizeWindow(128, 96);
                s.Resize(128, 96);
                Assert.AreEqual(128u, s.Width);
            }

            Assert.AreEqual(SwapchainStatus.Success, s.Acquire());
            s.PreferredFormat = null;
            Assert.AreEqual(expected, s.ActiveFormat);
            Assert.AreEqual(expected.Format, s.Framebuffer.ColorTargets[0].Target.Format);
            commands.Begin();
            commands.SetFramebuffer(s.Framebuffer);
            commands.ClearColorTarget(0, RgbaFloat.Red);
            commands.End();
            GD.Submit(commands, s);
            Assert.AreEqual(SwapchainStatus.Success, s.Present());
            RenderFrame(s, RgbaFloat.Green);
            Assert.AreEqual(fallback, s.ActiveFormat);
        }
    }

    [TestMethod]
    public void MetalLayer_ChangingThePairOrDisposingClearsMetadata()
    {
        if (!OperatingSystem.IsMacOS() || !GD.EnabledExtensions.Contains("VK_EXT_hdr_metadata")) Assert.Inconclusive("Needs Metal and HDR metadata.");
        var source = CreateSource();
        var formats = GD.Adapter.GetSwapchainFormats(source);
        var pq = new SwapchainFormat(PixelFormat.R16_G16_B16_A16_Float, SwapchainColorSpace.Rec2020Pq);
        var scRgb = new SwapchainFormat(PixelFormat.R16_G16_B16_A16_Float, SwapchainColorSpace.ScRgb);
        if (!formats.Contains(pq) || !formats.Contains(scRgb)) Assert.Inconclusive("Needs PQ and scRGB on the layer.");

        using var s = GD.CreateSwapchain(new SwapchainDescription(source, InitialWidth, InitialHeight, null, true) { PreferredFormat = pq });
        Assert.AreEqual(pq, s.ActiveFormat);
        Assert.IsTrue(s.TrySetHdrMetadata(new HdrMetadata { MaxLuminance = 1000, MaxContentLightLevel = 900 }));
        var getter = sel_registerName("EDRMetadata");
        Assert.AreNotEqual(0, objc_msgSend(_layer, getter));
        s.PreferredFormat = scRgb;
        Assert.AreEqual(SwapchainStatus.Success, s.Acquire());
        Assert.AreEqual(scRgb, s.ActiveFormat);
        Assert.AreEqual(0, objc_msgSend(_layer, getter));
        Assert.AreEqual(SwapchainStatus.Success, s.Present());

        // The layer can get another swapchain after this one.
        Assert.IsTrue(s.TrySetHdrMetadata(new HdrMetadata { MaxLuminance = 1000 }));
        Assert.AreNotEqual(0, objc_msgSend(_layer, getter));
        s.Dispose();
        Assert.AreEqual(0, objc_msgSend(_layer, getter));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MetalLayer_SettingsChangedDuringCreationApplyOnNextAcquire(bool changeFormat)
    {
        if (!OperatingSystem.IsMacOS()) Assert.Inconclusive("Needs a CAMetalLayer.");
        var source = CreateSource(observeColorSpace: true);
        using var s = CreateSwapchain(source, vsync: true, srgb: true, depth: false);
        var preferred = GD.Adapter.GetSwapchainFormats(source).First(f => f.ColorSpace == SwapchainColorSpace.Srgb);
        // Like a window message on Windows, this runs inside vkCreateSwapchainKHR.
        var called = false;
        _onSetColorSpace = () =>
        {
            called = true;
            if (changeFormat) s.PreferredFormat = preferred;
            else s.SyncToVerticalBlank = false;
        };
        try
        {
            s.Resize(InitialWidth, InitialHeight);
        }
        finally
        {
            _onSetColorSpace = null;
        }
        if (!called) Assert.Inconclusive("The driver did not set the layer's color space on this thread.");
        if (changeFormat) Assert.AreEqual(preferred, s.PreferredFormat);
        else Assert.IsFalse(s.SyncToVerticalBlank);
        var version = GD.RetiredImagesVersion;
        Assert.AreEqual(SwapchainStatus.Success, s.Acquire());
        Assert.AreNotEqual(version, GD.RetiredImagesVersion);
        if (changeFormat) Assert.AreEqual(preferred, s.ActiveFormat);
        Assert.AreEqual(SwapchainStatus.Success, s.Present());

        version = GD.RetiredImagesVersion;
        Assert.AreEqual(SwapchainStatus.Success, s.Acquire());
        Assert.AreEqual(version, GD.RetiredImagesVersion);
        Assert.AreEqual(SwapchainStatus.Success, s.Present());
    }

    [TestMethod]
    public void MetalLayer_RetryAfterFailedResizeRestoresMetadata()
    {
        if (!OperatingSystem.IsMacOS() || !GD.EnabledExtensions.Contains("VK_EXT_hdr_metadata")) Assert.Inconclusive("Needs Metal and HDR metadata.");
        var format = new SwapchainFormat(PixelFormat.R16_G16_B16_A16_Float, SwapchainColorSpace.Rec2020Pq);
        var source = CreateSource();
        if (!GD.Adapter.GetSwapchainFormats(source).Contains(format)) Assert.Inconclusive("Needs PQ on the layer.");
        using var s = GD.CreateSwapchain(new SwapchainDescription(source, InitialWidth, InitialHeight, null, true) { PreferredFormat = format });
        Assert.IsTrue(s.TrySetHdrMetadata(new HdrMetadata { MaxLuminance = 1000, MaxContentLightLevel = 900 }));
        var getter = sel_registerName("EDRMetadata");
        Assert.AreNotEqual(0, objc_msgSend(_layer, getter));

        GD.FailingCall = NativeCall.CreateSwapchain;
        Assert.Throws<GraphicsException>(() => s.Resize(InitialWidth, InitialHeight));
        Assert.IsNull(s.ActiveFormat);
        // The layer outlives the native swapchain. Remove its copy so only a new call can restore it.
        SetMetadata(_layer, sel_registerName("setEDRMetadata:"), 0);
        Assert.AreEqual(0, objc_msgSend(_layer, getter));
        s.Resize(InitialWidth, InitialHeight);
        Assert.AreEqual(SwapchainStatus.Success, s.Acquire());
        Assert.AreEqual(format, s.ActiveFormat);
        Assert.AreNotEqual(0, objc_msgSend(_layer, getter));
        Assert.AreEqual(SwapchainStatus.Success, s.Present());
    }

    [TestMethod]
    public void SteadyFrames_DoNotAllocate()
    {
        using var s = CreateSwapchain(vsync: true);
        s.PreferredFormat = s.ActiveFormat;
        using var commands = GD.CreateCommandBuffer();
        void Frame()
        {
            if (s.Acquire() != SwapchainStatus.Success) Assert.Fail("Acquire failed.");
            commands.Begin();
            commands.SetFramebuffer(s.Framebuffer);
            commands.ClearColorTarget(0, RgbaFloat.Blue);
            commands.End();
            var token = GD.Submit(commands, s);
            if (s.Present() != SwapchainStatus.Success) Assert.Fail("Present failed.");
            token.Wait();
        }

        for (var i = 0; i < 16; i++) Frame();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 16; i++) Frame();
        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(true, true, true)]
    public void Frames_AreRendered(bool vsync, bool srgb, bool depth)
    {
        using var swapchain = CreateSwapchain(vsync, srgb, depth);
        Assert.AreEqual((uint)InitialWidth, swapchain.Width);
        Assert.AreEqual((uint)InitialHeight, swapchain.Height);
        Assert.AreEqual(depth, swapchain.OutputDescription.DepthAttachment is not null);

        // More frames than images, so that each image and each semaphore is used again
        for (var i = 0; i < swapchain.ImageCount * 3; i++) RenderFrame(swapchain, i % 2 == 0 ? RgbaFloat.Red : RgbaFloat.Green);
    }

    /// <summary>
    /// The images are not cleared between the frames: each one has the color of the frame that its age says.
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ImageAge_IsTheOneOfTheContent(bool vsync)
    {
        using var swapchain = CreateSwapchain(vsync);
        const int FrameCount = 30;
        const int ResizedFrame = 20;
        var colors = new RgbaByte[FrameCount];
        var ages = new int[FrameCount];
        for (var frame = 0; frame < FrameCount; frame++)
        {
            if (frame == ResizedFrame)
            {
                ResizeWindow(InitialWidth / 2, InitialHeight);
                swapchain.Resize(InitialWidth / 2, InitialHeight);
            }
            Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
            var age = ages[frame] = swapchain.ImageAge;
            var image = swapchain.Framebuffer.ColorTargets[0].Target;
            if ((image.Usage & TextureUsage.TransferSource) == 0) Assert.Inconclusive("The images of the surface cannot be read.");
            var color = new RgbaFloat(frame * 8 / 255f, 1, 0, 1);
            colors[frame] = image.Format is PixelFormat.B8_G8_R8_A8_UNorm or PixelFormat.B8_G8_R8_A8_UNorm_SRgb ? new RgbaByte(0, 255, (byte)(frame * 8), 255) : new RgbaByte((byte)(frame * 8), 255, 0, 255);

            using var readback = GD.CreateTexture(TextureDescription.Texture2D(image.Width, image.Height, 1, 1, image.Format, TextureUsage.Staging));
            using var commands = GD.CreateCommandBuffer();
            commands.Begin();
            commands.CopyTexture(image, readback);
            commands.SetFramebuffer(swapchain.Framebuffer);
            commands.ClearColorTarget(0, color);
            commands.End();
            var submission = GD.Submit(commands, swapchain);
            Assert.AreEqual(SwapchainStatus.Success, swapchain.Present());
            submission.Wait();
            if (age == 0) continue;

            Assert.AreEqual(colors[frame - age], GD.Map<RgbaByte>(readback, MapMode.Read)[7, 9], $"Frame {frame} with the age {age}");
            GD.Unmap(readback);
        }
        TestContext!.WriteLine($"{swapchain.ImageCount} images with the ages {string.Join(' ', ages)}");
        if (GD.Adapter.IsMoltenVK)
        {
            // An index has another texture at each acquisition
            CollectionAssert.AreEqual(new int[FrameCount], ages);
            return;
        }
        Assert.AreEqual(0, ages[0]);
        Assert.AreEqual(0, ages[ResizedFrame]);
        Assert.IsTrue(ages[ResizedFrame - 1] > 0 && ages[^1] > 0);
    }

    /// <summary>
    /// A surface that has only the other kind of format gives the wanted one through a view.
    /// </summary>
    [TestMethod]
    [DataRow(false, 128)]
    [DataRow(true, 188)]
    public void Frames_AreRenderedInAnotherFormatThanTheSurface(bool srgb, int expected)
    {
        var source = CreateSource();
        if (!GD.CanUseMutableSwapchains) Assert.Inconclusive("VK_KHR_swapchain_mutable_format is not supported.");
        GD.IgnoresWantedSurfaceFormats = true;
        using var swapchain = CreateSwapchain(source, vsync: false, srgb, depth: true);
        var format = swapchain.OutputDescription.ColorAttachments[0].Format;
        Assert.AreEqual(srgb, format is PixelFormat.R8_G8_B8_A8_UNorm_SRgb or PixelFormat.B8_G8_R8_A8_UNorm_SRgb);
        for (var i = 0; i < swapchain.ImageCount * 2; i++)
        {
            // Avoid the UNorm rounding tie at 0.5 while keeping the same sRGB byte.
            const float Linear = 128 / 255f;
            var image = Render(swapchain, new RgbaFloat(Linear, 0, Linear, 1), out var texel);
            Assert.AreEqual(FormatHelpers.GetSrgbCounterpart(format), image.Format);
            if (texel is { } color) Assert.AreEqual(new RgbaByte((byte)expected, 0, (byte)expected, 255), color);
        }
    }

    [TestMethod]
    public void Resize_CreatesNewImages()
    {
        using var swapchain = CreateSwapchain(vsync: false);
        for (var i = 0; i < 4; i++)
        {
            RenderFrame(swapchain, RgbaFloat.Blue);
            var (width, height) = (InitialWidth - 10 * (i + 1), InitialHeight + 10 * (i + 1));
            ResizeWindow(width, height);
            swapchain.Resize((uint)width, (uint)height);
            Assert.AreEqual((uint)width, swapchain.Width);
            Assert.AreEqual((uint)height, swapchain.Height);
        }
        RenderFrame(swapchain, RgbaFloat.Blue);
    }

    [TestMethod]
    public void Resize_WhileAnImageIsAcquired()
    {
        using var swapchain = CreateSwapchain(vsync: false);
        for (var i = 0; i < 3; i++)
        {
            Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
            swapchain.Resize(InitialWidth, InitialHeight);
            RenderFrame(swapchain, RgbaFloat.Red);
        }
    }

    [TestMethod]
    public void SyncToVerticalBlank_ChangesAtTheNextFrame()
    {
        using var swapchain = CreateSwapchain(vsync: true);
        for (var i = 0; i < 4; i++)
        {
            RenderFrame(swapchain, RgbaFloat.Green);
            swapchain.SyncToVerticalBlank = !swapchain.SyncToVerticalBlank;
        }
        Assert.IsTrue(swapchain.SyncToVerticalBlank);
    }

    [TestMethod]
    public void PreferMinimumImageCount_NeverHasMoreImages()
    {
        var source = CreateSource();
        var description = new SwapchainDescription(source, InitialWidth, InitialHeight, null, true);
        int defaultCount;
        using (var swapchain = GD.CreateSwapchain(description)) defaultCount = swapchain.ImageCount;

        using var minimum = GD.CreateSwapchain(description with { PreferMinimumImageCount = true });
        Assert.IsLessThanOrEqualTo(defaultCount, minimum.ImageCount);
        for (var i = 0; i < 6; i++) RenderFrame(minimum, RgbaFloat.Green);

        var count = minimum.ImageCount;
        minimum.Resize(InitialWidth, InitialHeight);
        Assert.AreEqual(count, minimum.ImageCount);
        RenderFrame(minimum, RgbaFloat.Green);
    }

    [TestMethod]
    public void Present_WithoutSubmission()
    {
        using var swapchain = CreateSwapchain(vsync: false);
        for (var i = 0; i < 4; i++)
        {
            Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
            Assert.AreEqual(SwapchainStatus.Success, swapchain.Present());
        }
    }

    [TestMethod]
    public void Dispose_LetsTheWindowHaveAnotherSwapchain()
    {
        var source = CreateSource();
        for (var i = 0; i < 3; i++)
        {
            using var swapchain = CreateSwapchain(source, vsync: false, srgb: false, depth: true);
            RenderFrame(swapchain, RgbaFloat.Red);
            RenderFrame(swapchain, RgbaFloat.Red);

            // The last one is disposed while an image is acquired
            if (i == 2) Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
        }
    }

    [TestMethod]
    public void Resize_FailsInTheDriver()
    {
        using var swapchain = CreateSwapchain(vsync: false);
        RenderFrame(swapchain, RgbaFloat.Red);

        // The driver has retired the old images, which cannot be used any more
        GD.FailingCall = NativeCall.CreateSwapchain;
        Assert.Throws<GraphicsException>(() => swapchain.Resize(InitialWidth, InitialHeight));
        Assert.AreEqual(SwapchainState.NeedsResize, swapchain.State);
        Assert.AreEqual(0, swapchain.ImageCount);
        Assert.AreEqual(SwapchainStatus.OutOfDate, swapchain.Acquire());

        for (var i = 0; i < 2; i++)
        {
            swapchain.Resize(InitialWidth, InitialHeight);
            RenderFrame(swapchain, RgbaFloat.Green);
        }
    }

    [TestMethod]
    public void Frame_FailsInTheDriverAndIsTriedAgain()
    {
        using var swapchain = CreateSwapchain(vsync: false);
        for (var i = 0; i < swapchain.ImageCount * 2; i++)
        {
            Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
            using var commands = GD.CreateCommandBuffer();
            commands.Begin();
            commands.SetFramebuffer(swapchain.Framebuffer);
            commands.ClearColorTarget(0, RgbaFloat.Red);
            commands.End();

            GD.FailingCall = NativeCall.QueueSubmit;
            Assert.Throws<GraphicsException>(() => GD.Submit(commands, swapchain));
            Assert.AreEqual(SwapchainState.Acquired, swapchain.State);
            GD.Submit(commands, swapchain);

            GD.FailingCall = NativeCall.QueuePresent;
            Assert.Throws<GraphicsException>(() => swapchain.Present());
            Assert.AreEqual(SwapchainState.Submitted, swapchain.State);
            Assert.AreEqual(SwapchainStatus.Success, swapchain.Present());
        }
    }

    [TestMethod]
    public void Present_IsRefusedUntilTheCpuSignals()
    {
        using var swapchain = CreateSwapchain(vsync: false);
        var gate = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
        GD.Submit(new SubmitDescription { WaitSemaphores = [new(gate, 1)], Swapchain = swapchain });
        Assert.Throws<GraphicsException>(() => swapchain.Present());
        Assert.AreEqual(SwapchainState.Submitted, swapchain.State);

        gate.Signal(1);
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Present());
        RenderFrame(swapchain, RgbaFloat.Red);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Dispose_BeforeTheEndOfThePresents(bool usesPresentFences)
    {
        // The native swapchain is then destroyed with its device, which must come before the end of the window
        var messages = new List<string>();
        using var device = TestUtils.CreateVulkanDevice((level, _, message) =>
        {
            if (!TestUtils.IsAboutInstallation(level, message)) lock (messages) messages.Add(message);
        }, _ => { });
        using var manager = device.Adapter.Manager;
        device.UsesPresentFences &= usesPresentFences;
        using var swapchain = device.CreateSwapchain(new SwapchainDescription(CreateSource(), InitialWidth, InitialHeight, null, false));
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
        device.Submit(new SubmitDescription { Swapchain = swapchain });
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Present());
        Assert.IsTrue(swapchain.IsWindowInUse);
        device.FailingCall = NativeCall.WaitForPresents;
        swapchain.Dispose();
        Assert.AreEqual(NativeCall.None, device.FailingCall);
        Assert.IsTrue(swapchain.IsWindowInUse);
        device.Dispose();
        Assert.IsFalse(swapchain.IsWindowInUse);
        manager.Dispose();
        Assert.AreEqual(0, messages.Count, string.Join('\n', messages));
    }

    [TestMethod]
    public void Marker_ThatFailsIsSubmittedAgain()
    {
        GD.UsesPresentFences = false;
        var source = CreateSource();
        for (var i = 0; i < 2; i++)
        {
            // If the native swapchain was not destroyed, the window could not have the next one
            using var swapchain = CreateSwapchain(source, vsync: false, srgb: false, depth: false);
            RenderFrame(swapchain, RgbaFloat.Red);
            GD.FailingCall = NativeCall.QueueSubmit;
            swapchain.Resize(InitialWidth, InitialHeight);
            Assert.AreEqual(NativeCall.None, GD.FailingCall);
            RenderFrame(swapchain, RgbaFloat.Green);
            GD.FailingCall = NativeCall.QueueSubmit;
        }
        Assert.AreEqual(NativeCall.None, GD.FailingCall);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Frames_WithAndWithoutPresentFences(bool usesPresentFences)
    {
        GD.UsesPresentFences &= usesPresentFences;
        var source = CreateSource();
        for (var i = 0; i < 2; i++)
        {
            using var swapchain = CreateSwapchain(source, vsync: false, srgb: false, depth: true);
            for (var j = 0; j < 6; j++)
            {
                RenderFrame(swapchain, RgbaFloat.Green);
                if (j % 2 == 1) swapchain.Resize(InitialWidth, InitialHeight);
            }
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void OldImages_AreDestroyedWithoutWaiting(bool usesPresentFences)
    {
        GD.UsesPresentFences &= usesPresentFences;
        using var swapchain = CreateSwapchain(vsync: false);
        RenderFrame(swapchain, RgbaFloat.Red);

        // What is submitted after the resize does not matter
        swapchain.Resize(InitialWidth, InitialHeight);
        var gate = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        GD.Submit(new SubmitDescription { WaitSemaphores = [new(gate, 1)] });
        for (var i = 0; i < 2; i++) swapchain.Resize(InitialWidth, InitialHeight);
        gate.Signal(1);
        RenderFrame(swapchain, RgbaFloat.Red);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void CommandBuffers_DoNotKeepTheWindow(bool usesPresentFences)
    {
        GD.UsesPresentFences &= usesPresentFences;
        var source = CreateSource();
        var swapchain = CreateSwapchain(source, vsync: false, srgb: false, depth: true);
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
        var image = swapchain.Framebuffer.ColorTargets[0].Target;
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, image));
        using var submitted = GD.CreateCommandBuffer();
        submitted.Begin();
        submitted.SetFramebuffer(framebuffer);
        submitted.ClearColorTarget(0, RgbaFloat.Red);
        submitted.End();
        using var recording = GD.CreateCommandBuffer();
        recording.Begin();
        recording.SetFramebuffer(framebuffer);
        recording.ClearColorTarget(0, RgbaFloat.Red);
        GD.Submit(submitted, swapchain);
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Present());
        swapchain.Dispose();
        Assert.IsFalse(swapchain.IsWindowInUse);

        // The window is free, although two command buffers and a framebuffer still use the image
        using var next = CreateSwapchain(source, vsync: false, srgb: false, depth: true);
        RenderFrame(next, RgbaFloat.Green);

        // The clear is not recorded yet
        Assert.Throws<ObjectDisposedException>(recording.End);
        Assert.AreEqual(CommandBufferState.Ready, recording.State);
        recording.Begin();
        Assert.Throws<ObjectDisposedException>(() =>
        {
            recording.SetFramebuffer(framebuffer);
            recording.ClearColorTarget(0, RgbaFloat.Red);
            recording.End();
        });
        Assert.AreEqual(SwapchainStatus.Success, next.Acquire());
        Assert.Throws<GraphicsException>(() => GD.Submit(submitted, next));
        framebuffer.Dispose();
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Recording_ThatUsesOldImagesIsLost(bool isDisposed)
    {
        using var swapchain = CreateSwapchain(vsync: false);
        var target = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        var otherFramebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, target));
        var source = GD.CreateBuffer(new BufferDescription(16, BufferUsage.VertexBuffer));
        var destination = GD.CreateBuffer(new BufferDescription(16, BufferUsage.VertexBuffer));
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());

        // The change of framebuffer records the clear
        using var recording = GD.CreateCommandBuffer();
        recording.Begin();
        recording.SetFramebuffer(swapchain.Framebuffer);
        recording.ClearColorTarget(0, RgbaFloat.Red);
        recording.SetFramebuffer(otherFramebuffer);
        using var otherRecording = GD.CreateCommandBuffer();
        otherRecording.Begin();
        otherRecording.CopyBuffer(source, 0, destination, 0, 16);

        if (isDisposed) swapchain.Dispose();
        else swapchain.Resize(InitialWidth, InitialHeight);

        // A command without any relation with the image
        Assert.Throws<ObjectDisposedException>(() => recording.CopyBuffer(source, 0, destination, 0, 16));
        Assert.AreEqual(CommandBufferState.Ready, recording.State);

        // The other recordings go on
        otherRecording.CopyBuffer(source, 0, destination, 0, 16);
        otherRecording.End();
        recording.Begin();
        recording.CopyBuffer(source, 0, destination, 0, 16);
        recording.End();
        GD.Submit(new SubmitDescription { CommandBuffers = [otherRecording, recording] }).Wait();
        if (!isDisposed) RenderFrame(swapchain, RgbaFloat.Green);
    }

    private SurfaceSwapchain CreateSwapchain(bool vsync, bool srgb = false, bool depth = false) => CreateSwapchain(CreateSource(), vsync, srgb, depth);

    private SurfaceSwapchain CreateSwapchain(SwapchainSource source, bool vsync, bool srgb, bool depth)
        => GD.CreateSwapchain(new SwapchainDescription(source, InitialWidth, InitialHeight, depth ? PixelFormat.D32_Float_S8_UInt : null, vsync, srgb));

    private void RenderFrame(Swapchain swapchain, RgbaFloat color)
    {
        Render(swapchain, color, out var texel);
        if (texel is not null) Assert.AreEqual(new RgbaByte((byte)(color.R * 255), (byte)(color.G * 255), (byte)(color.B * 255), 255), texel);
    }

    // The texel is null when the image cannot be read
    private Texture Render(Swapchain swapchain, RgbaFloat color, out RgbaByte? texel)
    {
        texel = null;
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
        var framebuffer = swapchain.Framebuffer;
        var image = framebuffer.ColorTargets[0].Target;
        using var readback = GD.CreateTexture(TextureDescription.Texture2D(image.Width, image.Height, 1, 1, image.Format, TextureUsage.Staging));
        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, color);
        if (framebuffer.DepthTarget is not null) commands.ClearDepthStencil(1);
        var isReadable = (image.Usage & TextureUsage.TransferSource) != 0;
        if (isReadable) commands.CopyTexture(image, readback);
        commands.End();
        var submission = GD.Submit(commands, swapchain);
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Present());

        submission.Wait();
        if (!isReadable) return image;
        var map = GD.Map<RgbaByte>(readback, MapMode.Read);
        var value = map[image.Width - 1, image.Height - 1];
        GD.Unmap(readback);
        texel = image.Format is PixelFormat.B8_G8_R8_A8_UNorm or PixelFormat.B8_G8_R8_A8_UNorm_SRgb ? new RgbaByte(value.B, value.G, value.R, value.A) : value;
        return image;
    }

    private SwapchainSource CreateSource(bool observeColorSpace = false)
    {
        if (OperatingSystem.IsMacOS())
        {
            if (!GD.Adapter.Manager.EnabledInstanceExtensions.Contains("VK_EXT_metal_surface")) Assert.Inconclusive("No Metal surface.");
            var layerClass = observeColorSpace ? ObservedLayer.Value : objc_getClass("CAMetalLayer");
            _layer = objc_msgSend(layerClass, sel_registerName("new"));
            Assert.AreNotEqual(0, _layer);
            ResizeWindow(InitialWidth, InitialHeight);
            return SwapchainSource.CreateMetalLayer(_layer);
        }
        if (!OperatingSystem.IsWindows())
        {
            const string extension = "VK_EXT_headless_surface";
            if (!GD.Adapter.Manager.EnabledInstanceExtensions.Contains(extension)) Assert.Inconclusive($"{extension} is not supported.");
            return SwapchainSource.CreateHeadless();
        }

        // A popup has no border: its size is the size of its surface
        const uint WS_POPUP = 0x80000000;
        _window = CreateWindowEx(0, "STATIC", "XenoAtom.Graphics.Tests", WS_POPUP, 0, 0, InitialWidth, InitialHeight, 0, 0, 0, 0);
        Assert.AreNotEqual(0, _window);
        return SwapchainSource.CreateWin32(_window, NativeLibrary.GetMainProgramHandle());
    }

    private void ResizeWindow(int width, int height)
    {
        if (_layer != 0) SetBounds(_layer, sel_registerName("setBounds:"), new Rect(0, 0, width, height));
        const uint SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 16;
        if (_window != 0) Assert.IsTrue(SetWindowPos(_window, 0, 0, 0, width, height, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE));
    }

    private readonly record struct Rect(double X, double Y, double Width, double Height);

    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    // Override the setter on a test subclass only. The driver configures the layer on the window thread.
    [ThreadStatic] private static Action? _onSetColorSpace;
    private static readonly Lazy<nint> ObservedLayer = new(CreateObservedLayerClass);

    private static unsafe nint CreateObservedLayerClass()
    {
        var type = objc_allocateClassPair(objc_getClass("CAMetalLayer"), "XenoAtomTestMetalLayer", 0);
        Assert.AreNotEqual(0, type);
        Assert.IsTrue(class_addMethod(type, sel_registerName("setColorspace:"), &SetColorSpace, "v@:^{CGColorSpace=}"));
        objc_registerClassPair(type);
        return type;
    }

    [UnmanagedCallersOnly]
    private static unsafe void SetColorSpace(nint layer, nint selector, nint colorSpace)
    {
        class_getMethodImplementation(objc_getClass("CAMetalLayer"), selector)(layer, selector, colorSpace);
        _onSetColorSpace?.Invoke();
    }

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_allocateClassPair(nint parent, string name, nuint extraBytes);

    [LibraryImport(ObjC)]
    private static partial void objc_registerClassPair(nint type);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static unsafe partial bool class_addMethod(nint type, nint selector, delegate* unmanaged<nint, nint, nint, void> method, string types);

    [LibraryImport(ObjC)]
    private static unsafe partial delegate* unmanaged<nint, nint, nint, void> class_getMethodImplementation(nint type, nint selector);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(ObjC)]
    private static partial nint objc_msgSend(nint target, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void SetBounds(nint target, nint selector, Rect bounds);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void SetMetadata(nint target, nint selector, nint value);

    [LibraryImport(ObjC)]
    private static partial void objc_release(nint target);

    [LibraryImport("user32", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(IntPtr window);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
