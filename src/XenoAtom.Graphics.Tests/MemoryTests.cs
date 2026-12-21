using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Vk;

namespace XenoAtom.Graphics.Tests;

[TestClass]
public class MemoryTests : GraphicsDeviceTestBase
{
    private static readonly BufferDescription SmallBuffer = new(1000, BufferUsage.VertexBuffer);

    private VkMemoryAllocator Allocator => ((VkGraphicsDevice)GD).MemoryAllocator;

    [TestMethod]
    public void Dispose_ReturnsMemoryOfBuffersAndTextures()
    {
        var before = GD.GetMemoryStatistics();
        var buffer = GD.CreateBuffer(SmallBuffer);
        var texture = GD.CreateTexture(TextureDescription.Texture2D(64, 64, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));

        var during = GD.GetMemoryStatistics();
        Assert.AreEqual(before.AllocationCount + 2, during.AllocationCount);
        Assert.IsTrue(during.UsedBytes >= before.UsedBytes + 1000 + 64 * 64 * 4);

        GD.WaitForIdle();
        buffer.Dispose();
        texture.Dispose();
        var after = GD.GetMemoryStatistics();
        Assert.AreEqual(before.AllocationCount, after.AllocationCount);
        Assert.AreEqual(before.UsedBytes, after.UsedBytes);
    }

    [TestMethod]
    public void ManyBuffers_ShareNativeAllocations_AndEmptyBlocksAreReleased()
    {
        var before = GD.GetMemoryStatistics();
        var buffers = new List<DeviceBuffer>();
        for (var i = 0; i < 300; i++)
        {
            buffers.Add(GD.CreateBuffer(new BufferDescription(512 * 1024, BufferUsage.VertexBuffer)));
        }

        var during = GD.GetMemoryStatistics();
        Assert.IsTrue(during.NativeAllocationCount - before.NativeAllocationCount <= 8, during.ToString());

        foreach (var buffer in buffers) buffer.Dispose();
        var after = GD.GetMemoryStatistics();
        Assert.AreEqual(before.UsedBytes, after.UsedBytes);
        // One empty block can stay in the pool
        Assert.IsTrue(after.NativeAllocationCount <= before.NativeAllocationCount + 1, after.ToString());
    }

    [TestMethod]
    public void LargeBuffer_HasItsOwnMemory_ReleasedWithIt()
    {
        var before = GD.GetMemoryStatistics();
        const uint size = 48 * 1024 * 1024;
        using (GD.CreateBuffer(new BufferDescription(size, BufferUsage.VertexBuffer)))
        using (GD.CreateBuffer(new BufferDescription(size, BufferUsage.VertexBuffer)))
        {
            Assert.AreEqual(before.NativeAllocationCount + 2, GD.GetMemoryStatistics().NativeAllocationCount);
        }
        Assert.AreEqual(before, GD.GetMemoryStatistics());
    }

    [TestMethod]
    public void AllocationCountLimit_ReleasesEmptyBlocksThenThrows()
    {
        // An empty block stays in the pool of the vertex buffers
        GD.CreateBuffer(SmallBuffer).Dispose();
        var count = GD.GetMemoryStatistics().NativeAllocationCount;
        Assert.IsTrue(count > 0);

        var limit = Allocator.MaxNativeAllocationCount;
        Allocator.MaxNativeAllocationCount = count;
        try
        {
            // The first one takes the place of the empty block, the second one has no place left
            var large = new BufferDescription(48 * 1024 * 1024, BufferUsage.VertexBuffer);
            using (GD.CreateBuffer(large))
            {
                Assert.IsTrue(GD.GetMemoryStatistics().NativeAllocationCount <= count);
                var used = GD.GetMemoryStatistics();
                Assert.Throws<GraphicsException>(() =>
                {
                    for (var i = 0; i <= count; i++) GD.CreateBuffer(large);
                });
                Assert.IsTrue(GD.GetMemoryStatistics().NativeAllocationCount <= count);
                Assert.IsTrue(used.AllocationCount <= GD.GetMemoryStatistics().AllocationCount);
            }
        }
        finally
        {
            Allocator.MaxNativeAllocationCount = limit;
        }
    }

    [TestMethod]
    public void CreateAndDispose_FromSeveralThreads_KeepsDataSeparate()
    {
        var before = GD.GetMemoryStatistics();
        Parallel.For(0, 8, thread =>
        {
            var random = new Random(thread);
            var live = new Queue<(DeviceBuffer Buffer, byte Value)>();
            for (var i = 0; i < 500; i++)
            {
                var buffer = GD.CreateBuffer(new BufferDescription((uint)random.Next(1, 20_000), BufferUsage.Staging));
                var value = (byte)random.Next();
                var map = GD.Map<byte>(buffer, MapMode.Write);
                for (var j = 0; j < map.Count; j++) map[j] = value;
                GD.Unmap(buffer);
                live.Enqueue((buffer, value));
                if (live.Count > 20) Check(live.Dequeue());
            }
            while (live.Count > 0) Check(live.Dequeue());
        });
        Assert.AreEqual(before.UsedBytes, GD.GetMemoryStatistics().UsedBytes);

        void Check((DeviceBuffer Buffer, byte Value) item)
        {
            var map = GD.Map<byte>(item.Buffer, MapMode.Read);
            for (var j = 0; j < map.Count; j++)
            {
                if (map[j] != item.Value) throw new InvalidOperationException("The memory of two buffers overlaps.");
            }
            GD.Unmap(item.Buffer);
            item.Buffer.Dispose();
        }
    }
}
