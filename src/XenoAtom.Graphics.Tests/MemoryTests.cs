using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;

namespace XenoAtom.Graphics.Tests;

[TestClass]
public class MemoryTests : GraphicsDeviceTestBase
{
    private static readonly BufferDescription SmallBuffer = new(1000, BufferUsage.VertexBuffer);

    private VkMemoryAllocator Allocator => GD.MemoryAllocator;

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
    public void MixedAlignments_ShareABlock()
    {
        var before = GD.GetMemoryStatistics();
        using var small = Allocate(1000, 16);
        using var large = Allocate(100_000, 65536);
        using var medium = Allocate(5000, 4096);
        using var huge = Allocate(300, 1024 * 1024);
        using var last = Allocate(1, 1);

        var allocations = new[] { small, large, medium, huge, last };
        foreach (var allocation in allocations)
        {
            Assert.AreSame(small.Memory.Block, allocation.Memory.Block);
            Assert.IsTrue(allocation.Memory.Offset % allocation.Alignment == 0, allocation.ToString());
        }
        // The size does not follow the alignment
        Assert.AreEqual(100_096UL, large.Memory.Size);
        Assert.AreEqual(1024UL + 100_096 + 5120 + 512 + 256, GD.GetMemoryStatistics().UsedBytes - before.UsedBytes);
        AssertNoOverlap(allocations, 1);
    }

    [TestMethod]
    public void AlignmentAboveTheOnesOfThePools_HasItsOwnMemory()
    {
        var before = GD.GetMemoryStatistics();
        using (var allocation = Allocate(1000, 1UL << 33))
        {
            Assert.IsNull(allocation.Memory.Block!.Pool);
            Assert.AreEqual(0UL, allocation.Memory.Offset);
            Assert.AreEqual(before.NativeAllocationCount + 1, GD.GetMemoryStatistics().NativeAllocationCount);
        }
        Assert.AreEqual(before, GD.GetMemoryStatistics());
    }

    [TestMethod]
    [DataRow(1UL)]
    [DataRow(1024UL)]
    [DataRow(65536UL)]
    [DataRow(131072UL)]
    public void LinearAndOptimalResources_NeverShareAPage(ulong granularity)
    {
        Allocator.BufferImageGranularity = granularity;
        var before = GD.GetMemoryStatistics();
        var random = new Random(1);
        var live = new List<Allocation>();
        var hasMixedBlock = false;
        for (var i = 0; i < 3000; i++)
        {
            // The live allocations grow and shrink, so that the holes of a kind are used by the other one
            if (live.Count > 0 && random.Next(100) < (i / 500 % 2 == 0 ? 30 : 60))
            {
                var index = random.Next(live.Count);
                live[index].Dispose();
                live.RemoveAt(index);
            }
            else
            {
                live.Add(Allocate((ulong)random.Next(1, random.Next(4) == 0 ? 300_000 : 5000), 1UL << random.Next(18), isLinear: random.Next(2) == 0));
            }

            if (i % 100 != 99) continue;
            AssertNoOverlap(live, granularity);
            hasMixedBlock |= live.GroupBy(allocation => allocation.Memory.Block).Any(block => block.Select(allocation => allocation.IsLinear).Distinct().Count() == 2);
        }
        Assert.IsTrue(hasMixedBlock, "The two kinds were never neighbors");

        foreach (var allocation in live) allocation.Dispose();
        var after = GD.GetMemoryStatistics();
        Assert.AreEqual(before.AllocationCount, after.AllocationCount);
        Assert.AreEqual(before.UsedBytes, after.UsedBytes);
        Assert.IsTrue(after.NativeAllocationCount <= before.NativeAllocationCount + 1, after.ToString());
    }

    [TestMethod]
    public void TexturesAndBuffers_WorkWithALargeGranularity()
    {
        // The one of the device is never lowered, as the resources are bound
        var granularity = Math.Max(Allocator.BufferImageGranularity, 65536UL);
        Allocator.BufferImageGranularity = granularity;
        var texture = TextureDescription.Texture2D(16, 16, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled);
        var allocations = new List<Allocation>();
        for (var i = 0; i < 20; i++)
        {
            allocations.Add(new Allocation(Allocator, GD.CreateBuffer(SmallBuffer).Memory, 1, true));
            allocations.Add(new Allocation(Allocator, GD.CreateTexture(texture).Memory, 1, false));
        }
        AssertNoOverlap(allocations, granularity);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EmptyBlock_IsUsedAgain_AndTheLargestOneIsKept(bool isLargestEmptiedFirst)
    {
        var before = GD.GetMemoryStatistics();
        var allocations = new List<Allocation>();
        while (GD.GetMemoryStatistics().NativeAllocationCount < before.NativeAllocationCount + 3) allocations.Add(Allocate(1024 * 1024, 256));
        // The blocks grow
        var largest = allocations.MaxBy(allocation => allocation.Memory.Block!.Size)!.Memory.Block;
        Assert.AreSame(largest, allocations[^1].Memory.Block);
        if (isLargestEmptiedFirst) allocations.Reverse();
        foreach (var allocation in allocations) allocation.Dispose();

        var after = GD.GetMemoryStatistics();
        Assert.IsTrue(after.NativeAllocationCount <= before.NativeAllocationCount + 1, after.ToString());
        using var last = Allocate(1024 * 1024, 65536);
        Assert.AreEqual(after.NativeAllocationCount, GD.GetMemoryStatistics().NativeAllocationCount);
        Assert.AreSame(largest, last.Memory.Block);
    }

    [TestMethod]
    public void Allocate_AllocatesNothingOnTheManagedHeap()
    {
        for (var i = 0; i < 100; i++) AllocateAndFree();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++) AllocateAndFree();
        Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - before);

        void AllocateAndFree()
        {
            var linear = Allocator.Allocate(Requirements(1000, 16), default, new vulkan.VkMemoryDedicatedAllocateInfo(), VkMemoryKind.Device, isLinear: true);
            var optimal = Allocator.Allocate(Requirements(5000, 65536), default, new vulkan.VkMemoryDedicatedAllocateInfo(), VkMemoryKind.Device, isLinear: false);
            Allocator.Free(linear);
            Allocator.Free(optimal);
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

    // Any memory type is possible, so that all the resources get the same one
    private static vulkan.VkMemoryRequirements Requirements(ulong size, ulong alignment) => new() { size = size, alignment = alignment, memoryTypeBits = uint.MaxValue };

    private Allocation Allocate(ulong size, ulong alignment, bool isLinear = true)
        => new(Allocator, Allocator.Allocate(Requirements(size, alignment), default, new vulkan.VkMemoryDedicatedAllocateInfo(), VkMemoryKind.Device, isLinear), alignment, isLinear);

    private static void AssertNoOverlap(IEnumerable<Allocation> allocations, ulong granularity)
    {
        foreach (var block in allocations.GroupBy(allocation => allocation.Memory.Block))
        {
            Allocation? previous = null;
            foreach (var allocation in block.OrderBy(allocation => allocation.Memory.Offset))
            {
                Assert.IsTrue(allocation.Memory.Offset % allocation.Alignment == 0, allocation.ToString());
                Assert.IsTrue(allocation.Memory.Offset + allocation.Memory.Size <= block.Key!.Size, allocation.ToString());
                if (block.Key.Pool is not null)
                {
                    // Whole atoms for the flushes, and whole pages for the optimal resources
                    var unit = Math.Max(VkMemoryPool.MinimumAlignment, allocation.IsLinear ? 1 : granularity);
                    Assert.IsTrue(allocation.Memory.Offset % unit == 0 && allocation.Memory.Size % unit == 0, allocation.ToString());
                }
                if (previous is not null)
                {
                    var end = previous.Memory.Offset + previous.Memory.Size;
                    Assert.IsTrue(end <= allocation.Memory.Offset, $"{previous} overlaps {allocation}");
                    var sharesPage = (end - 1) / granularity == allocation.Memory.Offset / granularity;
                    Assert.IsTrue(previous.IsLinear == allocation.IsLinear || !sharesPage, $"{previous} shares a page with {allocation}");
                }
                previous = allocation;
            }
        }
    }

    private sealed class Allocation(VkMemoryAllocator allocator, VkMemoryAllocation memory, ulong alignment, bool isLinear) : IDisposable
    {
        public VkMemoryAllocation Memory => memory;

        public ulong Alignment => alignment;

        public bool IsLinear => isLinear;

        public void Dispose() => allocator.Free(memory);

        public override string ToString() => $"{(isLinear ? "linear" : "optimal")} {memory.Offset}..{memory.Offset + memory.Size} (alignment {alignment})";
    }
}
