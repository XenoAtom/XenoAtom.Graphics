// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using XenoAtom.Allocators;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// How the memory of a resource is used, which decides its memory type.
/// </summary>
internal enum VkMemoryKind
{
    /// <summary>Used by the GPU only.</summary>
    Device,

    /// <summary>Written in order by the CPU and read many times by the GPU: device memory when all of it can be mapped (resizable BAR, unified memory).</summary>
    Dynamic,

    /// <summary>Written in order by the CPU and read once by a copy.</summary>
    Upload,

    /// <summary>Read and written by the CPU at random.</summary>
    Staging
}

/// <summary>
/// One <c>VkDeviceMemory</c>, shared by several resources (<see cref="Pool"/> is not null) or dedicated to one. It stays mapped when the CPU can access it.
/// </summary>
internal sealed unsafe class VkMemoryBlock : IMemoryChunkAllocator
{
    private bool _hasChunk;

    public VkMemoryBlock(ulong size, uint memoryTypeIndex, bool isCoherent, VkMemoryPool? pool)
    {
        Size = size;
        MemoryTypeIndex = memoryTypeIndex;
        IsCoherent = isCoherent;
        Pool = pool;
        Allocator = pool is null ? null : new TlsfAllocator(this, new TlsfAllocatorConfig { Alignment = pool.Alignment, PreAllocatedChunkCount = 1 });
    }

    // Set once, just after the creation
    public VkDeviceMemory Memory;
    public byte* MappedPointer;

    public readonly ulong Size;
    public readonly uint MemoryTypeIndex;
    public readonly bool IsCoherent;
    public readonly VkMemoryPool? Pool;
    public readonly TlsfAllocator? Allocator;

    // Protected by the lock of the pool
    public int UsedCount;

    // The allocator manages a single chunk, this block: a block can then be released as soon as it is empty.
    bool IMemoryChunkAllocator.TryAllocateChunk(MemorySize minSize, out MemoryChunk chunk)
    {
        if (_hasChunk || minSize.Value > Size)
        {
            chunk = default;
            return false;
        }

        _hasChunk = true;
        chunk = new MemoryChunk(new(0), 0, (uint)Size);
        return true;
    }

    void IMemoryChunkAllocator.FreeChunk(MemoryChunkId chunk)
    {
    }
}

/// <summary>
/// The blocks of one memory type, whose allocations have the same alignment. The start and the size of an allocation are multiples of the alignment.
/// </summary>
internal sealed class VkMemoryPool(uint memoryTypeIndex, uint alignment, ulong blockSize)
{
    public readonly Lock Lock = new();
    public readonly List<VkMemoryBlock> Blocks = new();
    public readonly uint MemoryTypeIndex = memoryTypeIndex;
    public readonly uint Alignment = alignment;

    // The size of a block once the pool has grown, a power of two
    public readonly ulong BlockSize = blockSize;
}

/// <summary>
/// The memory of a resource: a part of a <see cref="VkMemoryBlock"/>.
/// </summary>
internal readonly unsafe struct VkMemoryAllocation(VkMemoryBlock block, ulong offset, ulong size, TlsfAllocationToken token)
{
    public readonly VkMemoryBlock? Block = block;
    public readonly ulong Offset = offset;
    public readonly ulong Size = size;
    public readonly TlsfAllocationToken Token = token;

    /// <summary>
    /// The address of the memory for the CPU, or null when it is not accessible.
    /// </summary>
    public byte* MappedPointer => Block is null || Block.MappedPointer is null ? null : Block.MappedPointer + Offset;
}

/// <summary>
/// Allocates the memory of the buffers and images of a device. Every method can be called from any thread.
/// </summary>
/// <remarks>
/// The memory is taken from pools, one per memory type and alignment class, each with its own lock. A resource gets a <c>VkDeviceMemory</c> of its own when the
/// driver asks for it or when it is large. Under pressure (budget, allocation count, failure of the driver), the empty blocks of all the pools are released, then
/// smaller blocks, a dedicated allocation and the next memory type are tried.
/// </remarks>
internal sealed unsafe class VkMemoryAllocator : IDisposable
{
    private const ulong MaxBlockSize = 64 * 1024 * 1024;
    private const int AlignmentClassCount = 3;
    private const int PoolsPerType = AlignmentClassCount * 2;

    // Not usable without a feature or an extension that the library does not enable
    private const VkMemoryPropertyFlags ExcludedFlags = VK_MEMORY_PROPERTY_PROTECTED_BIT | VK_MEMORY_PROPERTY_LAZILY_ALLOCATED_BIT
                                                        | VK_MEMORY_PROPERTY_DEVICE_COHERENT_BIT_AMD | VK_MEMORY_PROPERTY_DEVICE_UNCACHED_BIT_AMD
                                                        | VK_MEMORY_PROPERTY_RDMA_CAPABLE_BIT_NV;

    // Above this size, the device memory that the CPU can access is not the 256 MB window of a GPU without resizable BAR
    private const ulong SmallBarHeapSize = 256 * 1024 * 1024;

    private readonly VkDevice _device;
    private readonly VkPhysicalDevice _physicalDevice;
    private readonly VkPhysicalDeviceMemoryProperties _properties;
    private readonly ulong _maxAllocationSize;
    private readonly ulong _bufferImageGranularity;
    private readonly ulong _nonCoherentAtomSize;
    private readonly bool _hasBudget;
    private readonly VkMemoryPool?[] _pools;
    private int _nativeAllocationCount;
    private int _allocationCount;
    private long _nativeSize;
    private long _usedSize;

    public VkMemoryAllocator(VkDevice device, GraphicsAdapter adapter, bool hasBudget)
    {
        _device = device;
        _physicalDevice = adapter.VkPhysicalDevice;
        _properties = adapter.MemoryProperties;
        _maxAllocationSize = adapter.MaxMemoryAllocationSize;
        _bufferImageGranularity = adapter.Limits.bufferImageGranularity;
        _nonCoherentAtomSize = adapter.Limits.nonCoherentAtomSize;
        _hasBudget = hasBudget;
        MaxNativeAllocationCount = (int)Math.Min(adapter.Limits.maxMemoryAllocationCount, int.MaxValue);
        _pools = new VkMemoryPool?[_properties.memoryTypeCount * PoolsPerType];
    }

    /// <summary>
    /// The limit of the count of <c>VkDeviceMemory</c>. Tests lower it.
    /// </summary>
    internal int MaxNativeAllocationCount { get; set; }

    public GraphicsMemoryStatistics GetStatistics() => new(
        Volatile.Read(ref _allocationCount),
        (ulong)Volatile.Read(ref _usedSize),
        Volatile.Read(ref _nativeAllocationCount),
        (ulong)Volatile.Read(ref _nativeSize));

    /// <summary>
    /// Allocates the memory of a buffer and binds it.
    /// </summary>
    public VkMemoryAllocation AllocateFor(vulkan.VkBuffer buffer, VkMemoryKind kind)
    {
        var dedicated = new VkMemoryDedicatedRequirements();
        var requirements = new VkMemoryRequirements2 { pNext = &dedicated };
        var info = new VkBufferMemoryRequirementsInfo2 { buffer = buffer };
        vkGetBufferMemoryRequirements2(_device, &info, &requirements);

        var dedicatedInfo = new VkMemoryDedicatedAllocateInfo { buffer = buffer };
        var allocation = Allocate(requirements.memoryRequirements, dedicated, dedicatedInfo, kind, isLinear: true);
        var result = vkBindBufferMemory(_device, buffer, allocation.Block!.Memory, allocation.Offset);
        if (result != VK_SUCCESS) Free(allocation);
        result.VkCheck("Unable to bind the memory of a buffer.");
        return allocation;
    }

    /// <summary>
    /// Allocates the memory of an image with an optimal tiling and binds it.
    /// </summary>
    public VkMemoryAllocation AllocateFor(VkImage image, VkMemoryKind kind)
    {
        var dedicated = new VkMemoryDedicatedRequirements();
        var requirements = new VkMemoryRequirements2 { pNext = &dedicated };
        var info = new VkImageMemoryRequirementsInfo2 { image = image };
        vkGetImageMemoryRequirements2(_device, &info, &requirements);

        var dedicatedInfo = new VkMemoryDedicatedAllocateInfo { image = image };
        var allocation = Allocate(requirements.memoryRequirements, dedicated, dedicatedInfo, kind, isLinear: false);
        var result = vkBindImageMemory(_device, image, allocation.Block!.Memory, allocation.Offset);
        if (result != VK_SUCCESS) Free(allocation);
        result.VkCheck("Unable to bind the memory of an image.");
        return allocation;
    }

    /// <summary>
    /// Allocates memory shared with the outside, for one image. It is not bound, and the CPU cannot access it. When it throws, the driver has not taken the imported handle.
    /// </summary>
    /// <param name="dedicatedImage">The image to which the memory is dedicated, or the default value when it was exported without being dedicated.</param>
    /// <param name="size">The size of the memory.</param>
    /// <param name="typeBits">The memory types that are possible, for the image and for the handle.</param>
    /// <param name="external">The structure that describes the import or the export.</param>
    public VkMemoryAllocation AllocateExternal(VkImage dedicatedImage, ulong size, uint typeBits, void* external)
    {
        var dedicatedInfo = new VkMemoryDedicatedAllocateInfo { pNext = external, image = dedicatedImage };
        var next = dedicatedImage == default ? external : &dedicatedInfo;
        for (; TryFindMemoryType(typeBits, VkMemoryKind.Device, out var typeIndex); typeBits &= ~(1u << (int)typeIndex))
        {
            if (TryAllocateBlock(typeIndex, size, next, ignoreBudget: true, isMapped: false, out var allocation)) return allocation;
        }
        throw new GraphicsException($"Unable to allocate {size} bytes of external memory: no memory type is good for both the image and the handle, or there is not enough memory.");
    }

    public void Free(in VkMemoryAllocation allocation)
    {
        var block = allocation.Block;
        if (block is null) return;

        Interlocked.Decrement(ref _allocationCount);
        Interlocked.Add(ref _usedSize, -(long)allocation.Size);

        var pool = block.Pool;
        if (pool is not null)
        {
            lock (pool.Lock)
            {
                block.Allocator!.Free(allocation.Token);
                block.UsedCount--;
                if (block.UsedCount > 0 || !HasOtherEmptyBlock(pool, block)) return;

                // One empty block is kept, so that a resource created and disposed in a loop does not go to the driver
                pool.Blocks.Remove(block);
            }
        }

        FreeBlock(block);
    }

    /// <summary>
    /// Makes the writes of the CPU visible to the GPU: needed only when the memory is not coherent.
    /// </summary>
    public void Flush(in VkMemoryAllocation allocation, ulong offset, ulong size)
    {
        if (allocation.Block!.IsCoherent) return;
        var range = GetMappedRange(allocation, offset, size);
        vkFlushMappedMemoryRanges(_device, 1, &range).VkCheck("Unable to flush mapped memory.");
    }

    /// <summary>
    /// Makes the writes of the GPU visible to the CPU: needed only when the memory is not coherent.
    /// </summary>
    public void Invalidate(in VkMemoryAllocation allocation, ulong offset, ulong size)
    {
        if (allocation.Block!.IsCoherent) return;
        var range = GetMappedRange(allocation, offset, size);
        vkInvalidateMappedMemoryRanges(_device, 1, &range).VkCheck("Unable to invalidate mapped memory.");
    }

    public void Dispose()
    {
        foreach (var pool in _pools)
        {
            if (pool is null) continue;
            foreach (var block in pool.Blocks)
            {
                FreeBlock(block);
            }
            pool.Blocks.Clear();
        }
    }

    // An allocation of the pools starts and ends on a multiple of 256 bytes, the maximum of nonCoherentAtomSize, so that a range never covers its neighbor.
    private VkMappedMemoryRange GetMappedRange(in VkMemoryAllocation allocation, ulong offset, ulong size)
    {
        var block = allocation.Block!;
        var start = AlignDown(allocation.Offset + offset, _nonCoherentAtomSize);
        var end = Math.Min(AlignUp(allocation.Offset + offset + size, _nonCoherentAtomSize), block.Size);
        return new VkMappedMemoryRange { memory = block.Memory, offset = start, size = end - start };
    }

    private VkMemoryAllocation Allocate(in VkMemoryRequirements requirements, in VkMemoryDedicatedRequirements dedicated, in VkMemoryDedicatedAllocateInfo dedicatedInfo, VkMemoryKind kind, bool isLinear)
    {
        if (requirements.size > _maxAllocationSize)
        {
            throw new GraphicsException($"A resource of {requirements.size} bytes is above the limit of the device ({_maxAllocationSize} bytes).");
        }

        // What the driver only prefers is ignored when the count of allocations gets close to the limit
        var isDedicated = dedicated.requiresDedicatedAllocation
                          || (dedicated.prefersDedicatedAllocation && Volatile.Read(ref _nativeAllocationCount) < MaxNativeAllocationCount / 4 * 3);

        for (var typeBits = requirements.memoryTypeBits; TryFindMemoryType(typeBits, kind, out var typeIndex); typeBits &= ~(1u << (int)typeIndex))
        {
            var pool = isDedicated ? null : GetPool(typeIndex, requirements.alignment, isLinear);
            var isPooled = pool is not null && requirements.size <= pool.BlockSize / 2;

            if (isPooled ? TryAllocateFromPool(pool!, requirements.size, out var allocation) : TryAllocateDedicated(typeIndex, requirements.size, dedicatedInfo, false, out allocation))
            {
                return allocation;
            }

            ReleaseEmptyBlocks();

            if ((isPooled && TryAllocateFromPool(pool!, requirements.size, out allocation)) || TryAllocateDedicated(typeIndex, requirements.size, dedicatedInfo, true, out allocation))
            {
                return allocation;
            }
        }

        throw new GraphicsException($"Unable to allocate {requirements.size} bytes of device memory ({kind}).");
    }

    private bool TryAllocateFromPool(VkMemoryPool pool, ulong size, out VkMemoryAllocation allocation)
    {
        lock (pool.Lock)
        {
            // The last blocks are the largest
            for (var i = pool.Blocks.Count - 1; i >= 0; i--)
            {
                if (TryAllocateFromBlock(pool.Blocks[i], size, out allocation)) return true;
            }

            // The blocks start small and double, so that an application with a few resources does not take much memory
            var largest = 0UL;
            foreach (var block in pool.Blocks)
            {
                largest = Math.Max(largest, block.Size);
            }
            var minimumSize = BitOperations.RoundUpToPowerOf2(AlignUp(size, pool.Alignment));
            var blockSize = pool.BlockSize;
            for (var i = 0; i < 3 && blockSize / 2 > largest && blockSize / 2 >= minimumSize * 2; i++)
            {
                blockSize /= 2;
            }

            for (; blockSize >= minimumSize; blockSize /= 2)
            {
                if (TryCreateBlock(pool.MemoryTypeIndex, blockSize, null, false, pool, out var block))
                {
                    pool.Blocks.Add(block);
                    return TryAllocateFromBlock(block, size, out allocation);
                }
            }
        }

        allocation = default;
        return false;
    }

    private bool TryAllocateFromBlock(VkMemoryBlock block, ulong size, out VkMemoryAllocation allocation)
    {
        if (size > block.Size || !block.Allocator!.TryAllocate((uint)size, out var tlsf))
        {
            allocation = default;
            return false;
        }

        block.UsedCount++;
        allocation = new VkMemoryAllocation(block, tlsf.Address.Value, tlsf.Size.Value, tlsf.Token);
        Interlocked.Increment(ref _allocationCount);
        Interlocked.Add(ref _usedSize, (long)allocation.Size);
        return true;
    }

    private bool TryAllocateDedicated(uint typeIndex, ulong size, VkMemoryDedicatedAllocateInfo dedicatedInfo, bool ignoreBudget, out VkMemoryAllocation allocation)
        => TryAllocateBlock(typeIndex, size, &dedicatedInfo, ignoreBudget, isMapped: true, out allocation);

    // Allocates a block for a single resource
    private bool TryAllocateBlock(uint typeIndex, ulong size, void* pNext, bool ignoreBudget, bool isMapped, out VkMemoryAllocation allocation)
    {
        if (!TryCreateBlock(typeIndex, size, pNext, ignoreBudget, null, out var block, isMapped))
        {
            allocation = default;
            return false;
        }

        allocation = new VkMemoryAllocation(block, 0, size, default);
        Interlocked.Increment(ref _allocationCount);
        Interlocked.Add(ref _usedSize, (long)size);
        return true;
    }

    private bool TryCreateBlock(uint typeIndex, ulong size, void* pNext, bool ignoreBudget, VkMemoryPool? pool, out VkMemoryBlock block, bool isMapped = true)
    {
        block = null!;
        if (size > _maxAllocationSize || size > GetHeapSize(typeIndex)) return false;
        if (!ignoreBudget && !IsInBudget(typeIndex, size)) return false;

        if (Interlocked.Increment(ref _nativeAllocationCount) > MaxNativeAllocationCount)
        {
            Interlocked.Decrement(ref _nativeAllocationCount);
            return false;
        }

        // Nothing can throw between the native allocation and the return: it may have taken the handle of the caller
        var flags = GetFlags(typeIndex);
        try
        {
            block = new VkMemoryBlock(size, typeIndex, (flags & VK_MEMORY_PROPERTY_HOST_COHERENT_BIT) != 0, pool);
        }
        catch
        {
            Interlocked.Decrement(ref _nativeAllocationCount);
            throw;
        }

        var info = new VkMemoryAllocateInfo { pNext = pNext, allocationSize = size, memoryTypeIndex = typeIndex };
        VkDeviceMemory memory;
        var result = vkAllocateMemory(_device, &info, null, &memory);
        if (result != VK_SUCCESS)
        {
            Interlocked.Decrement(ref _nativeAllocationCount);
            if (result is VK_ERROR_OUT_OF_DEVICE_MEMORY or VK_ERROR_OUT_OF_HOST_MEMORY) return false;
            result.VkCheck("Unable to allocate device memory.");
        }

        void* mappedPointer = null;
        if (isMapped && (flags & VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT) != 0)
        {
            result = vkMapMemory(_device, memory, 0, VK_WHOLE_SIZE, default, &mappedPointer);
            if (result != VK_SUCCESS)
            {
                vkFreeMemory(_device, memory, null);
                Interlocked.Decrement(ref _nativeAllocationCount);
                return false;
            }
        }

        Interlocked.Add(ref _nativeSize, (long)size);
        block.Memory = memory;
        block.MappedPointer = (byte*)mappedPointer;
        return true;
    }

    private void FreeBlock(VkMemoryBlock block)
    {
        // This unmaps the memory too
        vkFreeMemory(_device, block.Memory, null);
        Interlocked.Decrement(ref _nativeAllocationCount);
        Interlocked.Add(ref _nativeSize, -(long)block.Size);
    }

    // Called without the lock of any pool
    private void ReleaseEmptyBlocks()
    {
        foreach (var pool in _pools)
        {
            if (pool is null) continue;
            lock (pool.Lock)
            {
                for (var i = pool.Blocks.Count - 1; i >= 0; i--)
                {
                    var block = pool.Blocks[i];
                    if (block.UsedCount != 0) continue;
                    pool.Blocks.RemoveAt(i);
                    FreeBlock(block);
                }
            }
        }
    }

    private static bool HasOtherEmptyBlock(VkMemoryPool pool, VkMemoryBlock block)
    {
        foreach (var other in pool.Blocks)
        {
            if (other != block && other.UsedCount == 0) return true;
        }
        return false;
    }

    private bool IsInBudget(uint typeIndex, ulong size)
    {
        if (!_hasBudget) return true;
        var budget = new VkPhysicalDeviceMemoryBudgetPropertiesEXT();
        var properties = new VkPhysicalDeviceMemoryProperties2 { pNext = &budget };
        vkGetPhysicalDeviceMemoryProperties2(_physicalDevice, &properties);
        var heapIndex = (int)_properties.memoryTypes[(int)typeIndex].heapIndex;
        return (ulong)budget.heapUsage[heapIndex] + size <= (ulong)budget.heapBudget[heapIndex];
    }

    private VkMemoryPool? GetPool(uint typeIndex, ulong alignment, bool isLinear)
    {
        // 256 B, 4 KB, 64 KB: above, the resource gets its own memory
        var alignmentClass = alignment switch
        {
            <= 256 => 0,
            <= 4096 => 1,
            <= 65536 => 2,
            _ => -1
        };
        if (alignmentClass < 0) return null;

        var poolAlignment = 256u << (alignmentClass * 4);
        // Linear and optimal resources may not share a "page" of bufferImageGranularity bytes: the alignment ensures it, or they have separate pools
        var isSeparate = _bufferImageGranularity > poolAlignment && !isLinear;
        ref var pool = ref _pools[typeIndex * PoolsPerType + (uint)alignmentClass * 2 + (isSeparate ? 1u : 0u)];
        if (pool is null)
        {
            var blockSize = Math.Min(MaxBlockSize, 1UL << BitOperations.Log2(Math.Max(GetHeapSize(typeIndex) / 8, 1)));
            blockSize = Math.Min(blockSize, 1UL << BitOperations.Log2(_maxAllocationSize));
            Interlocked.CompareExchange(ref pool, new VkMemoryPool(typeIndex, poolAlignment, blockSize), null);
        }
        return pool;
    }

    private bool TryFindMemoryType(uint typeBits, VkMemoryKind kind, out uint typeIndex)
    {
        VkMemoryPropertyFlags required = 0, preferred, avoided;
        switch (kind)
        {
            case VkMemoryKind.Device:
                preferred = VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT;
                avoided = VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT;
                break;
            case VkMemoryKind.Dynamic:
                required = VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT;
                preferred = VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT | VK_MEMORY_PROPERTY_HOST_COHERENT_BIT;
                avoided = VK_MEMORY_PROPERTY_HOST_CACHED_BIT;
                break;
            case VkMemoryKind.Upload:
                required = VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT;
                preferred = VK_MEMORY_PROPERTY_HOST_COHERENT_BIT;
                avoided = VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT | VK_MEMORY_PROPERTY_HOST_CACHED_BIT;
                break;
            default:
                required = VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT;
                preferred = VK_MEMORY_PROPERTY_HOST_CACHED_BIT | VK_MEMORY_PROPERTY_HOST_COHERENT_BIT;
                avoided = VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT;
                break;
        }

        typeIndex = uint.MaxValue;
        var bestCost = int.MaxValue;
        for (var i = 0u; i < _properties.memoryTypeCount; i++)
        {
            var flags = GetFlags(i);
            if ((typeBits & (1u << (int)i)) == 0 || (flags & required) != required || (flags & ExcludedFlags) != 0) continue;

            // Missing what is preferred is worse than having what is avoided
            var cost = 4 * BitOperations.PopCount((uint)(preferred & ~flags)) + BitOperations.PopCount((uint)(avoided & flags));
            if (kind == VkMemoryKind.Dynamic && (flags & VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT) != 0
                && GetHeapSize(i) <= SmallBarHeapSize)
            {
                cost += 8;
            }

            if (cost < bestCost)
            {
                bestCost = cost;
                typeIndex = i;
            }
        }

        return typeIndex != uint.MaxValue;
    }

    private ulong GetHeapSize(uint typeIndex) => _properties.memoryHeaps[(int)_properties.memoryTypes[(int)typeIndex].heapIndex].size;

    private VkMemoryPropertyFlags GetFlags(uint typeIndex) => _properties.memoryTypes[(int)typeIndex].propertyFlags;

    private static ulong AlignUp(ulong value, ulong alignment) => (value + alignment - 1) & ~(alignment - 1);

    private static ulong AlignDown(ulong value, ulong alignment) => value & ~(alignment - 1);
}
