// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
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
internal sealed unsafe class VkMemoryBlock(ulong size, uint memoryTypeIndex, bool isCoherent, VkMemoryPool? pool)
{
    // Set once, just after the creation
    public VkDeviceMemory Memory;
    public byte* MappedPointer;

    public readonly ulong Size = size;
    public readonly uint MemoryTypeIndex = memoryTypeIndex;
    public readonly bool IsCoherent = isCoherent;
    public readonly VkMemoryPool? Pool = pool;

    // Used by the pool, with its lock
    public int Index;
    public int UsedCount;
}

/// <summary>
/// The blocks of one memory type. The start and the size of an allocation are multiples of <see cref="MinimumAlignment"/>. Every method can be called from any thread.
/// </summary>
/// <remarks>
/// A block is a chunk of the allocator as long as it has a resource. One empty block is kept aside, so that a resource created and disposed in a loop does not go to the driver.
/// </remarks>
internal sealed class VkMemoryPool : IMemoryChunkAllocator
{
    /// <summary>
    /// The maximum of <c>nonCoherentAtomSize</c>: when a range of an allocation is flushed, it never covers its neighbor.
    /// </summary>
    public const uint MinimumAlignment = 256;

    private readonly Lock _lock = new();
    private readonly VkMemoryAllocator _owner;
    private readonly uint _memoryTypeIndex;
    private readonly TlsfAllocator _allocator;
    private readonly List<VkMemoryBlock?> _blocks = new(); // The index is the identifier of the chunk
    private VkMemoryBlock? _emptyBlock;

    public VkMemoryPool(VkMemoryAllocator owner, uint memoryTypeIndex, ulong blockSize)
    {
        _owner = owner;
        _memoryTypeIndex = memoryTypeIndex;
        BlockSize = blockSize;
        _allocator = new TlsfAllocator(this, MinimumAlignment);
    }

    /// <summary>
    /// The size of a block once the pool has grown, a power of two. A size or an alignment above the half of it is not for a pool.
    /// </summary>
    public ulong BlockSize { get; }

    public bool TryAllocate(ulong size, ulong alignment, out VkMemoryAllocation allocation)
    {
        Debug.Assert(size <= BlockSize / 2 && alignment <= BlockSize / 2);
        lock (_lock)
        {
            if (!_allocator.TryAllocate((uint)size, (uint)alignment, out var tlsf))
            {
                allocation = default;
                return false;
            }

            var block = _blocks[(int)tlsf.ChunkId.Value]!;
            block.UsedCount++;
            allocation = new VkMemoryAllocation(block, tlsf.Address.Value, tlsf.Size.Value, tlsf.Token);
            return true;
        }
    }

    /// <summary>
    /// Frees an allocation.
    /// </summary>
    /// <returns>A block that the pool does not need anymore and that the caller must free, or null.</returns>
    public VkMemoryBlock? Free(in VkMemoryAllocation allocation)
    {
        var block = allocation.Block;
        lock (_lock)
        {
            _allocator.Free(allocation.Token);
            if (--block!.UsedCount > 0) return null;

            // It is the only empty chunk, as the others left the allocator in the same way. The larger of the two empty blocks is kept.
            _allocator.ReleaseEmptyChunks();
            if (_emptyBlock is null || _emptyBlock.Size < block.Size) (_emptyBlock, block) = (block, _emptyBlock);
            return Remove(block);
        }
    }

    /// <summary>
    /// Takes the empty block out of the pool.
    /// </summary>
    /// <returns>The block, that the caller must free, or null.</returns>
    public VkMemoryBlock? TakeEmptyBlock()
    {
        lock (_lock)
        {
            var block = _emptyBlock;
            _emptyBlock = null;
            return Remove(block);
        }
    }

    /// <summary>
    /// Takes all the blocks out of the pool, which is not used anymore.
    /// </summary>
    /// <returns>The blocks, that the caller must free.</returns>
    public IEnumerable<VkMemoryBlock> TakeBlocks()
    {
        foreach (var block in _blocks)
        {
            if (block is not null) yield return block;
        }
        _blocks.Clear();
    }

    private VkMemoryBlock? Remove(VkMemoryBlock? block)
    {
        if (block is not null) _blocks[block.Index] = null;
        return block;
    }

    // Called by TryAllocate, with the lock. The addresses of the allocator are offsets in the blocks: they all start at 0, which has any alignment.
    bool IMemoryChunkAllocator.TryAllocateChunk(MemorySize minSize, out MemoryChunk chunk)
    {
        var block = _emptyBlock;
        if (block is not null && block.Size >= minSize.Value)
        {
            _emptyBlock = null;
        }
        else if (!TryCreateBlock(minSize.Value, out block))
        {
            chunk = default;
            return false;
        }

        chunk = new MemoryChunk((ulong)block.Index, 0, (uint)block.Size);
        return true;
    }

    // The blocks are released by Free
    void IMemoryChunkAllocator.FreeChunk(MemoryChunkId chunkId)
    {
    }

    private bool TryCreateBlock(uint minimumSize, [NotNullWhen(true)] out VkMemoryBlock? block)
    {
        // The place of the block comes first, so that nothing can fail once the memory is allocated
        var index = _blocks.IndexOf(null);
        if (index < 0)
        {
            index = _blocks.Count;
            _blocks.Add(null);
        }

        // The blocks start small and double, so that an application with a few resources does not take much memory
        var largest = 0UL;
        foreach (var other in _blocks)
        {
            if (other is not null) largest = Math.Max(largest, other.Size);
        }
        minimumSize = BitOperations.RoundUpToPowerOf2(minimumSize);
        var blockSize = BlockSize;
        for (var i = 0; i < 3 && blockSize / 2 > largest && blockSize / 2 >= minimumSize * 2UL; i++)
        {
            blockSize /= 2;
        }

        for (; blockSize >= minimumSize; blockSize /= 2)
        {
            if (_owner.TryCreateBlock(_memoryTypeIndex, blockSize, this, out block))
            {
                block.Index = index;
                _blocks[index] = block;
                return true;
            }
        }

        block = null;
        return false;
    }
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
/// The memory is taken from pools, one per memory type, each with its own lock. A resource gets a <c>VkDeviceMemory</c> of its own when the
/// driver asks for it or when it is large. Under pressure (budget, allocation count, failure of the driver), the empty blocks of all the pools are released, then
/// smaller blocks, a dedicated allocation and the next memory type are tried.
/// </remarks>
internal sealed unsafe class VkMemoryAllocator : IDisposable
{
    private const ulong MaxBlockSize = 64 * 1024 * 1024;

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
        BufferImageGranularity = adapter.Limits.bufferImageGranularity;
        _nonCoherentAtomSize = adapter.Limits.nonCoherentAtomSize;
        _hasBudget = hasBudget;
        MaxNativeAllocationCount = (int)Math.Min(adapter.Limits.maxMemoryAllocationCount, int.MaxValue);
        _pools = new VkMemoryPool?[_properties.memoryTypeCount];
    }

    /// <summary>
    /// The limit of the count of <c>VkDeviceMemory</c>. Tests lower it.
    /// </summary>
    internal int MaxNativeAllocationCount { get; set; }

    /// <summary>
    /// The size of the "pages" that linear and optimal resources may not share, a power of two. Tests raise it.
    /// </summary>
    internal ulong BufferImageGranularity { get; set; }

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

        var released = block.Pool is { } pool ? pool.Free(allocation) : block;
        if (released is not null) FreeBlock(released);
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
            foreach (var block in pool.TakeBlocks())
            {
                FreeBlock(block);
            }
        }
    }

    // The range never covers the neighbor of an allocation: see VkMemoryPool.MinimumAlignment
    private VkMappedMemoryRange GetMappedRange(in VkMemoryAllocation allocation, ulong offset, ulong size)
    {
        var block = allocation.Block!;
        var start = AlignDown(allocation.Offset + offset, _nonCoherentAtomSize);
        var end = Math.Min(Util.AlignUp(allocation.Offset + offset + size, _nonCoherentAtomSize), block.Size);
        return new VkMappedMemoryRange { memory = block.Memory, offset = start, size = end - start };
    }

    /// <summary>
    /// Allocates memory that is not bound to a resource. <see cref="Free"/> releases it.
    /// </summary>
    /// <param name="requirements">What the driver needs for the resource.</param>
    /// <param name="dedicated">If the driver needs or prefers memory of its own for the resource.</param>
    /// <param name="dedicatedInfo">The resource, in case it gets memory of its own.</param>
    /// <param name="kind">How the memory is used.</param>
    /// <param name="isLinear">True for a buffer, false for an image with an optimal tiling.</param>
    internal VkMemoryAllocation Allocate(in VkMemoryRequirements requirements, in VkMemoryDedicatedRequirements dedicated, in VkMemoryDedicatedAllocateInfo dedicatedInfo, VkMemoryKind kind, bool isLinear)
    {
        if (requirements.size > _maxAllocationSize)
        {
            throw new GraphicsException($"A resource of {requirements.size} bytes is above the limit of the device ({_maxAllocationSize} bytes).");
        }

        // What the driver only prefers is ignored when the count of allocations gets close to the limit
        var isDedicated = dedicated.requiresDedicatedAllocation
                          || (dedicated.prefersDedicatedAllocation && Volatile.Read(ref _nativeAllocationCount) < MaxNativeAllocationCount / 4 * 3);

        // Linear and optimal resources may not share a page of BufferImageGranularity bytes. In a pool, an optimal resource takes whole pages: its start and its end
        // are on their limits, so its neighbors can be of any kind. With pages up to MinimumAlignment (many devices have 1 byte), this changes nothing. With larger
        // ones, an image takes at most one page more than its size: this is only significant for many small images on a device with pages of 64 KB or more.
        var poolSize = requirements.size;
        var poolAlignment = requirements.alignment;
        if (!isLinear)
        {
            poolSize = Util.AlignUp(poolSize, BufferImageGranularity);
            poolAlignment = Math.Max(poolAlignment, BufferImageGranularity);
        }

        for (var typeBits = requirements.memoryTypeBits; TryFindMemoryType(typeBits, kind, out var typeIndex); typeBits &= ~(1u << (int)typeIndex))
        {
            var pool = isDedicated ? null : GetPool(typeIndex);
            if (pool is not null && Math.Max(poolSize, poolAlignment) > pool.BlockSize / 2) pool = null;

            if (pool is not null ? TryAllocateFromPool(pool, poolSize, poolAlignment, out var allocation) : TryAllocateDedicated(typeIndex, requirements.size, dedicatedInfo, false, out allocation))
            {
                return allocation;
            }

            ReleaseEmptyBlocks();

            if ((pool is not null && TryAllocateFromPool(pool, poolSize, poolAlignment, out allocation)) || TryAllocateDedicated(typeIndex, requirements.size, dedicatedInfo, true, out allocation))
            {
                return allocation;
            }
        }

        throw new GraphicsException($"Unable to allocate {requirements.size} bytes of device memory ({kind}).");
    }

    private bool TryAllocateFromPool(VkMemoryPool pool, ulong size, ulong alignment, out VkMemoryAllocation allocation)
    {
        if (!pool.TryAllocate(size, alignment, out allocation)) return false;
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

    /// <summary>
    /// Allocates a block for a pool, if the budget allows it. The pool calls it with its lock.
    /// </summary>
    internal bool TryCreateBlock(uint typeIndex, ulong size, VkMemoryPool pool, out VkMemoryBlock block) => TryCreateBlock(typeIndex, size, null, false, pool, out block);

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
            if (pool?.TakeEmptyBlock() is { } block) FreeBlock(block);
        }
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

    private VkMemoryPool GetPool(uint typeIndex)
    {
        ref var pool = ref _pools[typeIndex];
        if (pool is null)
        {
            var blockSize = Math.Min(MaxBlockSize, 1UL << BitOperations.Log2(Math.Max(GetHeapSize(typeIndex) / 8, 1)));
            blockSize = Math.Min(blockSize, 1UL << BitOperations.Log2(_maxAllocationSize));
            Interlocked.CompareExchange(ref pool, new VkMemoryPool(this, typeIndex, blockSize), null);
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

    private static ulong AlignDown(ulong value, ulong alignment) => value & ~(alignment - 1);
}
