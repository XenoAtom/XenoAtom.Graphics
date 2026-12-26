// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// A mapped buffer from which the CPU gives data to the GPU: to copies, or directly to the draws when it is transient.
/// </summary>
internal sealed unsafe class UploadChunk
{
    private const BufferUsage TransientUsage = BufferUsage.VertexBuffer | BufferUsage.IndexBuffer | BufferUsage.UniformBuffer | BufferUsage.StructuredBufferReadOnly | BufferUsage.Dynamic;

    private readonly GraphicsDevice _device;
    private readonly VkMemoryAllocation _memory;

    public UploadChunk(GraphicsDevice device, uint size, bool isTransient)
    {
        _device = device;
        Size = size;
        if (isTransient)
        {
            TransientBuffer = new DeviceBuffer(device, new BufferDescription(size, TransientUsage));
            Buffer = TransientBuffer.VkBuffer;
            _memory = TransientBuffer.Memory;
            return;
        }

        var info = new VkBufferCreateInfo { size = size, usage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT };
        (device.IsFailing(NativeCall.CreateUploadBuffer) ? VK_ERROR_OUT_OF_HOST_MEMORY : vkCreateBuffer(device.VkDevice, info, null, out Buffer)).VkCheck("Unable to create an upload buffer.");
        try
        {
            _memory = device.MemoryAllocator.AllocateFor(Buffer, VkMemoryKind.Upload);
        }
        catch
        {
            vkDestroyBuffer(device.VkDevice, Buffer, null);
            throw;
        }
    }

    public readonly VkBuffer Buffer;
    public readonly DeviceBuffer? TransientBuffer;
    public readonly uint Size;
    public uint Used;

    // The last submission of the device and the time when the chunk came back to its pool
    public ulong LastSubmission;
    public long LastTimestamp;

    public byte* Pointer => _memory.MappedPointer;

    public void Flush()
    {
        if (Used > 0) _device.MemoryAllocator.Flush(_memory, 0, Used);
    }

    public void Destroy()
    {
        if (TransientBuffer is not null)
        {
            TransientBuffer.Dispose();
            return;
        }
        vkDestroyBuffer(_device.VkDevice, Buffer, null);
        _device.MemoryAllocator.Free(_memory);
    }
}

/// <summary>
/// The chunks of a device that no recording uses, so the GPU does not read them either. Every method can be called from any thread, except <see cref="Destroy"/>.
/// </summary>
internal sealed class UploadChunkPool(GraphicsDevice device, bool isTransient)
{
    /// <summary>
    /// The size of a common chunk. A larger upload gets a chunk of its own.
    /// </summary>
    public const uint ChunkSize = 256 * 1024;

    private const ulong MaxPooledSize = 64 * 1024 * 1024;

    // A chunk is freed when both have passed without a use. The submissions keep the chunks of an application that submits seldom. But a frame can have several of them, and 120 can take less
    // than a second. The time keeps a chunk that only some frames need, because the GPU is late, a cursor blinks or a clock changes: this happens again after some seconds at most. What comes
    // more seldom creates its chunk again, so not more than once in 10 seconds. And after a peak, this is not long to keep the memory.
    // Only a submission, a wait or a refresh looks for such chunks: an application that stops submitting keeps them.
    private const ulong MaxUnusedSubmissions = 120;
    private static readonly TimeSpan MaxUnusedTime = TimeSpan.FromSeconds(10);

    private readonly Lock _lock = new();

    // In the order of their return: the last one is used first, so that the first ones are those that nothing needs any more
    private readonly List<UploadChunk> _chunks = new();
    private readonly List<UploadChunk> _largeChunks = new();
    private ulong _pooledSize;

    // A chunk has found no space since the last trim. The time does not count then: otherwise, a large chunk that nothing needs any more could take the space for all this time, and each frame
    // would create its chunks again.
    private bool _isSpaceMissing;

    /// <summary>
    /// The count of the chunks that exist, in the pool or in a recording.
    /// </summary>
    public int LivingCount { get; private set; }

    public UploadChunk Rent(uint minimumSize)
    {
        // A power of two is found again more often
        var size = minimumSize <= ChunkSize ? ChunkSize : minimumSize <= 1u << 31 ? BitOperations.RoundUpToPowerOf2(minimumSize) : minimumSize;
        var chunks = size == ChunkSize ? _chunks : _largeChunks;
        lock (_lock)
        {
            for (var i = chunks.Count - 1; i >= 0; i--)
            {
                var chunk = chunks[i];
                if (chunk.Size < size || chunk.Size / 4 > size) continue;
                chunks.RemoveAt(i);
                _pooledSize -= chunk.Size;
                chunk.Used = 0;
                return chunk;
            }
        }

        // It is counted only once it exists, because its creation can fail
        var created = new UploadChunk(device, size, isTransient);
        lock (_lock)
        {
            // There is always room for all the chunks, so that their return does not allocate
            LivingCount++;
            chunks.EnsureCapacity(LivingCount);
        }
        return created;
    }

    public void Return(UploadChunk chunk)
    {
        lock (_lock)
        {
            if (_pooledSize + chunk.Size <= MaxPooledSize)
            {
                _pooledSize += chunk.Size;
                chunk.LastSubmission = device.SubmittedValue;
                chunk.LastTimestamp = device.TimeProvider.GetTimestamp();
                (chunk.Size == ChunkSize ? _chunks : _largeChunks).Add(chunk);
                return;
            }

            // A chunk above the limit never finds space
            _isSpaceMissing |= chunk.Size <= MaxPooledSize;
            LivingCount--;
        }
        chunk.Destroy();
    }

    /// <summary>
    /// Destroys the chunks that nothing has used for some submissions and some time. It does not allocate, because it can happen in any frame.
    /// </summary>
    public void Trim()
    {
        while (true)
        {
            UploadChunk chunk;
            lock (_lock)
            {
                var chunks = IsFirstUnused(_chunks) ? _chunks : IsFirstUnused(_largeChunks) ? _largeChunks : null;
                if (chunks is null)
                {
                    _isSpaceMissing = false;
                    return;
                }
                chunk = chunks[0];
                chunks.RemoveAt(0);
                _pooledSize -= chunk.Size;
                LivingCount--;
            }
            chunk.Destroy();
        }
    }

    private bool IsFirstUnused(List<UploadChunk> chunks)
        => chunks.Count > 0
           && device.SubmittedValue - chunks[0].LastSubmission >= MaxUnusedSubmissions
           && (_isSpaceMissing || device.TimeProvider.GetElapsedTime(chunks[0].LastTimestamp) >= MaxUnusedTime);

    public void Destroy()
    {
        foreach (var chunk in _chunks) chunk.Destroy();
        foreach (var chunk in _largeChunks) chunk.Destroy();
        _chunks.Clear();
        _largeChunks.Clear();
    }
}

/// <summary>
/// The chunks used by a recording.
/// </summary>
internal sealed class UploadChunkList(UploadChunkPool pool)
{
    private readonly List<UploadChunk> _chunks = new();
    private UploadChunk? _current;

    /// <summary>
    /// The count of chunks for which there is room.
    /// </summary>
    public int Capacity => _chunks.Capacity;

    public void EnsureCapacity(int count) => _chunks.EnsureCapacity(count);

    public UploadChunk Allocate(uint size, uint alignment, out uint offset)
    {
        Debug.Assert(BitOperations.IsPow2(alignment));
        var chunk = _current;

        // In 64 bits: a chunk made for one large upload can end near 4 GB
        var start = chunk is null ? 0 : Util.AlignUp((ulong)chunk.Used, alignment);
        if (chunk is null || start + size > chunk.Size)
        {
            chunk = pool.Rent(size);
            _chunks.Add(chunk);

            // The next data goes where the most space is left. A chunk filled by one large upload does not replace the current one.
            if (_current is null || chunk.Size - size > _current.Size - _current.Used) _current = chunk;
            start = 0;
        }

        offset = (uint)start;
        chunk.Used = offset + size;
        return chunk;
    }

    public void Flush()
    {
        foreach (var chunk in _chunks) chunk.Flush();
    }

    public void Release()
    {
        foreach (var chunk in _chunks) pool.Return(chunk);
        _chunks.Clear();
        _current = null;
    }
}
