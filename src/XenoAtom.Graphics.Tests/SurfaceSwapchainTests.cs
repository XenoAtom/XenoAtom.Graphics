// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Vk;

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

    [TestCleanup]
    public void DestroyWindow()
    {
        if (_window != 0) DestroyWindow(_window);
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
        GD.UsesPresentFences &= usesPresentFences;
        var source = CreateSource();
        var swapchain = CreateSwapchain(source, vsync: false, srgb: false, depth: false);
        RenderFrame(swapchain, RgbaFloat.Red);
        GD.FailingCall = NativeCall.WaitForPresents;
        swapchain.Dispose();
        Assert.AreEqual(NativeCall.None, GD.FailingCall);

        // The native swapchain is destroyed by the next call that releases something, then the window is free
        GD.Refresh();
        using var next = CreateSwapchain(source, vsync: false, srgb: false, depth: false);
        RenderFrame(next, RgbaFloat.Red);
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
    public void OldImages_AreReleasedWithoutWaiting(bool usesPresentFences)
    {
        GD.UsesPresentFences &= usesPresentFences;
        using var swapchain = CreateSwapchain(vsync: false);
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
        var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.SetFramebuffer(swapchain.Framebuffer);
        commands.ClearColorTarget(0, RgbaFloat.Red);
        commands.End();
        GD.Submit(commands, swapchain);
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Present());
        GD.WaitForIdle();

        // The recording keeps the old images. Its disposal does not depend on what was submitted since the resize.
        swapchain.Resize(InitialWidth, InitialHeight);
        var gate = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        GD.Submit(new SubmitDescription { WaitSemaphores = [new(gate, 1)] });
        Assert.IsTrue(Task.Run(commands.Dispose).Wait(TimeSpan.FromSeconds(10)));
        GD.Refresh();
        gate.Signal(1);
        RenderFrame(swapchain, RgbaFloat.Red);
    }

    private SurfaceSwapchain CreateSwapchain(bool vsync, bool srgb = false, bool depth = false) => CreateSwapchain(CreateSource(), vsync, srgb, depth);

    private SurfaceSwapchain CreateSwapchain(SwapchainSource source, bool vsync, bool srgb, bool depth)
        => GD.CreateSwapchain(new SwapchainDescription(source, InitialWidth, InitialHeight, depth ? PixelFormat.D32_Float_S8_UInt : null, vsync, srgb));

    private void RenderFrame(Swapchain swapchain, RgbaFloat color)
    {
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
        if (!isReadable) return;
        var map = GD.Map<RgbaByte>(readback, MapMode.Read);
        var texel = map[image.Width - 1, image.Height - 1];
        GD.Unmap(readback);
        if (image.Format is PixelFormat.B8_G8_R8_A8_UNorm or PixelFormat.B8_G8_R8_A8_UNorm_SRgb) texel = new RgbaByte(texel.B, texel.G, texel.R, texel.A);
        Assert.AreEqual(new RgbaByte((byte)(color.R * 255), (byte)(color.G * 255), (byte)(color.B * 255), 255), texel);
    }

    private SwapchainSource CreateSource()
    {
        if (!OperatingSystem.IsWindows()) return SwapchainSource.CreateHeadless();

        // A popup has no border: its size is the size of its surface
        const uint WS_POPUP = 0x80000000;
        _window = CreateWindowEx(0, "STATIC", "XenoAtom.Graphics.Tests", WS_POPUP, 0, 0, InitialWidth, InitialHeight, 0, 0, 0, 0);
        Assert.AreNotEqual(0, _window);
        return SwapchainSource.CreateWin32(_window, 0);
    }

    private void ResizeWindow(int width, int height)
    {
        const uint SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 16;
        if (_window != 0) Assert.IsTrue(SetWindowPos(_window, 0, 0, 0, width, height, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE));
    }

    [LibraryImport("user32", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(IntPtr window);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
