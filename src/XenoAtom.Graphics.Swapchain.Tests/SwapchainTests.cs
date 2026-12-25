// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Renders to swapchains written with the public API only.
/// </summary>
[TestClass]
public class SwapchainTests : GraphicsDeviceTestBase
{
    private static readonly RgbaFloat[] Colors = [RgbaFloat.Red, RgbaFloat.Green, RgbaFloat.Blue, RgbaFloat.White];

    [TestMethod]
    public void SoftwareSwapchain_ShowsEachFrame()
    {
        using var swapchain = new SoftwareSwapchain(GD, 60, 40, PixelFormat.R32_Float);
        Assert.AreEqual(2, swapchain.ImageCount);
        Assert.IsNotNull(swapchain.OutputDescription.DepthAttachment);
        for (var i = 0; i < 6; i++)
        {
            if (i == 3)
            {
                swapchain.Resize(33, 21);
                Assert.AreEqual((33u, 21u), (swapchain.Width, swapchain.Height));
            }
            var color = Colors[i % Colors.Length];
            RenderFrame(swapchain, color);
            var expected = ToBytes(color);
            for (var texel = 0; texel < swapchain.Display.Length; texel += 4)
            {
                Assert.AreEqual(expected, new RgbaByte(swapchain.Display[texel + 2], swapchain.Display[texel + 1], swapchain.Display[texel], swapchain.Display[texel + 3]));
            }
        }
    }

    [TestMethod]
    [DataRow(ExternalMemoryHandleType.OpaqueFd)]
    [DataRow(ExternalMemoryHandleType.OpaqueWin32)]
    [DataRow(ExternalMemoryHandleType.DmaBuf)]
    public void SharedSwapchain_IsReadByCompositor(ExternalMemoryHandleType memory)
    {
        using var compositor = CreateCompositor(memory);
        using var swapchain = new SharedSwapchain(GD, compositor, 64, 32);
        for (var i = 0; i < 12; i++)
        {
            if (i == 7)
            {
                // The old images live until the compositor shows a new one
                swapchain.Resize(48, 16);
                Assert.AreEqual(1, swapchain.RetiredCount);
            }
            var color = Colors[i % Colors.Length];
            RenderFrame(swapchain, color);
            Assert.AreEqual(0, swapchain.RetiredCount);

            // Not each time, so that the frames overlap
            if (i % 3 == 0 || i == 7) Assert.AreEqual(ToBytes(color), compositor.ReadOutput(swapchain.Width - 1, swapchain.Height - 1));
        }
    }

    [TestMethod]
    [DataRow(ExternalMemoryHandleType.OpaqueFd)]
    [DataRow(ExternalMemoryHandleType.OpaqueWin32)]
    public void SharedSwapchain_FrameIsAbandoned(ExternalMemoryHandleType memory)
    {
        using var compositor = CreateCompositor(memory);
        using var swapchain = new SharedSwapchain(GD, compositor, 64, 32);
        for (var i = 0; i < 4; i++) RenderFrame(swapchain, RgbaFloat.Red);

        // The semaphore of the acquisition is consumed
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
        swapchain.Resize(32, 32);
        RenderFrame(swapchain, RgbaFloat.Green);
        Assert.AreEqual(ToBytes(RgbaFloat.Green), compositor.ReadOutput(0, 0));

        // And by the disposal
        for (var i = 0; i < 3; i++) RenderFrame(swapchain, RgbaFloat.Red);
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
    }

    [TestMethod]
    [DataRow(ExternalMemoryHandleType.OpaqueFd)]
    [DataRow(ExternalMemoryHandleType.OpaqueWin32)]
    public void SharedSwapchain_CompositorIsLost(ExternalMemoryHandleType memory)
    {
        using var compositor = CreateCompositor(memory);
        using var swapchain = new SharedSwapchain(GD, compositor, 64, 32);
        RenderFrame(swapchain, RgbaFloat.Red);

        Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
        compositor.IsClosed = true;
        Assert.Throws<InvalidOperationException>(() => swapchain.Present());

        // An exported sync file cannot be exported again. The value of a timeline can be sent again.
        if (compositor.Mode.UsesSyncFiles)
        {
            Assert.AreEqual(SwapchainState.Faulted, swapchain.State);
            var exception = Assert.Throws<GraphicsException>(() => swapchain.Acquire());
            Assert.IsInstanceOfType<InvalidOperationException>(exception.InnerException);
        }
        else
        {
            Assert.AreEqual(SwapchainState.Submitted, swapchain.State);
            compositor.IsClosed = false;
            Assert.AreEqual(SwapchainStatus.Success, swapchain.Present());
        }
    }

    [TestMethod]
    public void Frame_CallsMustBeInOrder()
    {
        using var swapchain = new SoftwareSwapchain(GD, 16, 16, null);
        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.End();

        Assert.AreEqual(SwapchainState.Idle, swapchain.State);
        Assert.Throws<InvalidOperationException>(() => swapchain.Framebuffer);
        Assert.Throws<InvalidOperationException>(() => swapchain.Present());
        Assert.Throws<InvalidOperationException>(() => GD.Submit(commands, swapchain));

        swapchain.Acquire();
        Assert.AreEqual(SwapchainState.Acquired, swapchain.State);
        Assert.Throws<InvalidOperationException>(() => swapchain.Acquire());
        Assert.IsNotNull(swapchain.Framebuffer);

        GD.Submit(commands, swapchain);
        Assert.AreEqual(SwapchainState.Submitted, swapchain.State);
        Assert.Throws<InvalidOperationException>(() => GD.Submit(commands, swapchain));
        Assert.Throws<InvalidOperationException>(() => swapchain.Acquire());

        Assert.AreEqual(SwapchainStatus.Success, swapchain.Present());
        Assert.AreEqual(SwapchainState.Idle, swapchain.State);

        // No submission of the caller
        swapchain.Acquire();
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Present());

        // An empty size
        swapchain.Resize(0, 16);
        Assert.AreEqual(SwapchainState.NeedsResize, swapchain.State);
        Assert.AreEqual(SwapchainStatus.OutOfDate, swapchain.Acquire());
        swapchain.Resize(16, 16);
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());

        swapchain.Dispose();
        swapchain.Dispose();
        Assert.Throws<ObjectDisposedException>(() => swapchain.Acquire());
    }

    [TestMethod]
    [DataRow(ExternalMemoryHandleType.OpaqueFd)]
    [DataRow(ExternalMemoryHandleType.OpaqueWin32)]
    public void Image_IsUsedOnlyByItsFrame(ExternalMemoryHandleType memory)
    {
        using var compositor = CreateCompositor(memory);
        using var swapchain = new SharedSwapchain(GD, compositor, 64, 32);
        swapchain.Acquire();
        using var commands = Clear(swapchain.Framebuffer, RgbaFloat.Red);

        // Without the swapchain
        Assert.Throws<GraphicsException>(() => GD.Submit(commands));
        GD.Submit(commands, swapchain);
        swapchain.Present();

        // With another image
        GD.WaitForIdle();
        swapchain.Acquire();
        Assert.Throws<GraphicsException>(() => GD.Submit(commands, swapchain));
        Assert.AreEqual(SwapchainState.Acquired, swapchain.State);

        // With an image that does not exist any more
        swapchain.Resize(32, 32);
        swapchain.Acquire();
        Assert.Throws<GraphicsException>(() => GD.Submit(commands, swapchain));
        swapchain.Present();
    }

    [TestMethod]
    public void Implementation_FailuresAreReported()
    {
        using var swapchain = new FakeSwapchain(GD);
        foreach (var status in new[] { SwapchainStatus.Timeout, SwapchainStatus.OutOfDate, SwapchainStatus.SurfaceLost })
        {
            swapchain.AcquireStatus = status;
            Assert.AreEqual(status, swapchain.Acquire(TimeSpan.Zero));
            Assert.AreEqual(SwapchainState.Idle, swapchain.State);
        }
        swapchain.AcquireStatus = SwapchainStatus.Suboptimal;
        Assert.AreEqual(SwapchainStatus.Suboptimal, swapchain.Acquire());

        // A present that fails can be tried again
        swapchain.PresentError = new GraphicsException("Not now");
        Assert.AreSame(swapchain.PresentError, Assert.Throws<GraphicsException>(() => swapchain.Present()));
        Assert.AreEqual(SwapchainState.Submitted, swapchain.State);
        swapchain.PresentError = null;
        swapchain.PresentStatus = SwapchainStatus.OutOfDate;
        Assert.AreEqual(SwapchainStatus.OutOfDate, swapchain.Present());
        Assert.AreEqual(SwapchainState.Idle, swapchain.State);

        // An image that is abandoned
        swapchain.Acquire();
        swapchain.Resize(8, 8);
        Assert.AreEqual(1, swapchain.CancelCount);

        // A resize that fails
        swapchain.ResizeError = new GraphicsException("No memory");
        Assert.Throws<GraphicsException>(() => swapchain.Resize(4, 4));
        Assert.AreEqual(SwapchainState.NeedsResize, swapchain.State);
        Assert.AreEqual(SwapchainStatus.OutOfDate, swapchain.Acquire());
        swapchain.ResizeError = null;
        swapchain.Resize(4, 4);
        Assert.AreEqual(4u, swapchain.Width);

        // The resources are disposed with their images
        Assert.AreEqual(2, swapchain.ResourcesDisposedCount);

        // An image that does not exist
        swapchain.ImageIndex = 1;
        Assert.Throws<GraphicsException>(() => swapchain.Acquire());
        Assert.AreEqual(SwapchainState.Faulted, swapchain.State);
        Assert.Throws<GraphicsException>(() => swapchain.Resize(4, 4));
        swapchain.Dispose();
        Assert.AreEqual(1, swapchain.DisposeCount);
        Assert.AreEqual(3, swapchain.ResourcesDisposedCount);
    }

    [TestMethod]
    public void SubmittedFrame_IsAbandoned()
    {
        using var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary));
        using var swapchain = new FakeSwapchain(GD) { PresentSemaphore = semaphore };
        RenderFrame(swapchain, RgbaFloat.Red);

        // The target never waits for the signal of this frame, and the next one signals the same semaphore
        swapchain.Acquire();
        GD.Submit(Clear(swapchain.Framebuffer, RgbaFloat.Red), swapchain);
        swapchain.Resize(8, 8);
        Assert.AreEqual(1, swapchain.CancelCount);
        RenderFrame(swapchain, RgbaFloat.Green);

        // Another swapchain can use it after the disposal
        swapchain.Acquire();
        GD.Submit(Clear(swapchain.Framebuffer, RgbaFloat.Red), swapchain);
        swapchain.Dispose();
        using var other = new FakeSwapchain(GD) { PresentSemaphore = semaphore };
        RenderFrame(other, RgbaFloat.Blue);
        GD.WaitForIdle();
    }

    [TestMethod]
    public void Resources_LiveAsLongAsACommandBufferUsesTheImage()
    {
        var swapchain = new FakeSwapchain(GD);
        swapchain.Acquire();
        var commands = Clear(swapchain.Framebuffer, RgbaFloat.Red);
        GD.Submit(commands, swapchain).Wait();
        swapchain.Present();
        swapchain.Dispose();
        Assert.AreEqual(0, swapchain.ResourcesDisposedCount);
        commands.Dispose();
        Assert.AreEqual(1, swapchain.ResourcesDisposedCount);
    }

    [TestMethod]
    [DataRow(ExternalMemoryHandleType.OpaqueFd)]
    [DataRow(ExternalMemoryHandleType.OpaqueWin32)]
    [DataRow(ExternalMemoryHandleType.DmaBuf)]
    public void SharedSwapchain_SubmittedFrameIsAbandoned(ExternalMemoryHandleType memory)
    {
        using var compositor = CreateCompositor(memory);
        using var swapchain = new SharedSwapchain(GD, compositor, 64, 32);

        // More frames than images, so that the semaphores of the abandoned frame are used again
        for (var i = 0; i < 8; i++)
        {
            swapchain.Acquire();
            using var commands = Clear(swapchain.Framebuffer, RgbaFloat.Red);
            GD.Submit(commands, swapchain);
            swapchain.Resize(32, 32);
            RenderFrame(swapchain, RgbaFloat.Green);
        }
        Assert.AreEqual(ToBytes(RgbaFloat.Green), compositor.ReadOutput(0, 0));
    }

    [TestMethod]
    [DataRow(ExternalMemoryHandleType.OpaqueFd)]
    [DataRow(ExternalMemoryHandleType.OpaqueWin32)]
    [DataRow(ExternalMemoryHandleType.DmaBuf)]
    public void SharedSwapchain_ResizedWithoutPresent(ExternalMemoryHandleType memory)
    {
        using var compositor = CreateCompositor(memory);
        using (var swapchain = new SharedSwapchain(GD, compositor, 64, 32))
        {
            RenderFrame(swapchain, RgbaFloat.Red);

            // Only the surface that is shown is kept, not the ones between
            for (var i = 1u; i <= 5; i++)
            {
                swapchain.Resize(16 * i, 16);
                Assert.AreEqual(1, swapchain.RetiredCount);
                Assert.AreEqual(2, compositor.SurfaceCount);
            }
            RenderFrame(swapchain, RgbaFloat.Blue);
            Assert.AreEqual(0, swapchain.RetiredCount);
            Assert.AreEqual(1, compositor.SurfaceCount);
            Assert.AreEqual(ToBytes(RgbaFloat.Blue), compositor.ReadOutput(79, 15));
        }
        Assert.AreEqual(0, compositor.SurfaceCount);
    }

    [TestMethod]
    [DataRow(ExternalMemoryHandleType.OpaqueFd)]
    [DataRow(ExternalMemoryHandleType.OpaqueWin32)]
    [DataRow(ExternalMemoryHandleType.DmaBuf)]
    public void SharedSwapchain_CompositorRefusesTheResize(ExternalMemoryHandleType memory)
    {
        using var compositor = CreateCompositor(memory);
        using var swapchain = new SharedSwapchain(GD, compositor, 64, 32);
        RenderFrame(swapchain, RgbaFloat.Red);

        compositor.IsClosed = true;
        Assert.Throws<InvalidOperationException>(() => swapchain.Resize(32, 32));
        Assert.AreEqual(SwapchainState.NeedsResize, swapchain.State);
        Assert.AreEqual(SwapchainStatus.OutOfDate, swapchain.Acquire());
        Assert.AreEqual(1, compositor.SurfaceCount);

        compositor.IsClosed = false;
        swapchain.Resize(32, 32);
        RenderFrame(swapchain, RgbaFloat.Green);
        Assert.AreEqual(ToBytes(RgbaFloat.Green), compositor.ReadOutput(31, 31));
    }

    [TestMethod]
    [DataRow(ExternalMemoryHandleType.OpaqueFd)]
    [DataRow(ExternalMemoryHandleType.OpaqueWin32)]
    public void Image_CannotBeAcquiredWithoutItsSwapchain(ExternalMemoryHandleType memory)
    {
        using var compositor = CreateCompositor(memory);
        using var swapchain = new SharedSwapchain(GD, compositor, 64, 32);
        swapchain.Acquire();
        var image = swapchain.Framebuffer.ColorTargets[0].Target;
        using var commands = Clear(swapchain.Framebuffer, RgbaFloat.Red);

        AssertRefused();
        GD.Submit(commands, swapchain);
        AssertRefused();
        swapchain.Present();
        GD.WaitForIdle();
        AssertRefused();
        RenderFrame(swapchain, RgbaFloat.Green);
        Assert.AreEqual(ToBytes(RgbaFloat.Green), compositor.ReadOutput(0, 0));

        // The transfers of the caller, as if the image was one of its external textures
        void AssertRefused()
        {
            var state = new ExternalTextureTransfer(image, Compositor.SharedState);
            Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { CommandBuffers = [commands], AcquiredTextures = [state], ReleasedTextures = [state] }));
            Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { AcquiredTextures = [state] }));
        }
    }

    [TestMethod]
    public void OrdinaryImage_IsUsedOnlyByItsFrame()
    {
        using var swapchain = new SoftwareSwapchain(GD, 16, 16, null);
        swapchain.Acquire();
        var image = swapchain.Framebuffer.ColorTargets[0].Target;
        using var commands = Clear(swapchain.Framebuffer, RgbaFloat.Red);

        // Without the swapchain
        Assert.Throws<GraphicsException>(() => GD.Submit(commands));
        Assert.Throws<GraphicsException>(() => GD.UpdateTexture(image, new byte[16 * 16 * 4], 0, 0, 0, 16, 16, 1, 0, 0));
        GD.Submit(commands, swapchain);
        swapchain.Present();
        Assert.Throws<GraphicsException>(() => GD.Submit(commands));

        // With another image
        swapchain.Acquire();
        Assert.Throws<GraphicsException>(() => GD.Submit(commands, swapchain));
        Assert.AreEqual(SwapchainState.Acquired, swapchain.State);
        swapchain.Present();

        // With an image that does not exist any more
        swapchain.Resize(16, 16);
        swapchain.Acquire();
        Assert.Throws<GraphicsException>(() => GD.Submit(commands, swapchain));
        swapchain.Present();
        RenderFrame(swapchain, RgbaFloat.Red);
        Assert.AreEqual(255, swapchain.Display[2]);
    }

    [TestMethod]
    public void SetImages_InvalidImages_Fails()
    {
        using var swapchain = new FakeSwapchain(GD);
        using var other = new FakeSwapchain(GD);
        var description = TextureDescription.Texture2D(16, 16, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget);
        var texture = GD.CreateTexture(description);
        var disposed = GD.CreateTexture(description);
        disposed.Dispose();
        other.Acquire();
        var owned = other.Framebuffer.ColorTargets[0].Target;

        Assert.Throws<ArgumentException>(() => swapchain.SetTextures());
        Assert.Throws<ArgumentException>(() => swapchain.SetTextures(texture, texture));
        Assert.Throws<ArgumentException>(() => swapchain.SetTextures(texture, owned));
        Assert.Throws<ObjectDisposedException>(() => swapchain.SetTextures(texture, disposed));
        Assert.Throws<ArgumentException>(() => swapchain.SetTextures(texture, GD.CreateTexture(description with { Width = 8 })));

        // Its recording would escape the checks of the swapchain
        var recorded = GD.CreateTexture(description);
        using var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, recorded));
        using var commands = Clear(framebuffer, RgbaFloat.Red);
        Assert.Throws<ArgumentException>(() => swapchain.SetTextures(recorded));

        // The textures still belong to the caller, and the swapchain has its image
        Assert.IsFalse(texture.IsDisposed);
        RenderFrame(swapchain, RgbaFloat.Red);
        swapchain.SetTextures(texture);
        RenderFrame(swapchain, RgbaFloat.Red);
    }

    [TestMethod]
    public void Resize_FailsAfterTheImagesAreSet()
    {
        using var swapchain = new FakeSwapchain(GD);
        swapchain.LateResizeError = new GraphicsException("The target refuses the images");
        Assert.AreSame(swapchain.LateResizeError, Assert.Throws<GraphicsException>(() => swapchain.Resize(8, 8)));
        Assert.AreEqual(SwapchainState.NeedsResize, swapchain.State);
        Assert.AreEqual(SwapchainStatus.OutOfDate, swapchain.Acquire());
        swapchain.LateResizeError = null;
        swapchain.Resize(8, 8);
        RenderFrame(swapchain, RgbaFloat.Red);
    }

    [TestMethod]
    public void Resources_ThatThrowDoNotLoseTheNewImages()
    {
        using var swapchain = new FakeSwapchain(GD) { DisposeError = new InvalidOperationException("The resources cannot be disposed") };
        for (var i = 1u; i <= 3; i++)
        {
            swapchain.Resize(8 * i, 8);
            Assert.AreEqual(8 * i, swapchain.Width);
            Assert.AreEqual((int)i, swapchain.ResourcesDisposedCount);
            RenderFrame(swapchain, RgbaFloat.Red);
            GD.WaitForIdle();
        }
    }

    [TestMethod]
    public void HeldImages_LiveAfterTheSwapchain()
    {
        var swapchain = new FakeSwapchain(GD);
        var first = swapchain.Hold();
        swapchain.Resize(8, 8);
        Assert.AreEqual(0, swapchain.ResourcesDisposedCount);
        first.Dispose();
        first.Dispose();
        Assert.AreEqual(1, swapchain.ResourcesDisposedCount);

        // Two parts of the target can hold them
        var second = swapchain.Hold();
        var third = swapchain.Hold();
        swapchain.Dispose();
        second.Dispose();
        Assert.AreEqual(1, swapchain.ResourcesDisposedCount);
        third.Dispose();
        Assert.AreEqual(2, swapchain.ResourcesDisposedCount);
    }

    [TestMethod]
    public unsafe void PresentCommands_OfOtherCode_AreSubmitted()
    {
        var device = new VkDevice(new VkDevice_T(GD.VulkanInfo.Device));
        Assert.AreEqual(VkResult.VK_SUCCESS, vkCreateEvent(device, new VkEventCreateInfo(), null, out var isExecuted));
        try
        {
            using var swapchain = new FakeSwapchain(GD);
            Assert.Throws<InvalidOperationException>(() => swapchain.PresentCommandBuffer);

            // The library sees no resource in this recording
            swapchain.RecordPresent = commands => vkCmdSetEvent(new VkCommandBuffer(new VkCommandBuffer_T(commands.Handle)), isExecuted, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT);
            RenderFrame(swapchain, RgbaFloat.Red);
            swapchain.WaitForLastFrame();
            Assert.AreEqual(VkResult.VK_EVENT_SET, vkGetEventStatus(device, isExecuted));
            Assert.Throws<InvalidOperationException>(() => swapchain.PresentCommandBuffer);

            // The next frame records nothing
            swapchain.RecordPresent = null;
            RenderFrame(swapchain, RgbaFloat.Red);
            swapchain.WaitForLastFrame();
        }
        finally
        {
            vkDestroyEvent(device, isExecuted, null);
        }
    }

    /// <summary>
    /// The images are UNorm, and a linear 0.5 is 188 in sRGB.
    /// </summary>
    [TestMethod]
    public void SoftwareSwapchain_IsRenderedInItsColorFormat()
    {
        const PixelFormat ColorFormat = PixelFormat.B8_G8_R8_A8_UNorm_SRgb;
        using var swapchain = new SoftwareSwapchain(GD, 16, 16, PixelFormat.R32_Float, ColorFormat);
        Assert.AreEqual(ColorFormat, swapchain.OutputDescription.ColorAttachments[0].Format);
        for (var i = 0; i < 4; i++)
        {
            RenderFrame(swapchain, i % 2 == 0 ? new RgbaFloat(0.5f, 0, 1, 0.5f) : RgbaFloat.Black);
            CollectionAssert.AreEqual(i % 2 == 0 ? new byte[] { 255, 0, 188, 128 } : [0, 0, 0, 255], swapchain.Display[^4..]);
        }
    }

    [TestMethod]
    [DataRow(ExternalMemoryHandleType.OpaqueFd)]
    [DataRow(ExternalMemoryHandleType.OpaqueWin32)]
    [DataRow(ExternalMemoryHandleType.DmaBuf)]
    public void SharedSwapchain_IsRenderedInItsColorFormat(ExternalMemoryHandleType memory)
    {
        using var compositor = CreateCompositor(memory, TextureUsage.MutableFormat);
        using var swapchain = new SharedSwapchain(GD, compositor, 64, 32, PixelFormat.R8_G8_B8_A8_UNorm_SRgb);
        for (var i = 0; i < 4; i++) RenderFrame(swapchain, new RgbaFloat(0.5f, 0, 1, 0.5f));
        Assert.AreEqual(new RgbaByte(188, 0, 255, 128), compositor.ReadOutput(0, 0));
    }

    [TestMethod]
    public void SetImages_WithAnImpossibleColorFormat_Fails()
    {
        using var swapchain = new FakeSwapchain(GD);
        var description = TextureDescription.Texture2D(16, 16, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget);
        var mutable = GD.CreateTexture(description with { Usage = TextureUsage.RenderTarget | TextureUsage.MutableFormat });

        // Each image needs the usage, and the textures still belong to the caller
        Assert.Throws<GraphicsException>(() => swapchain.SetTextures(PixelFormat.R8_G8_B8_A8_UNorm_SRgb, mutable, GD.CreateTexture(description)));
        Assert.Throws<GraphicsException>(() => swapchain.SetTextures(PixelFormat.R16_Float, mutable));
        RenderFrame(swapchain, RgbaFloat.Red);
        swapchain.SetTextures(PixelFormat.R8_G8_B8_A8_UNorm_SRgb, mutable);
        RenderFrame(swapchain, RgbaFloat.Red);
    }

    private Compositor CreateCompositor(ExternalMemoryHandleType memory, TextureUsage usage = 0)
    {
        var description = TextureDescription.Texture2D(64, 64, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget | TextureUsage.TransferSource | usage);
        if (SharingMode.Find(GD.Adapter, description, memory) is not { } mode)
        {
            Assert.Inconclusive($"{memory} or a kind of semaphore is not supported by the adapter.");
            throw new InvalidOperationException();
        }
        return new Compositor(GD.Adapter, mode);
    }

    private void RenderFrame(Swapchain swapchain, RgbaFloat color)
    {
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
        using var commands = Clear(swapchain.Framebuffer, color);
        GD.Submit(commands, swapchain);
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Present());
    }

    private CommandBuffer Clear(Framebuffer framebuffer, RgbaFloat color)
    {
        var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, color);
        if (framebuffer.DepthTarget is not null) commands.ClearDepthStencil(1);
        commands.End();
        return commands;
    }

    private static RgbaByte ToBytes(RgbaFloat color) => new((byte)(color.R * 255), (byte)(color.G * 255), (byte)(color.B * 255), (byte)(color.A * 255));

    /// <summary>
    /// A swapchain that is not shown, and whose results are chosen by the test.
    /// </summary>
    private sealed class FakeSwapchain : Swapchain
    {
        public FakeSwapchain(GraphicsDevice device) : base(device) => Resize(16, 16);

        public SwapchainStatus AcquireStatus { get; set; }
        public SwapchainStatus PresentStatus { get; set; }
        public Exception? PresentError { get; set; }
        public Exception? ResizeError { get; set; }
        public Exception? LateResizeError { get; set; }
        public Exception? DisposeError { get; init; }
        public GraphicsSemaphore? PresentSemaphore { get; init; }
        public int ImageIndex { get; set; }
        public int CancelCount { get; private set; }
        public int DisposeCount { get; private set; }
        public int ResourcesDisposedCount { get; private set; }

        protected override SwapchainStatus AcquireCore(TimeSpan timeout, out SwapchainAcquisition acquisition)
        {
            acquisition = new SwapchainAcquisition(ImageIndex);
            return AcquireStatus;
        }

        public Action<CommandBuffer>? RecordPresent { get; set; }
        public CommandBuffer PresentCommandBuffer => GetPresentCommandBuffer();
        public void WaitForLastFrame() => LastSubmission.Wait();

        protected override void RecordPresentCore(int imageIndex)
        {
            if (RecordPresent is not null) RecordPresent(GetPresentCommandBuffer());
        }

        protected override SemaphoreOperation? GetPresentSemaphore(int imageIndex) => PresentSemaphore is null ? default(SemaphoreOperation?) : PresentSemaphore;

        protected override SwapchainStatus PresentCore(int imageIndex, SubmissionToken submission)
        {
            if (PresentError is not null) throw PresentError;
            if (PresentSemaphore is not null) Device.Submit(new SubmitDescription { WaitSemaphores = [PresentSemaphore] });
            return PresentStatus;
        }

        protected override void CancelAcquireCore(int imageIndex, SubmissionToken submission)
        {
            // The image can be destroyed at once in the test
            submission.Wait();
            CancelCount++;
        }

        protected override void ResizeCore(uint width, uint height)
        {
            if (ResizeError is not null) throw ResizeError;
            LastSubmission.Wait();
            var texture = Device.CreateTexture(TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
            Device.Flush().Wait();
            SetImages([new SwapchainImage(texture)], null, new Resources(this));
            if (LateResizeError is not null) throw LateResizeError;
        }

        public void SetTextures(params Texture[] textures) => SetTextures(null, textures);

        public void SetTextures(PixelFormat? colorFormat, params Texture[] textures) => SetImages(Array.ConvertAll(textures, texture => new SwapchainImage(texture)), colorFormat, null, null);

        public IDisposable Hold() => HoldImages();

        protected override void DisposeCore() => DisposeCount++;

        private sealed class Resources(FakeSwapchain swapchain) : IDisposable
        {
            public void Dispose()
            {
                swapchain.ResourcesDisposedCount++;
                if (swapchain.DisposeError is not null) throw swapchain.DisposeError;
            }
        }
    }
}
