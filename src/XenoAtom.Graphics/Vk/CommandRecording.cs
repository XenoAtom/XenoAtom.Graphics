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
/// One recording of a <see cref="CommandBuffer"/>, with all that it needs until the GPU has completed it: the native command buffer, the uploaded data and the resources it uses.
/// </summary>
/// <remarks>
/// A recording is pooled by the device. It has one reference for the command buffer that records it and one per pending submission, and goes back to the pool with the last one.
/// </remarks>
internal sealed unsafe partial class CommandRecording
{
    private readonly GraphicsDevice _device;
    private readonly VkCommandPool _pool;
    private readonly List<UploadChunk> _chunks = new();
    private UploadChunk? _chunk;
    private int _referenceCount;
    private int _pendingCount;
    private bool _isSubmitted;

    public CommandRecording(GraphicsDevice device)
    {
        _device = device;
        var poolInfo = new VkCommandPoolCreateInfo { flags = VK_COMMAND_POOL_CREATE_TRANSIENT_BIT, queueFamilyIndex = device.QueueFamilyIndex };
        vkCreateCommandPool(device.VkDevice, poolInfo, null, out _pool).VkCheck("Unable to create a command pool.");

        var bufferInfo = new VkCommandBufferAllocateInfo { commandPool = _pool, commandBufferCount = 1, level = VK_COMMAND_BUFFER_LEVEL_PRIMARY };
        VkCommandBuffer commandBuffer;
        var result = vkAllocateCommandBuffers(device.VkDevice, bufferInfo, &commandBuffer);
        if (result != VK_SUCCESS) vkDestroyCommandPool(device.VkDevice, _pool, null);
        result.VkCheck("Unable to allocate a command buffer.");
        CommandBuffer = commandBuffer;
    }

    public readonly VkCommandBuffer CommandBuffer;
    public readonly ResourceTracker Resources = new();
    public CommandBufferBeginFlags Flags;

    /// <summary>
    /// The count of bytes uploaded by this recording.
    /// </summary>
    public ulong UploadedSize { get; private set; }

    public void Begin(CommandBufferBeginFlags flags)
    {
        Debug.Assert(_referenceCount == 0 && _pendingCount == 0);
        _referenceCount = 1;
        _isSubmitted = false;
        Flags = flags;
        var info = new VkCommandBufferBeginInfo();
        if ((flags & CommandBufferBeginFlags.OneTime) != 0) info.flags |= VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
        if ((flags & CommandBufferBeginFlags.Simultaneous) != 0) info.flags |= VK_COMMAND_BUFFER_USAGE_SIMULTANEOUS_USE_BIT;
        vkBeginCommandBuffer(CommandBuffer, info).VkCheck("Unable to begin a command buffer.");
    }

    public void End()
    {
        Resources.Finish();
        FlushBarriers();
        foreach (var chunk in _chunks) chunk.Flush();
        vkEndCommandBuffer(CommandBuffer).VkCheck("Unable to end a command buffer.");
    }

    public void FlushBarriers()
    {
        if (Resources.Barriers.IsEmpty) return;
        Resources.Barriers.Record(CommandBuffer);
        Resources.ClearBarriers();
    }

    /// <summary>
    /// Gets memory for data that the commands of this recording copy.
    /// </summary>
    public byte* AllocateUpload(uint size, uint alignment, out VkBuffer buffer, out uint offset)
    {
        Debug.Assert(BitOperations.IsPow2(alignment));
        var chunk = _chunk;
        if (chunk is null || (ulong)Util.AlignUp(chunk.Used, alignment) + size > chunk.Size)
        {
            chunk = _device.UploadChunks.Rent(size);
            _chunks.Add(chunk);

            // A chunk made for one large upload does not replace the current one
            if (_chunk is null || chunk.Size == UploadChunkPool.ChunkSize) _chunk = chunk;
        }

        offset = Util.AlignUp(chunk.Used, alignment);
        chunk.Used = offset + size;
        UploadedSize += size;
        buffer = chunk.Buffer;
        return chunk.Pointer + offset;
    }

    /// <summary>
    /// Takes the reference of a submission.
    /// </summary>
    /// <exception cref="GraphicsException">The flags of the recording do not allow another submission.</exception>
    public void AddSubmission()
    {
        if ((Flags & CommandBufferBeginFlags.OneTime) != 0 && _isSubmitted)
        {
            throw new GraphicsException($"This recording began with {nameof(CommandBufferBeginFlags)}.{nameof(CommandBufferBeginFlags.OneTime)}: it cannot be submitted again.");
        }
        if (Interlocked.Increment(ref _pendingCount) > 1 && (Flags & CommandBufferBeginFlags.Simultaneous) == 0)
        {
            Interlocked.Decrement(ref _pendingCount);
            throw new GraphicsException($"This recording is already submitted and is not completed: it must begin with {nameof(CommandBufferBeginFlags)}.{nameof(CommandBufferBeginFlags.Simultaneous)}.");
        }
        _isSubmitted = true;
        Interlocked.Increment(ref _referenceCount);
    }

    /// <summary>
    /// Releases the reference of a submission that the driver refused.
    /// </summary>
    public void CancelSubmission()
    {
        if ((Flags & CommandBufferBeginFlags.OneTime) != 0) _isSubmitted = false;
        ReleaseSubmission();
    }

    public void ReleaseSubmission()
    {
        Interlocked.Decrement(ref _pendingCount);
        Release();
    }

    public void Release()
    {
        if (Interlocked.Decrement(ref _referenceCount) > 0) return;
        ReleaseResources();
        vkResetCommandPool(_device.VkDevice, _pool, 0).VkCheck("Unable to reset a command pool.");
        _device.ReturnRecording(this);
    }

    public void Destroy()
    {
        vkDestroyCommandPool(_device.VkDevice, _pool, null);
    }

    private void ReleaseResources()
    {
        Resources.Reset();
        foreach (var chunk in _chunks) _device.UploadChunks.Return(chunk);
        _chunks.Clear();
        _chunk = null;
        UploadedSize = 0;
    }
}
