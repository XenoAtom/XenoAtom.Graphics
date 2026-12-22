// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// A mapped buffer from which the CPU gives data to the GPU.
/// </summary>
internal sealed unsafe class UploadChunk
{
    private readonly GraphicsDevice _device;
    private readonly VkMemoryAllocation _memory;

    public UploadChunk(GraphicsDevice device, uint size)
    {
        _device = device;
        Size = size;
        var info = new VkBufferCreateInfo { size = size, usage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT };
        vkCreateBuffer(device.VkDevice, info, null, out Buffer).VkCheck("Unable to create an upload buffer.");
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
    public readonly uint Size;
    public uint Used;

    public byte* Pointer => _memory.MappedPointer;

    public void Flush()
    {
        if (Used > 0) _device.MemoryAllocator.Flush(_memory, 0, Used);
    }

    public void Destroy()
    {
        vkDestroyBuffer(_device.VkDevice, Buffer, null);
        _device.MemoryAllocator.Free(_memory);
    }
}

/// <summary>
/// The upload chunks of a device that no recording uses.
/// </summary>
internal sealed class UploadChunkPool(GraphicsDevice device)
{
    /// <summary>
    /// The size of a common chunk. A larger upload gets a chunk of its own.
    /// </summary>
    public const uint ChunkSize = 256 * 1024;

    private const ulong MaxPooledSize = 64 * 1024 * 1024;

    private readonly Lock _lock = new();
    private readonly List<UploadChunk> _chunks = new();
    private readonly List<UploadChunk> _largeChunks = new();
    private ulong _pooledSize;

    public UploadChunk Rent(uint minimumSize)
    {
        // A power of two is found again more often
        var size = minimumSize <= ChunkSize ? ChunkSize : minimumSize <= 1u << 31 ? BitOperations.RoundUpToPowerOf2(minimumSize) : minimumSize;
        lock (_lock)
        {
            var chunks = size == ChunkSize ? _chunks : _largeChunks;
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
        return new UploadChunk(device, size);
    }

    public void Return(UploadChunk chunk)
    {
        lock (_lock)
        {
            if (_pooledSize + chunk.Size <= MaxPooledSize)
            {
                _pooledSize += chunk.Size;
                (chunk.Size == ChunkSize ? _chunks : _largeChunks).Add(chunk);
                return;
            }
        }
        chunk.Destroy();
    }

    public void Destroy()
    {
        foreach (var chunk in _chunks) chunk.Destroy();
        foreach (var chunk in _largeChunks) chunk.Destroy();
        _chunks.Clear();
        _largeChunks.Clear();
    }
}
