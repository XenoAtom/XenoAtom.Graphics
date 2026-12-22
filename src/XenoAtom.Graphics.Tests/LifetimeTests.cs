// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Utilities;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Tests what stays alive, and what is released when something fails.
/// </summary>
[TestClass]
public class LifetimeTests : GraphicsDeviceTestBase
{
    private const int ValueCount = 64;

    [TestMethod]
    public void MappedBuffer_StaysAliveUntilUnmap()
    {
        var before = GD.GetMemoryStatistics();
        var buffer = GD.CreateBuffer(new BufferDescription(1024, BufferUsage.Staging));
        var first = GD.Map<byte>(buffer, MapMode.Write);
        GD.Map(buffer, MapMode.Write);
        buffer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => GD.Map(buffer, MapMode.Read));

        // Another buffer cannot take the memory
        var other = GD.CreateBuffer(new BufferDescription(1024, BufferUsage.Staging));
        GD.UpdateBuffer(other, 0, new byte[1024]);
        for (var i = 0; i < first.Count; i++) first[i] = 0xff;
        var view = GD.Map<byte>(other, MapMode.Read);
        for (var i = 0; i < view.Count; i++) Assert.AreEqual(0, view[i]);
        GD.Unmap(other);
        other.Dispose();

        GD.Unmap(buffer);
        Assert.AreEqual(before.AllocationCount + 1, GD.GetMemoryStatistics().AllocationCount);
        GD.Unmap(buffer);
        Assert.AreEqual(before.AllocationCount, GD.GetMemoryStatistics().AllocationCount);
        Assert.Throws<GraphicsException>(() => GD.Unmap(buffer));
    }

    [TestMethod]
    public void MappedTexture_StaysAliveUntilUnmap()
    {
        var before = GD.GetMemoryStatistics().AllocationCount;
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 2, 1, PixelFormat.R32_UInt, TextureUsage.Staging));
        Assert.Throws<GraphicsException>(() => GD.Unmap(texture));
        GD.Map(texture, MapMode.Write, 0);
        GD.Map(texture, MapMode.Write, 1);
        texture.Dispose();
        GD.Unmap(texture, 0);
        Assert.AreEqual(before + 1, GD.GetMemoryStatistics().AllocationCount);
        GD.Unmap(texture, 1);
        Assert.AreEqual(before, GD.GetMemoryStatistics().AllocationCount);
    }

    [TestMethod]
    public void Unmap_OfAnotherSubresource_DoesNotEndTheMap()
    {
        var before = GD.GetMemoryStatistics().AllocationCount;
        var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 2, 2, PixelFormat.R32_UInt, TextureUsage.Staging));
        GD.Map(texture, MapMode.Write, 1);
        texture.Dispose();
        Assert.Throws<GraphicsException>(() => GD.Unmap(texture));
        Assert.Throws<GraphicsException>(() => GD.Unmap(texture, 3));
        Assert.Throws<GraphicsException>(() => GD.Unmap(texture, 4));
        Assert.AreEqual(before + 1, GD.GetMemoryStatistics().AllocationCount);
        GD.Unmap(texture, 1);
        Assert.AreEqual(before, GD.GetMemoryStatistics().AllocationCount);

        var buffer = GD.CreateBuffer(new BufferDescription(256, BufferUsage.Staging));
        GD.Map(buffer, MapMode.Write);
        Assert.Throws<GraphicsException>(() => GD.Unmap(buffer, 1));
        GD.Unmap(buffer);
    }

    [TestMethod]
    public void InvalidDescriptions_DoNotKeepTheirId()
    {
        var expected = GetNextId();
        var sampler = SamplerDescription.Point;
        sampler.AddressModeU = (SamplerAddressMode)100;
        Assert.Throws<Exception>(() => GD.CreateSampler(sampler));
        Assert.Throws<Exception>(() => GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Bad", (ResourceKind)100, ShaderStages.Vertex))));
        Assert.AreEqual(expected, GetNextId());

        int GetNextId()
        {
            using var buffer = GD.CreateBuffer(new BufferDescription(256, BufferUsage.VertexBuffer));
            return buffer.Id;
        }
    }

    [TestMethod]
    public void FailedWait_LetsTheDeviceBeDisposedAgain()
    {
        var device = GD.Adapter.CreateDevice();
        using (var semaphore = device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline))) device.Submit(new SubmitDescription { SignalSemaphores = [new(semaphore, 1)] });
        device.FailingCall = NativeCall.WaitDeviceIdle;
        Assert.Throws<GraphicsException>(device.Dispose);
        Assert.IsFalse(device.IsDisposed);

        // Nothing is released
        using (device.CreateBuffer(new BufferDescription(256, BufferUsage.VertexBuffer))) device.WaitForIdle();
        Parallel.For(0, 4, _ => device.Dispose());
        Assert.IsTrue(device.IsDisposed);
    }

    [TestMethod]
    public void DisposeCollector_DisposesWhatFollowsAFailure()
    {
        var collector = new DisposeCollector();
        var buffer = GD.CreateBuffer(new BufferDescription(256, BufferUsage.VertexBuffer));
        collector.Add(new FailingDisposable(), buffer);
        Assert.AreEqual(1, Assert.Throws<AggregateException>(collector.DisposeAll).InnerExceptions.Count);
        Assert.IsTrue(buffer.IsDisposed);
    }

    private sealed class FailingDisposable : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException("Test");
    }

    [TestMethod]
    public void Creation_WhileAnotherThreadDisposesTheDependency()
    {
        for (var i = 0; i < 200; i++)
        {
            var texture = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled | TextureUsage.RenderTarget));
            var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Tex", ResourceKind.TextureReadOnly, ShaderStages.Fragment)));
            using var start = new Barrier(3);
            Parallel.Invoke(
                () =>
                {
                    start.SignalAndWait();
                    texture.Dispose();
                    layout.Dispose();
                },
                () =>
                {
                    start.SignalAndWait();
                    Try(() => GD.CreateTextureView(texture));
                    Try(() => GD.CreateResourceSet(new ResourceSetDescription(layout, texture)));
                },
                () =>
                {
                    start.SignalAndWait();
                    Try(() => GD.CreateFramebuffer(new FramebufferDescription(null, texture)));
                });
        }

        static void Try(Func<GraphicsObject> create)
        {
            try
            {
                create().Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    [TestMethod]
    public void Resubmission_AfterAWait_WhileOtherThreadsRefresh()
    {
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.End();
        var isDone = false;
        var refreshes = Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
        {
            while (!Volatile.Read(ref isDone)) GD.Refresh();
        })).ToArray();
        try
        {
            // The recording is completed for the one who waited, even when another thread is releasing it
            for (var i = 0; i < 5000; i++) GD.Submit(cb).Wait();
        }
        finally
        {
            Volatile.Write(ref isDone, true);
            Task.WaitAll(refreshes);
        }
    }

    [TestMethod]
    public void LargeUpdates_WithoutSubmission_DoNotKeepTheirMemory()
    {
        const int size = 16 * 1024 * 1024;
        var buffer = GD.CreateBuffer(new BufferDescription(size, BufferUsage.VertexBuffer));
        var data = new byte[size];
        var before = GD.GetMemoryStatistics().UsedBytes;
        for (var i = 0; i < 10; i++)
        {
            // The last one submits all of them, and releases the ones before: they are completed, but only the driver knows it
            for (var j = 0; j < 4; j++) GD.UpdateBuffer(buffer, 0, data);
            Assert.AreEqual(vulkan.VkResult.VK_SUCCESS, vulkan.vkQueueWaitIdle(GD.VkQueue));
        }
        var used = GD.GetMemoryStatistics().UsedBytes - before;
        Assert.IsTrue(used <= 256UL * 1024 * 1024, $"{used >> 20} MB of 640 are still used");
    }

    [TestMethod]
    public void FailedBeginAndEnd_LetTheCommandBufferBeginAgain()
    {
        using var cb = GD.CreateCommandBuffer();
        GD.FailingCall = NativeCall.BeginCommandBuffer;
        Assert.Throws<GraphicsException>(() => cb.Begin());
        Assert.AreEqual(CommandBufferState.Ready, cb.State);

        cb.Begin();
        GD.FailingCall = NativeCall.EndCommandBuffer;
        Assert.Throws<GraphicsException>(() => cb.End());
        Assert.AreEqual(CommandBufferState.Ready, cb.State);
        Assert.AreEqual(0, cb.Handle);

        cb.Begin();
        cb.End();
        GD.Submit(cb).Wait();
    }

    [TestMethod]
    public void FailedReset_DestroysTheRecording()
    {
        var buffer = GD.CreateBuffer(new BufferDescription(256, BufferUsage.VertexBuffer));
        GD.WaitForIdle();
        var before = GD.GetMemoryStatistics().AllocationCount;
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetVertexBuffer(0, buffer);
        cb.End();
        GD.FailingCall = NativeCall.ResetCommandPool;
        cb.Reset();
        Assert.AreEqual(NativeCall.None, GD.FailingCall);
        Assert.AreEqual(CommandBufferState.Ready, cb.State);

        // The resources are released anyway
        buffer.Dispose();
        Assert.AreEqual(before - 1, GD.GetMemoryStatistics().AllocationCount);
        cb.Begin();
        cb.End();
        GD.Submit(cb).Wait();
    }

    [TestMethod]
    public void FailedBinding_KeepsThePreviousOne()
    {
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("CopySrc", ResourceKind.StructuredBufferReadOnly, ShaderStages.Compute),
            new ResourceLayoutElementDescription("CopyDst", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute)));
        var pipeline = GD.CreateComputePipeline(new ComputePipelineDescription(TestShaders.LoadCompute(GD, "FillBuffer"), layout));
        var (source, middle, unused) = (CreateStorage(42), CreateStorage(0), CreateStorage(0));
        var staging = GD.CreateBuffer(new BufferDescription(ValueCount * sizeof(uint), BufferUsage.Staging));

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetPipeline(pipeline);
        cb.SetComputeResources(0, source, middle);
        GD.FailingCall = NativeCall.AllocateDescriptorSet;
        Assert.Throws<GraphicsException>(() => cb.SetComputeResources(0, source, unused));
        cb.Dispatch(ValueCount, 1, 1);

        // Needs the barrier of the resources that the dispatch really wrote
        cb.CopyBuffer(middle, 0, staging, 0, ValueCount * sizeof(uint));
        cb.End();
        GD.Submit(cb).Wait();
        Assert.AreEqual(42u, GD.Map<uint>(staging, MapMode.Read)[ValueCount - 1]);
        GD.Unmap(staging);
    }

    private DeviceBuffer CreateStorage(uint value)
    {
        var buffer = GD.CreateBuffer(new BufferDescription(ValueCount * sizeof(uint), BufferUsage.StructuredBufferReadWrite));
        GD.UpdateBuffer(buffer, 0, Enumerable.Repeat(value, ValueCount).ToArray());
        return buffer;
    }

    [TestMethod]
    public void FailedUpdates_StopTheDevice()
    {
        using var device = GD.Adapter.CreateDevice();
        device.WaitForIdle();
        var texture = device.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
        var buffer = device.CreateBuffer(new BufferDescription(256, BufferUsage.VertexBuffer));
        using var cb = device.CreateCommandBuffer();
        cb.Begin();
        cb.End();

        // The texture will never have its layout
        device.FailingCall = NativeCall.EndCommandBuffer;
        Assert.Throws<GraphicsException>(() => device.Submit(cb));
        Assert.IsNotNull(Assert.Throws<GraphicsException>(() => device.Submit(cb)).InnerException);
        Assert.Throws<GraphicsException>(() => device.UpdateBuffer(buffer, 0, 1u));
        texture.Dispose();
        buffer.Dispose();
    }

    [TestMethod]
    public void ExceptionOfTheCallback_ReleasesTheResource()
    {
        var created = new List<GraphicsObject>();
        var isFailing = false;
        using var device = GD.Adapter.CreateDevice(new GraphicsDeviceOptions
        {
            OnResourceCreated = resource =>
            {
                created.Add(resource);
                if (isFailing) throw new InvalidOperationException("Test");
            }
        });
        var before = device.GetMemoryStatistics().AllocationCount;
        isFailing = true;
        Assert.Throws<InvalidOperationException>(() => device.CreateBuffer(new BufferDescription(256, BufferUsage.VertexBuffer)));
        Assert.AreEqual(before, device.GetMemoryStatistics().AllocationCount);
        Assert.IsTrue(created[^1].IsDisposed);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void FailedCreationOfADevice_WaitsAndReleasesEverything(int failingSampler)
    {
        // The validation layers report what is still alive when the instance is destroyed
        var log = new StringBuilder();
        var manager = GraphicsManager.Create(new GraphicsManagerOptions(true)
        {
            DebugLog = (level, kind, message) =>
            {
                if (level == DebugLogLevel.Warning && message.Contains("in ICD")) return;
                lock (log) log.AppendLine(message);
            }
        });
        var count = 0;
        Assert.Throws<InvalidOperationException>(() => manager.GetBestAdapter().CreateDevice(new GraphicsDeviceOptions
        {
            OnResourceCreated = resource =>
            {
                if (resource is not Sampler sampler || ++count != failingSampler) return;

                // The device can already be used: its GPU has work when the constructor fails
                var device = sampler.Device;
                using var source = device.CreateBuffer(new BufferDescription(64 << 20, BufferUsage.VertexBuffer));
                using var destination = device.CreateBuffer(new BufferDescription(64 << 20, BufferUsage.VertexBuffer));
                using var cb = device.CreateCommandBuffer();
                cb.Begin();
                cb.CopyBuffer(source, 0, destination, 0, source.SizeInBytes);
                cb.End();
                device.Submit(cb);
                throw new InvalidOperationException("Test");
            }
        }));
        Assert.Throws<GraphicsException>(() => manager.GetBestAdapter().CreateDevice(new GraphicsDeviceOptions { RequiredExtensions = ["VK_NOT_an_extension"] }));

        manager.Dispose();
        Assert.IsFalse(manager.TryAddReference(), "The devices have released the manager");
        Assert.AreEqual(string.Empty, log.ToString());
    }

    [TestMethod]
    public void Disposal_WaitsForTheCommandsOfOtherCode()
    {
        // The library has submitted nothing, but other code can have used the queue
        var device = GD.Adapter.CreateDevice();
        device.FailingCall = NativeCall.WaitDeviceIdle;
        try
        {
            Assert.Throws<GraphicsException>(device.Dispose);
        }
        finally
        {
            device.Dispose();
        }
    }

    [TestMethod]
    public void DisposedDevice_IsNotUsed()
    {
        var device = GD.Adapter.CreateDevice();
        var staging = device.CreateBuffer(new BufferDescription(256, BufferUsage.Staging));
        var token = device.Submit(new SubmitDescription { SignalSemaphores = [CreateSignal(out var semaphore)] });
        semaphore.Dispose();
        var info = device.VulkanInfo;
        var cb = device.CreateCommandBuffer();
        cb.Dispose();
        staging.Dispose();
        device.Dispose();

        Assert.IsTrue(token.IsCompleted);
        Assert.IsTrue(token.Wait(TimeSpan.Zero));
        token.Wait();

        AssertDisposed(device.Refresh);
        AssertDisposed(device.WaitForIdle);
        AssertDisposed(() => device.Flush());
        AssertDisposed(() => device.CreateBuffer(new BufferDescription(256, BufferUsage.Staging)));
        AssertDisposed(() => device.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_UNorm, TextureUsage.Sampled)));
        AssertDisposed(() => device.CreateSampler(SamplerDescription.Point));
        AssertDisposed(() => device.CreateResourceLayout(new ResourceLayoutDescription()));
        AssertDisposed(() => device.CreateCommandBuffer());
        AssertDisposed(() => device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline)));
        AssertDisposed(() => device.CreateTimestampQueryPool(1));
        AssertDisposed(() => device.Map(staging, MapMode.Read));
        AssertDisposed(() => device.Unmap(staging));
        AssertDisposed(() => device.UpdateBuffer(staging, 0, 1u));
        AssertDisposed(() => device.GetMemoryStatistics());
        AssertDisposed(() => device.GetPixelFormatSupport(PixelFormat.R8_UNorm, TextureKind.Texture2D, TextureUsage.Sampled));
        AssertDisposed(() => device.GetSampleCountLimit(PixelFormat.R8_UNorm, false));
        AssertDisposed(() => _ = info.Device);
        AssertDisposed(() => _ = info.GraphicsQueue);
        AssertDisposed(() => _ = info.GetDeviceProcAddr);
        AssertDisposed(() => _ = info.ApiVersion);

        static void AssertDisposed(Action action) => Assert.Throws<ObjectDisposedException>(action);

        SemaphoreOperation CreateSignal(out GraphicsSemaphore signal) => new(signal = device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline)), 1);
    }
}
