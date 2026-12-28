// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Vk;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Tests Direct3D 11 NT handle texture import, keyed mutex synchronization, and <see cref="ExternalSemaphoreHandleType.D3D11Fence"/>.
/// </summary>
[TestClass]
public sealed unsafe class D3D11InteropTests : GraphicsDeviceTestBase
{
    [TestMethod]
    public void D3D11_Validation_RefusesInvalidHandlesAndTransfers()
    {
        var rgbaDesc = TextureDescription.Texture2D(16, 16, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled);

        // D3D11Texture is import-only
        Assert.Throws<GraphicsException>(() => GD.CreateExportableTexture(rgbaDesc, new TextureExportDescription(ExternalMemoryHandleType.D3D11Texture)));

        // Null and INVALID_HANDLE_VALUE (-1) are always rejected
        Assert.Throws<GraphicsException>(() => GD.ImportTexture(rgbaDesc, TextureImportDescription.FromD3D11Texture(0)));
        Assert.Throws<GraphicsException>(() => GD.ImportTexture(rgbaDesc, TextureImportDescription.FromD3D11Texture(-1)));

        using var timeline = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        Assert.Throws<GraphicsException>(() => timeline.ImportHandle(ExternalSemaphoreHandleType.D3D11Fence, 0));
        Assert.Throws<GraphicsException>(() => timeline.ImportHandle(ExternalSemaphoreHandleType.D3D11Fence, -1));

        // D3D11Fence is timeline-only
        Assert.AreEqual(default, GD.Adapter.GetExternalSemaphoreProperties(SemaphoreKind.Binary, ExternalSemaphoreHandleType.D3D11Fence));
        Assert.Throws<InvalidOperationException>(() => GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary) { ExportType = ExternalSemaphoreHandleType.D3D11Fence }));
        using var binary = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary));
        Assert.Throws<InvalidOperationException>(() => binary.ImportHandle(ExternalSemaphoreHandleType.D3D11Fence, 1));

        // Keyed mutex transfer helpers validate timeout and set expected state
        using var backing = GD.CreateTexture(rgbaDesc);
        using var wrapped = GD.WrapTexture(rgbaDesc, backing.Handle);
        var acquire = ExternalTextureTransfer.AcquireKeyed(wrapped, key: 1, TimeSpan.FromMilliseconds(250));
        var infinite = ExternalTextureTransfer.AcquireKeyed(wrapped, key: 1, Timeout.InfiniteTimeSpan);
        var maxFinite = ExternalTextureTransfer.AcquireKeyed(wrapped, key: 1, TimeSpan.MaxValue);
        var subMillisecond = ExternalTextureTransfer.AcquireKeyed(wrapped, key: 1, TimeSpan.FromMicroseconds(500));
        var release = ExternalTextureTransfer.ReleaseKeyed(wrapped, key: 2);
        Assert.AreEqual(1ul, acquire.KeyedMutexKey);
        Assert.AreEqual(250u, acquire.KeyedMutexTimeoutMilliseconds);
        Assert.AreEqual(uint.MaxValue, infinite.KeyedMutexTimeoutMilliseconds);
        Assert.AreEqual(uint.MaxValue - 1, maxFinite.KeyedMutexTimeoutMilliseconds);
        Assert.AreEqual(1u, subMillisecond.KeyedMutexTimeoutMilliseconds);
        Assert.AreEqual(2ul, release.KeyedMutexKey);
        Assert.AreEqual(ExternalTextureOwner.Foreign, acquire.State.Owner);
        Assert.AreEqual(TextureLayout.General, acquire.State.Layout);
        Assert.Throws<ArgumentOutOfRangeException>(() => ExternalTextureTransfer.AcquireKeyed(wrapped, key: 1, TimeSpan.FromMilliseconds(-2)));

        // Mismatched direction and non-D3D11 textures are refused
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { AcquiredTextures = [release] }));
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { ReleasedTextures = [acquire] }));
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { AcquiredTextures = [acquire] }));
    }

    [TestMethod]
    public void Submit_KeyedMutexTimeout_ThrowsTimeoutExceptionAndRestoresState()
    {
        var desc = TextureDescription.Texture2D(16, 16, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled);
        using var backing = GD.CreateTexture(desc);
        using var wrapped = GD.WrapTexture(desc, backing.Handle);
        using var timeline = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.End();

        var state = new ExternalTextureState(TextureLayout.General);
        var beforeSubmitted = GD.SubmittedValue;
        GD.FailingCall = NativeCall.QueueSubmitTimeout;
        Assert.Throws<TimeoutException>(() => GD.Submit(new SubmitDescription
        {
            CommandBuffers = [cb],
            AcquiredTextures = [new ExternalTextureTransfer(wrapped, ExternalTextureState.Discarded)],
            ReleasedTextures = [new ExternalTextureTransfer(wrapped, state)],
            SignalSemaphores = [new SemaphoreOperation(timeline, 1)]
        }));

        // Nothing was submitted and all state (submitted value, texture ownership, semaphore, command buffer) is restored
        Assert.AreEqual(beforeSubmitted, GD.SubmittedValue);
        Assert.IsFalse(wrapped.IsAcquired);
        Assert.AreEqual(0ul, timeline.Value);

        // Retrying the exact same submission succeeds
        GD.Submit(new SubmitDescription
        {
            CommandBuffers = [cb],
            AcquiredTextures = [new ExternalTextureTransfer(wrapped, ExternalTextureState.Discarded)],
            ReleasedTextures = [new ExternalTextureTransfer(wrapped, state)],
            SignalSemaphores = [new SemaphoreOperation(timeline, 1)]
        }).Wait();
        Assert.AreEqual(1ul, timeline.Value);
    }

    // With NVIDIA 610.88 the D3D11 and Vulkan layouts of plane 1 disagree at 64x64 even though
    // D3D11 reads both planes back correctly. This extent works on both drivers and still tests padded rows.
    private const uint Width = 64;
    private const uint Height = 1024;

    [TestMethod]
    public void D3D11_SharedNV12AndFence_SamplesExpectedPixels()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Direct3D 11 interop requires Windows.");
        }
        if ((GD.Features & GraphicsFeatures.ExternalMemoryWin32) == 0 || (GD.Features & GraphicsFeatures.ExternalSemaphoreWin32) == 0)
        {
            Assert.Inconclusive("The adapter does not support ExternalMemoryWin32 and ExternalSemaphoreWin32.");
        }

        var nv12Desc = TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.NV12, TextureUsage.Sampled);
        if (!GD.Adapter.TryGetExternalTextureProperties(nv12Desc, ExternalMemoryHandleType.D3D11Texture, null, out var texProps) || !texProps.IsImportable)
        {
            Assert.Inconclusive("The adapter cannot import a Direct3D 11 NV12 texture.");
        }
        if (!GD.Adapter.GetExternalSemaphoreProperties(SemaphoreKind.Timeline, ExternalSemaphoreHandleType.D3D11Fence).IsImportable)
        {
            Assert.Inconclusive("The adapter cannot import a Direct3D 11 timeline fence.");
        }

        using var d3d = D3D11Session.CreateForLuid(GD.Adapter.DeviceLuid);
        if (!d3d.SupportsSharedNV12())
        {
            Assert.Inconclusive("The Direct3D 11 device does not support ExtendedNV12SharedTextureSupported.");
        }
        using var sharedTex = d3d.CreateNV12Texture(Width, Height, D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE, 0, D3D11_RESOURCE_MISC_SHARED | D3D11_RESOURCE_MISC_SHARED_NTHANDLE);
        using var stagingTex = d3d.CreateNV12Texture(Width, Height, D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_WRITE, 0);
        using var fence = d3d.CreateSharedFence();

        var texHandle = sharedTex.CreateSharedHandle();
        Texture imported;
        try
        {
            imported = GD.ImportTexture(nv12Desc, TextureImportDescription.FromD3D11Texture(texHandle));
        }
        finally
        {
            CloseHandle(texHandle);
        }

        using var _ = imported;

        // Incompatible handover layout is rejected cleanly
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription
        {
            AcquiredTextures = [new ExternalTextureTransfer(imported, new ExternalTextureState(TextureLayout.ShaderReadOnly, ExternalTextureOwner.External))]
        }));

        Assert.IsTrue(imported.IsExternal);
        Assert.AreEqual(0, imported.PlaneCount);

        using var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        var fenceHandle = fence.CreateSharedHandle();
        try
        {
            semaphore.ImportHandle(ExternalSemaphoreHandleType.D3D11Fence, fenceHandle);
        }
        finally
        {
            CloseHandle(fenceHandle);
        }

        using var yView = GD.CreatePlaneView(imported, 0);
        using var uvView = GD.CreatePlaneView(imported, 1);
        using var target = GD.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        using var readback = GD.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Staging));
        using var fb = GD.CreateFramebuffer(new FramebufferDescription(null, target));
        using var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("PlaneY", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("PlaneUV", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("PlaneSampler", ResourceKind.Sampler, ShaderStages.Fragment)));
        using var set = GD.CreateResourceSet(new ResourceSetDescription(layout, yView, uvView, GD.PointSampler));
        using var pipeline = GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend,
            DepthStencilStateDescription.Disabled,
            RasterizerStateDescription.CullNone,
            PrimitiveTopology.TriangleStrip,
            new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "FullScreenBlit", "SampleTwoPlanes")),
            layout,
            fb.OutputDescription));
        using var cb = GD.CreateCommandBuffer();

        var outside = new ExternalTextureState(TextureLayout.General,
            (GD.Features & GraphicsFeatures.ForeignQueueFamily) != 0 ? ExternalTextureOwner.Foreign : ExternalTextureOwner.External);

        // Two frames with different patterns, reusing the imported texture and plane views
        for (uint frame = 0; frame < 2; frame++)
        {
            d3d.WriteNV12Pattern(stagingTex, Width, Height, frame);
            d3d.CopyResource(sharedTex, stagingTex);
            var producerValue = frame * 2 + 1;
            var consumerValue = frame * 2 + 2;
            d3d.SignalFence(fence, producerValue);
            d3d.Flush();

            cb.Begin(CommandBufferBeginFlags.OneTime);
            cb.SetFramebuffer(fb);
            cb.SetPipeline(pipeline);
            cb.SetGraphicsResourceSet(0, set);
            cb.Draw(4);
            cb.CopyTexture(target, readback);
            cb.End();

            GD.Submit(new SubmitDescription
            {
                CommandBuffers = [cb],
                WaitSemaphores = [new SemaphoreOperation(semaphore, producerValue)],
                AcquiredTextures = [new ExternalTextureTransfer(imported, outside)],
                ReleasedTextures = [new ExternalTextureTransfer(imported, outside)],
                SignalSemaphores = [new SemaphoreOperation(semaphore, consumerValue)]
            });

            Assert.IsTrue(semaphore.Wait(consumerValue, TimeSpan.FromSeconds(5)), $"Frame {frame} timed out waiting for Vulkan signal.");
            Assert.IsGreaterThanOrEqualTo(consumerValue, fence.GetCompletedValue(), $"D3D11 fence did not observe Vulkan signal on frame {frame}.");

            var map = GD.Map<RgbaByte>(readback, MapMode.Read);
            try
            {
                for (uint py = 0; py < Height; py++)
                {
                    for (uint px = 0; px < Width; px++)
                    {
                        ComputeExpectedNV12(px, py, frame, out var expectedY, out var expectedU, out var expectedV);
                        var actual = map[px, py];
                        Assert.AreEqual(expectedY, actual.R, 1, $"frame={frame} ({px},{py}) Y");
                        Assert.AreEqual(expectedU, actual.G, 1, $"frame={frame} ({px},{py}) U");
                        Assert.AreEqual(expectedV, actual.B, 1, $"frame={frame} ({px},{py}) V");
                        Assert.AreEqual(255, actual.A);
                    }
                }
            }
            finally
            {
                GD.Unmap(readback);
            }
        }

        // Steady-state re-use of the imported texture must not allocate managed memory
        ulong nextValue = 4;
        void RunSteadyFrame()
        {
            var prod = ++nextValue;
            var cons = ++nextValue;
            d3d.SignalFence(fence, prod);
            d3d.Flush();
            cb.Begin(CommandBufferBeginFlags.OneTime);
            cb.SetFramebuffer(fb);
            cb.SetPipeline(pipeline);
            cb.SetGraphicsResourceSet(0, set);
            cb.Draw(4);
            cb.End();
            GD.Submit(new SubmitDescription
            {
                CommandBuffers = [cb],
                WaitSemaphores = [new SemaphoreOperation(semaphore, prod)],
                AcquiredTextures = [new ExternalTextureTransfer(imported, outside)],
                ReleasedTextures = [new ExternalTextureTransfer(imported, outside)],
                SignalSemaphores = [new SemaphoreOperation(semaphore, cons)]
            }).Wait();
        }

        for (var i = 0; i < 4; i++) RunSteadyFrame();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 8; i++) RunSteadyFrame();
        Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [TestMethod]
    public void D3D11_KeyedMutex_HeldKey_TimesOutAndCanBeRetried()
    {
        var desc = TextureDescription.Texture2D(64, 64, 1, 1, PixelFormat.NV12, TextureUsage.Sampled);
        using var d3d = CreateKeyedNV12Session(desc);
        using var sharedTex = d3d.CreateKeyedNV12Texture(desc);
        using var mutex = sharedTex.QueryKeyedMutex();
        using var imported = ImportSharedTexture(sharedTex, desc);
        using var timeline = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        using var commands = GD.CreateCommandBuffer();
        commands.Begin(CommandBufferBeginFlags.OneTime);
        commands.End();

        SubmissionToken HandOver(TimeSpan timeout) => GD.Submit(new SubmitDescription
        {
            CommandBuffers = [commands],
            SignalSemaphores = [new SemaphoreOperation(timeline, 1)],
            AcquiredTextures = [ExternalTextureTransfer.AcquireKeyed(imported, key: 0, timeout)],
            ReleasedTextures = [ExternalTextureTransfer.ReleaseKeyed(imported, key: 1)]
        });

        var beforeSubmitted = GD.SubmittedValue;
        mutex.AcquireSync(0, 5000);
        try
        {
            // The key is correct, but D3D11 still owns the mutex. Only Submit should time out.
            Assert.Throws<TimeoutException>(() => HandOver(TimeSpan.FromMilliseconds(50)));
        }
        finally
        {
            // Also unblock a driver that queued the acquire instead of reporting VK_TIMEOUT.
            mutex.ReleaseSync(0);
            d3d.Flush();
        }

        Assert.AreEqual(beforeSubmitted, GD.SubmittedValue);
        Assert.IsFalse(imported.IsAcquired);

        Assert.AreEqual(0ul, timeline.Value);
        var retry = HandOver(TimeSpan.FromSeconds(5));
        Assert.IsTrue(retry.Wait(TimeSpan.FromSeconds(5)), "The keyed mutex retry did not complete.");
        Assert.AreEqual(1ul, timeline.Value);
        mutex.AcquireSync(1, 5000);
        mutex.ReleaseSync(0);
    }

    [TestMethod]
    public void D3D11_KeyedMutex_FailedSubmission_ReturnsPreviouslyAcquiredKeys()
    {
        var desc = TextureDescription.Texture2D(64, 64, 1, 1, PixelFormat.NV12, TextureUsage.Sampled);
        using var d3d = CreateKeyedNV12Session(desc);
        using var first = d3d.CreateKeyedNV12Texture(desc);
        using var second = d3d.CreateKeyedNV12Texture(desc);
        using var firstMutex = first.QueryKeyedMutex();
        using var secondMutex = second.QueryKeyedMutex();
        using var firstTexture = ImportSharedTexture(first, desc);
        using var secondTexture = ImportSharedTexture(second, desc);

        SubmissionToken HandOver() => GD.Submit(new SubmitDescription
        {
            AcquiredTextures = [ExternalTextureTransfer.AcquireKeyed(firstTexture, 7, TimeSpan.FromSeconds(5)),
                                ExternalTextureTransfer.AcquireKeyed(secondTexture, 0, TimeSpan.FromMilliseconds(50))],
            ReleasedTextures = [ExternalTextureTransfer.ReleaseKeyed(firstTexture, 1), ExternalTextureTransfer.ReleaseKeyed(secondTexture, 1)]
        });

        firstMutex.AcquireSync(0, 5000);
        firstMutex.ReleaseSync(7);
        secondMutex.AcquireSync(0, 5000);
        d3d.Flush();
        try
        {
            Assert.Throws<TimeoutException>(() => HandOver());
            // The first mutex must be back at its original key, not the requested release key.
            firstMutex.AcquireSync(7, 5000);
            firstMutex.ReleaseSync(7);
        }
        finally
        {
            secondMutex.ReleaseSync(0);
            d3d.Flush();
        }

        // Even when both acquires succeed, the command submission itself can still fail.
        GD.FailingCall = NativeCall.QueueSubmit;
        Assert.Throws<GraphicsException>(() => HandOver());
        Assert.IsTrue(HandOver().Wait(TimeSpan.FromSeconds(5)));
        firstMutex.AcquireSync(1, 5000);
        firstMutex.ReleaseSync(0);
        secondMutex.AcquireSync(1, 5000);
        secondMutex.ReleaseSync(0);
    }

    private D3D11Session CreateKeyedNV12Session(TextureDescription nv12Desc)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Direct3D 11 keyed mutex interop requires Windows.");
        }
        if ((GD.Features & GraphicsFeatures.Win32KeyedMutex) == 0)
        {
            Assert.Inconclusive("The adapter does not support GraphicsFeatures.Win32KeyedMutex.");
        }

        if (!GD.Adapter.TryGetExternalTextureProperties(nv12Desc, ExternalMemoryHandleType.D3D11Texture, null, out var texProps) || !texProps.IsImportable)
        {
            Assert.Inconclusive("The adapter cannot import a Direct3D 11 NV12 texture.");
        }

        var d3d = D3D11Session.CreateForLuid(GD.Adapter.DeviceLuid);
        if (!d3d.SupportsSharedNV12())
        {
            d3d.Dispose();
            Assert.Inconclusive("The Direct3D 11 device does not support ExtendedNV12SharedTextureSupported.");
        }
        return d3d;
    }

    private Texture ImportSharedTexture(D3D11Texture texture, TextureDescription desc)
    {
        var handle = texture.CreateSharedHandle();
        try
        {
            return GD.ImportTexture(desc, TextureImportDescription.FromD3D11Texture(handle));
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [TestMethod]
    public void D3D11_KeyedMutex_SharedNV12_SamplesExpectedPixels()
    {
        var nv12Desc = TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.NV12, TextureUsage.Sampled);
        using var d3d = CreateKeyedNV12Session(nv12Desc);
        using var sharedTex = d3d.CreateKeyedNV12Texture(nv12Desc);
        using var sharedTex2 = d3d.CreateKeyedNV12Texture(nv12Desc);
        using var stagingTex = d3d.CreateNV12Texture(Width, Height, D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_WRITE, 0);
        using var mutex = sharedTex.QueryKeyedMutex();
        using var mutex2 = sharedTex2.QueryKeyedMutex();
        using var imported = ImportSharedTexture(sharedTex, nv12Desc);
        using var imported2 = ImportSharedTexture(sharedTex2, nv12Desc);
        using var yView = GD.CreatePlaneView(imported, 0);
        using var uvView = GD.CreatePlaneView(imported, 1);
        using var target = GD.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        using var readback = GD.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Staging));
        using var fb = GD.CreateFramebuffer(new FramebufferDescription(null, target));
        using var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("PlaneY", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("PlaneUV", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("PlaneSampler", ResourceKind.Sampler, ShaderStages.Fragment)));
        using var set = GD.CreateResourceSet(new ResourceSetDescription(layout, yView, uvView, GD.PointSampler));
        using var pipeline = GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend,
            DepthStencilStateDescription.Disabled,
            RasterizerStateDescription.CullNone,
            PrimitiveTopology.TriangleStrip,
            new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "FullScreenBlit", "SampleTwoPlanes")),
            layout,
            fb.OutputDescription));
        using var cb = GD.CreateCommandBuffer();

        // D3D11 acquires key 0 on both textures, writes pattern, releases key 1
        mutex.AcquireSync(0, 5000);
        mutex2.AcquireSync(0, 5000);
        d3d.WriteNV12Pattern(stagingTex, Width, Height, 1);
        d3d.CopyResource(sharedTex, stagingTex);
        d3d.CopyResource(sharedTex2, stagingTex);
        mutex.ReleaseSync(1);
        mutex2.ReleaseSync(1);
        d3d.Flush();

        cb.Begin(CommandBufferBeginFlags.OneTime);
        cb.SetFramebuffer(fb);
        cb.SetPipeline(pipeline);
        cb.SetGraphicsResourceSet(0, set);
        cb.Draw(4);
        cb.CopyTexture(target, readback);
        cb.End();

        // Acquire and release two distinct keyed textures in a single submission
        GD.Submit(new SubmitDescription
        {
            CommandBuffers = [cb],
            AcquiredTextures = [ExternalTextureTransfer.AcquireKeyed(imported, key: 1, TimeSpan.FromSeconds(5)), ExternalTextureTransfer.AcquireKeyed(imported2, key: 1, TimeSpan.FromSeconds(5))],
            ReleasedTextures = [ExternalTextureTransfer.ReleaseKeyed(imported, key: 2), ExternalTextureTransfer.ReleaseKeyed(imported2, key: 2)]
        }).Wait();

        // Confirm Vulkan released key 2 back to D3D11 on both textures
        mutex.AcquireSync(2, 5000);
        mutex.ReleaseSync(0);
        mutex2.AcquireSync(2, 5000);
        mutex2.ReleaseSync(0);

        var map = GD.Map<RgbaByte>(readback, MapMode.Read);
        try
        {
            for (uint py = 0; py < Height; py++)
            {
                for (uint px = 0; px < Width; px++)
                {
                    ComputeExpectedNV12(px, py, 1, out var expectedY, out var expectedU, out var expectedV);
                    var actual = map[px, py];
                    Assert.AreEqual(expectedY, actual.R, 1, $"keyed ({px},{py}) Y");
                    Assert.AreEqual(expectedU, actual.G, 1, $"keyed ({px},{py}) U");
                    Assert.AreEqual(expectedV, actual.B, 1, $"keyed ({px},{py}) V");
                    Assert.AreEqual(255, actual.A);
                }
            }
        }
        finally
        {
            GD.Unmap(readback);
        }

        // Steady-state keyed mutex handovers must not allocate managed memory
        void RunSteadyKeyedFrame()
        {
            mutex.AcquireSync(0, 5000);
            mutex.ReleaseSync(1);
            d3d.Flush();
            cb.Begin(CommandBufferBeginFlags.OneTime);
            cb.SetFramebuffer(fb);
            cb.SetPipeline(pipeline);
            cb.SetGraphicsResourceSet(0, set);
            cb.Draw(4);
            cb.End();
            GD.Submit(new SubmitDescription
            {
                CommandBuffers = [cb],
                AcquiredTextures = [ExternalTextureTransfer.AcquireKeyed(imported, key: 1, TimeSpan.FromSeconds(5))],
                ReleasedTextures = [ExternalTextureTransfer.ReleaseKeyed(imported, key: 2)]
            }).Wait();
            mutex.AcquireSync(2, 5000);
            mutex.ReleaseSync(0);
        }

        for (var i = 0; i < 4; i++) RunSteadyKeyedFrame();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 8; i++) RunSteadyKeyedFrame();
        Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static void ComputeExpectedNV12(uint x, uint y, uint frame, out byte luma, out byte u, out byte v)
    {
        luma = (byte)(16 + ((x * 3 + y * 2 + frame * 37) & 0xBF));
        var cx = x / 2;
        var cy = y / 2;
        u = (byte)(32 + ((cx * 5 + cy * 3 + frame * 29) & 0xBF));
        v = (byte)(48 + ((cx * 3 + cy * 7 + frame * 53) & 0x9F));
    }

    // Direct3D 11 / DXGI / Win32 minimal P/Invoke + COM vtable helpers (Windows only)
    private const uint DXGI_FORMAT_NV12 = 103;
    private const uint D3D_DRIVER_TYPE_UNKNOWN = 0;
    private const uint D3D_FEATURE_LEVEL_11_1 = 0xb100;
    private const uint D3D_FEATURE_LEVEL_11_0 = 0xb000;
    private const uint D3D11_SDK_VERSION = 7;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const uint D3D11_USAGE_DEFAULT = 0;
    private const uint D3D11_USAGE_STAGING = 3;
    private const uint D3D11_BIND_SHADER_RESOURCE = 0x8;
    private const uint D3D11_CPU_ACCESS_WRITE = 0x10000;
    private const uint D3D11_RESOURCE_MISC_SHARED = 0x2;
    private const uint D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX = 0x100;
    private const uint D3D11_RESOURCE_MISC_SHARED_NTHANDLE = 0x800;
    private const uint D3D11_MAP_WRITE = 2;
    private const uint D3D11_FEATURE_D3D11_OPTIONS4 = 17;
    private const uint D3D11_FENCE_FLAG_SHARED = 0x2;
    private const uint GENERIC_ALL = 0x10000000;
    private const uint DXGI_SHARED_RESOURCE_READ = 0x80000000;
    private const uint DXGI_SHARED_RESOURCE_WRITE = 1;
    private const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);

    private static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IID_IDXGIResource1 = new("30961379-4609-4a41-998e-54fe567ee0c1");
    private static readonly Guid IID_IDXGIKeyedMutex = new("9d8e1289-d7b3-465f-8126-250e349af85d");
    private static readonly Guid IID_ID3D11Device5 = new("8ffde202-a0e7-45df-9e01-e837801b5ea0");
    private static readonly Guid IID_ID3D11DeviceContext4 = new("917600da-f58c-4c33-98d8-3e15b390fa24");
    private static readonly Guid IID_ID3D11Fence = new("affde9d1-1df7-4bb7-8a34-0f46251dab80");

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_ADAPTER_DESC1
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public ulong AdapterLuid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_MAPPED_SUBRESOURCE
    {
        public void* pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(Guid* riid, void** ppFactory);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(
        void* pAdapter,
        uint driverType,
        nint software,
        uint flags,
        uint* pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        void** ppDevice,
        uint* pFeatureLevel,
        void** ppImmediateContext);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int CloseHandle(nint hObject);

    private static void** Vtbl(void* com) => *(void***)com;

    private static int ComQueryInterface(void* com, Guid iid, out void* result)
    {
        void* ptr = null;
        var hr = ((delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)Vtbl(com)[0])(com, &iid, &ptr);
        result = ptr;
        return hr;
    }

    private static void ComRelease(ref void* com)
    {
        if (com is null) return;
        ((delegate* unmanaged[Stdcall]<void*, uint>)Vtbl(com)[2])(com);
        com = null;
    }

    private static void CheckHr(int hr, string operation)
    {
        if (hr < 0) Assert.Fail($"{operation} failed with HRESULT 0x{hr:X8}.");
    }

    private sealed class D3D11Session : IDisposable
    {
        private void* _device;
        private void* _device5;
        private void* _context;
        private void* _context4;

        private D3D11Session(void* device, void* device5, void* context, void* context4)
        {
            _device = device;
            _device5 = device5;
            _context = context;
            _context4 = context4;
        }

        public static D3D11Session CreateForLuid(ulong? targetLuid)
        {
            if (targetLuid is not { } luid)
            {
                Assert.Inconclusive("The Vulkan adapter does not report a Windows LUID.");
                throw new InvalidOperationException();
            }

            void* factory = null;
            void* adapter = null;
            void* device = null;
            void* device5 = null;
            void* context = null;
            void* context4 = null;
            try
            {
                var factoryIid = IID_IDXGIFactory1;
                CheckHr(CreateDXGIFactory1(&factoryIid, &factory), "CreateDXGIFactory1");

                for (uint i = 0; ; i++)
                {
                    void* candidate = null;
                    var hr = ((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)Vtbl(factory)[12])(factory, i, &candidate);
                    if (hr == DXGI_ERROR_NOT_FOUND) break;
                    CheckHr(hr, "IDXGIFactory1::EnumAdapters1");

                    var desc = new DXGI_ADAPTER_DESC1();
                    CheckHr(((delegate* unmanaged[Stdcall]<void*, DXGI_ADAPTER_DESC1*, int>)Vtbl(candidate)[10])(candidate, &desc), "IDXGIAdapter1::GetDesc1");
                    if (desc.AdapterLuid == luid)
                    {
                        adapter = candidate;
                        break;
                    }
                    ComRelease(ref candidate);
                }

                if (adapter is null)
                {
                    Assert.Inconclusive($"No DXGI adapter found matching Vulkan LUID 0x{luid:X16}.");
                }

                var levels = stackalloc uint[] { D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0 };
                uint chosenLevel = 0;
                CheckHr(D3D11CreateDevice(adapter, D3D_DRIVER_TYPE_UNKNOWN, 0, D3D11_CREATE_DEVICE_BGRA_SUPPORT, levels, 2, D3D11_SDK_VERSION, &device, &chosenLevel, &context), "D3D11CreateDevice");

                if (ComQueryInterface(device, IID_ID3D11Device5, out device5) < 0 || ComQueryInterface(context, IID_ID3D11DeviceContext4, out context4) < 0)
                {
                    Assert.Inconclusive("Direct3D 11.4 (ID3D11Device5 / ID3D11DeviceContext4) is not available.");
                }

                var session = new D3D11Session(device, device5, context, context4);
                device = device5 = context = context4 = null;
                return session;
            }
            finally
            {
                ComRelease(ref context4);
                ComRelease(ref context);
                ComRelease(ref device5);
                ComRelease(ref device);
                ComRelease(ref adapter);
                ComRelease(ref factory);
            }
        }

        public bool SupportsSharedNV12()
        {
            int supported = 0;
            var hr = ((delegate* unmanaged[Stdcall]<void*, uint, void*, uint, int>)Vtbl(_device)[33])(_device, D3D11_FEATURE_D3D11_OPTIONS4, &supported, sizeof(int));
            return hr >= 0 && supported != 0;
        }

        public D3D11Texture CreateKeyedNV12Texture(TextureDescription desc)
            => CreateNV12Texture(desc.Width, desc.Height, D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE, 0, D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX | D3D11_RESOURCE_MISC_SHARED_NTHANDLE);

        public D3D11Texture CreateNV12Texture(uint width, uint height, uint usage, uint bindFlags, uint cpuAccessFlags, uint miscFlags)
        {
            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = DXGI_FORMAT_NV12,
                SampleCount = 1,
                SampleQuality = 0,
                Usage = usage,
                BindFlags = bindFlags,
                CPUAccessFlags = cpuAccessFlags,
                MiscFlags = miscFlags
            };
            void* texture = null;
            CheckHr(((delegate* unmanaged[Stdcall]<void*, D3D11_TEXTURE2D_DESC*, void*, void**, int>)Vtbl(_device)[5])(_device, &desc, null, &texture), "ID3D11Device::CreateTexture2D");
            return new D3D11Texture(texture);
        }

        public D3D11Fence CreateSharedFence()
        {
            void* fence = null;
            var iid = IID_ID3D11Fence;
            CheckHr(((delegate* unmanaged[Stdcall]<void*, ulong, uint, Guid*, void**, int>)Vtbl(_device5)[68])(_device5, 0, D3D11_FENCE_FLAG_SHARED, &iid, &fence), "ID3D11Device5::CreateFence");
            return new D3D11Fence(fence);
        }

        public void WriteNV12Pattern(D3D11Texture staging, uint width, uint height, uint frame)
        {
            var mapped = new D3D11_MAPPED_SUBRESOURCE();
            CheckHr(((delegate* unmanaged[Stdcall]<void*, void*, uint, uint, uint, D3D11_MAPPED_SUBRESOURCE*, int>)Vtbl(_context)[14])(_context, staging.Pointer, 0, D3D11_MAP_WRITE, 0, &mapped), "ID3D11DeviceContext::Map");
            try
            {
                var basePtr = (byte*)mapped.pData;
                var rowPitch = mapped.RowPitch;
                for (uint y = 0; y < height; y++)
                {
                    var row = basePtr + y * rowPitch;
                    for (uint x = 0; x < width; x++)
                    {
                        ComputeExpectedNV12(x, y, frame, out var luma, out _, out _);
                        row[x] = luma;
                    }
                }
                var uvBase = basePtr + height * rowPitch;
                for (uint cy = 0; cy < height / 2; cy++)
                {
                    var row = uvBase + cy * rowPitch;
                    for (uint cx = 0; cx < width / 2; cx++)
                    {
                        ComputeExpectedNV12(cx * 2, cy * 2, frame, out _, out var u, out var v);
                        row[cx * 2] = u;
                        row[cx * 2 + 1] = v;
                    }
                }
            }
            finally
            {
                ((delegate* unmanaged[Stdcall]<void*, void*, uint, void>)Vtbl(_context)[15])(_context, staging.Pointer, 0);
            }
        }

        public void CopyResource(D3D11Texture destination, D3D11Texture source)
            => ((delegate* unmanaged[Stdcall]<void*, void*, void*, void>)Vtbl(_context)[47])(_context, destination.Pointer, source.Pointer);

        public void SignalFence(D3D11Fence fence, ulong value)
            => CheckHr(((delegate* unmanaged[Stdcall]<void*, void*, ulong, int>)Vtbl(_context4)[147])(_context4, fence.Pointer, value), "ID3D11DeviceContext4::Signal");

        public void Flush()
            => ((delegate* unmanaged[Stdcall]<void*, void>)Vtbl(_context)[111])(_context);

        public void Dispose()
        {
            ComRelease(ref _context4);
            ComRelease(ref _context);
            ComRelease(ref _device5);
            ComRelease(ref _device);
        }
    }

    private sealed class D3D11Texture(void* pointer) : IDisposable
    {
        private void* _pointer = pointer;

        public void* Pointer => _pointer;

        public nint CreateSharedHandle()
        {
            CheckHr(ComQueryInterface(_pointer, IID_IDXGIResource1, out var resource1), "QueryInterface(IDXGIResource1)");
            try
            {
                nint handle = 0;
                CheckHr(((delegate* unmanaged[Stdcall]<void*, void*, uint, char*, nint*, int>)Vtbl(resource1)[13])(resource1, null, DXGI_SHARED_RESOURCE_READ | DXGI_SHARED_RESOURCE_WRITE, null, &handle),
                    "IDXGIResource1::CreateSharedHandle");
                return handle;
            }
            finally
            {
                ComRelease(ref resource1);
            }
        }

        public D3D11KeyedMutex QueryKeyedMutex()
        {
            CheckHr(ComQueryInterface(_pointer, IID_IDXGIKeyedMutex, out var mutex), "QueryInterface(IDXGIKeyedMutex)");
            return new D3D11KeyedMutex(mutex);
        }

        public void Dispose() => ComRelease(ref _pointer);
    }

    private sealed class D3D11KeyedMutex(void* pointer) : IDisposable
    {
        private void* _pointer = pointer;

        public void AcquireSync(ulong key, uint timeoutMs)
        {
            var hr = ((delegate* unmanaged[Stdcall]<void*, ulong, uint, int>)Vtbl(_pointer)[8])(_pointer, key, timeoutMs);
            if (hr != 0) Assert.Fail($"IDXGIKeyedMutex::AcquireSync(key={key}, timeout={timeoutMs}) returned 0x{hr:X8} (expected S_OK).");
        }

        public void ReleaseSync(ulong key)
            => CheckHr(((delegate* unmanaged[Stdcall]<void*, ulong, int>)Vtbl(_pointer)[9])(_pointer, key), "IDXGIKeyedMutex::ReleaseSync");

        public void Dispose() => ComRelease(ref _pointer);
    }

    private sealed class D3D11Fence(void* pointer) : IDisposable
    {
        private void* _pointer = pointer;

        public void* Pointer => _pointer;

        public nint CreateSharedHandle()
        {
            nint handle = 0;
            CheckHr(((delegate* unmanaged[Stdcall]<void*, void*, uint, char*, nint*, int>)Vtbl(_pointer)[7])(_pointer, null, GENERIC_ALL, null, &handle), "ID3D11Fence::CreateSharedHandle");
            return handle;
        }

        public ulong GetCompletedValue()
            => ((delegate* unmanaged[Stdcall]<void*, ulong>)Vtbl(_pointer)[8])(_pointer);

        public void Dispose() => ComRelease(ref _pointer);
    }
}
