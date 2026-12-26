// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    private readonly UploadChunkList _uploads;
    private readonly UploadChunkList _transients;

    // The pools of the descriptor sets that live as long as the recording. The ones before the index are full.
    private readonly List<VkDescriptorPool> _descriptorPools = new();
    private int _descriptorPoolIndex;
    private bool _hasDescriptorSets;

    private int _referenceCount;
    private int _pendingCount;
    private bool _isSubmitted;

    // The generation of the last recording that was released. The generations of this object only increase.
    private ulong _releasedGeneration;

    public CommandRecording(GraphicsDevice device)
    {
        _device = device;
        _uploads = new UploadChunkList(device.UploadChunks);
        _transients = new UploadChunkList(device.TransientChunks);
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

    /// <summary>
    /// A number that no other recording of the device has, before or after.
    /// </summary>
    public ulong Generation { get; private set; }

    /// <summary>
    /// What this object has room for. It keeps it for its next recordings.
    /// </summary>
    public RecordingCapacity Capacity
    {
        get
        {
            var (idCount, resourceCount, guardedTextureCount) = Resources.Capacity;
            return new RecordingCapacity(idCount, resourceCount, guardedTextureCount, Resources.Barriers.ImageCapacity, _uploads.Capacity, _transients.Capacity, _descriptorPools.Capacity);
        }
    }

    public void EnsureCapacity(in RecordingCapacity capacity)
    {
        Resources.EnsureCapacity(capacity.IdCount, capacity.ResourceCount, capacity.GuardedTextureCount);
        Resources.Barriers.EnsureCapacity(capacity.ImageBarrierCount);
        _uploads.EnsureCapacity(capacity.UploadChunkCount);
        _transients.EnsureCapacity(capacity.TransientChunkCount);
        _descriptorPools.EnsureCapacity(capacity.DescriptorPoolCount);
    }

    /// <summary>
    /// Checks whether a recording made with this object is released. It can be called from any thread, also when the object is used by another recording since.
    /// </summary>
    public bool IsReleased(ulong generation) => Volatile.Read(ref _releasedGeneration) >= generation;

    public void Begin(CommandBufferBeginFlags flags)
    {
        Debug.Assert(_referenceCount == 0 && _pendingCount == 0);
        _referenceCount = 1;
        _isSubmitted = false;
        Generation = _device.GetNextGeneration();
        Flags = flags;
        var info = new VkCommandBufferBeginInfo();
        if ((flags & CommandBufferBeginFlags.OneTime) != 0) info.flags |= VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
        if ((flags & CommandBufferBeginFlags.Simultaneous) != 0) info.flags |= VK_COMMAND_BUFFER_USAGE_SIMULTANEOUS_USE_BIT;
        (_device.IsFailing(NativeCall.BeginCommandBuffer) ? VK_ERROR_OUT_OF_HOST_MEMORY : vkBeginCommandBuffer(CommandBuffer, info)).VkCheck("Unable to begin a command buffer.");
    }

    public void End()
    {
        Resources.Finish();
        FlushBarriers();
        _uploads.Flush();
        _transients.Flush();
        (_device.IsFailing(NativeCall.EndCommandBuffer) ? VK_ERROR_OUT_OF_HOST_MEMORY : vkEndCommandBuffer(CommandBuffer)).VkCheck("Unable to end a command buffer.");
    }

    public void FlushBarriers()
    {
        if (Resources.Barriers.IsEmpty) return;
        Resources.Barriers.Record(CommandBuffer);
        Resources.ClearBarriers();
    }

    /// <summary>
    /// Moves external textures from their state outside to the one they have between the command buffers, or the reverse.
    /// </summary>
    public void TransferTextures(ReadOnlySpan<ExternalTextureTransfer> transfers, bool isAcquire)
    {
        foreach (ref readonly var transfer in transfers)
        {
            var texture = transfer.Texture ?? throw new ArgumentException("A transfer has no texture.", nameof(transfers));
            if (texture.Device != _device) throw new GraphicsException("A texture can be used only by the device that created it.");
            if (!texture.IsExternal) throw new GraphicsException("Only an external texture can be acquired or released.");
            if (isAcquire && transfer.IsKeyedRelease)
            {
                throw new GraphicsException($"An {nameof(ExternalTextureTransfer)} created with {nameof(ExternalTextureTransfer.ReleaseKeyed)} cannot be used in {nameof(SubmitDescription.AcquiredTextures)}.");
            }
            if (!isAcquire && transfer.IsKeyedAcquire)
            {
                throw new GraphicsException($"An {nameof(ExternalTextureTransfer)} created with {nameof(ExternalTextureTransfer.AcquireKeyed)} cannot be used in {nameof(SubmitDescription.ReleasedTextures)}.");
            }
            if (transfer.IsKeyedAcquire || transfer.IsKeyedRelease)
            {
                _device.ValidateKeyedMutexTexture(texture);
                if (transfer.State != new ExternalTextureState(TextureLayout.General, ExternalTextureOwner.Foreign))
                {
                    throw new GraphicsException("A keyed mutex transfer always uses TextureLayout.General with external ownership and cannot override State.");
                }
            }
            texture.ThrowIfDisposed();
            var count = Resources.ResourceCount;
            Resources.Retain(texture);
            if (Resources.ResourceCount == count) throw new GraphicsException("A texture is acquired or released twice by a submission.");

            var outsideLayout = ToVulkan(transfer.State.Layout);
            if (outsideLayout == VK_IMAGE_LAYOUT_UNDEFINED && !isAcquire) throw new GraphicsException("A texture cannot be released in an undefined layout.");
            if (texture.ImportHandleType == ExternalMemoryHandleType.D3D11Texture
                && outsideLayout != VK_IMAGE_LAYOUT_GENERAL
                && !(isAcquire && outsideLayout == VK_IMAGE_LAYOUT_UNDEFINED))
            {
                throw new GraphicsException($"A Direct3D 11 texture must be handed over in {nameof(TextureLayout)}.{nameof(TextureLayout.General)}{(isAcquire ? $" or {nameof(TextureLayout)}.{nameof(TextureLayout.Undefined)}" : "")}, not {nameof(TextureLayout)}.{transfer.State.Layout}.");
            }
            var layoutUsage = GetRequiredUsage(transfer.State.Layout);
            if ((texture.VkUsage & layoutUsage) != layoutUsage)
            {
                throw new GraphicsException($"{nameof(TextureLayout)}.{transfer.State.Layout} requires a texture created with the usage of this layout.");
            }

            // The owner does not matter when the content is not kept. Keyed mutex transfers take Foreign, or External when ForeignQueueFamily is unavailable.
            var owner = outsideLayout == VK_IMAGE_LAYOUT_UNDEFINED ? ExternalTextureOwner.None : transfer.State.Owner;
            if ((transfer.IsKeyedAcquire || transfer.IsKeyedRelease) && (_device.Features & GraphicsFeatures.ForeignQueueFamily) == 0)
            {
                owner = ExternalTextureOwner.External;
            }
            var outsideFamily = owner switch
            {
                ExternalTextureOwner.None => VK_QUEUE_FAMILY_IGNORED,
                ExternalTextureOwner.External => VK_QUEUE_FAMILY_EXTERNAL,
                ExternalTextureOwner.Foreign => (_device.Features & GraphicsFeatures.ForeignQueueFamily) != 0 ? VK_QUEUE_FAMILY_FOREIGN_EXT
                    : throw new GraphicsException($"{nameof(ExternalTextureOwner)}.{nameof(ExternalTextureOwner.Foreign)} requires {nameof(GraphicsFeatures)}.{nameof(GraphicsFeatures.ForeignQueueFamily)}."),
                _ => throw new ArgumentOutOfRangeException(nameof(transfers), owner, "Unknown owner.")
            };
            var family = owner == ExternalTextureOwner.None ? VK_QUEUE_FAMILY_IGNORED : _device.QueueFamilyIndex;

            // The accesses of the outside are ordered by the semaphores
            const VkAccessFlags2 AllAccess = VK_ACCESS_2_MEMORY_READ_BIT | VK_ACCESS_2_MEMORY_WRITE_BIT;
            var outsideAccess = owner == ExternalTextureOwner.None ? AllAccess : 0;
            var image = texture.Tracking!;
            Resources.Barriers.AddImage(new VkImageMemoryBarrier2
            {
                srcStageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT,
                srcAccessMask = isAcquire ? outsideAccess : AllAccess,
                dstStageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT,
                dstAccessMask = isAcquire ? AllAccess : outsideAccess,
                oldLayout = isAcquire ? outsideLayout : image.RestingLayout,
                newLayout = isAcquire ? image.RestingLayout : outsideLayout,
                srcQueueFamilyIndex = isAcquire ? outsideFamily : family,
                dstQueueFamilyIndex = isAcquire ? family : outsideFamily,
                image = image.Image,
                subresourceRange = new VkImageSubresourceRange { aspectMask = image.Aspect, levelCount = image.MipLevels, layerCount = image.Layers }
            });
        }
        FlushBarriers();
    }

    // Vulkan does not allow to move an image to a layout, or from it, without its usage
    private static VkImageUsageFlags GetRequiredUsage(TextureLayout layout) => layout switch
    {
        TextureLayout.ColorAttachment => VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT,
        TextureLayout.ShaderReadOnly => VK_IMAGE_USAGE_SAMPLED_BIT,
        TextureLayout.TransferSource => VK_IMAGE_USAGE_TRANSFER_SRC_BIT,
        TextureLayout.TransferDestination => VK_IMAGE_USAGE_TRANSFER_DST_BIT,
        _ => 0
    };

    private VkImageLayout ToVulkan(TextureLayout layout) => layout switch
    {
        TextureLayout.Undefined => VK_IMAGE_LAYOUT_UNDEFINED,
        TextureLayout.General => VK_IMAGE_LAYOUT_GENERAL,
        TextureLayout.ColorAttachment => VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
        TextureLayout.ShaderReadOnly => VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
        TextureLayout.TransferSource => VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL,
        TextureLayout.TransferDestination => VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL,
        TextureLayout.PresentSource when (_device.Features & GraphicsFeatures.Presentation) != 0 => VK_IMAGE_LAYOUT_PRESENT_SRC_KHR,
        TextureLayout.PresentSource => throw new GraphicsException($"{nameof(TextureLayout)}.{nameof(TextureLayout.PresentSource)} requires {nameof(GraphicsFeatures)}.{nameof(GraphicsFeatures.Presentation)}."),
        _ => throw new ArgumentOutOfRangeException(nameof(layout), layout, null)
    };

    /// <summary>
    /// Gets memory for data that the commands of this recording copy.
    /// </summary>
    public byte* AllocateUpload(uint size, uint alignment, out VkBuffer buffer, out uint offset)
    {
        var chunk = _uploads.Allocate(size, alignment, out offset);
        UploadedSize += size;
        buffer = chunk.Buffer;
        return chunk.Pointer + offset;
    }

    /// <summary>
    /// Gets memory for data that the draws and the dispatches of this recording read.
    /// </summary>
    public TransientBufferRange AllocateTransient(uint size, out byte* data)
    {
        // Good for all the uses
        var alignment = Math.Max(16, Math.Max(_device.UniformBufferMinOffsetAlignment, _device.StructuredBufferMinOffsetAlignment));
        var chunk = _transients.Allocate(size, alignment, out var offset);
        data = chunk.Pointer + offset;
        return new TransientBufferRange(chunk.TransientBuffer!, offset, size, Generation);
    }

    /// <summary>
    /// Allocates a descriptor set, whose content is undefined, that lives as long as the recording.
    /// </summary>
    public VkDescriptorSet AllocateDescriptorSet(ResourceLayout layout)
    {
        _hasDescriptorSets = true;
        var setLayout = layout.VkDescriptorSetLayout;
        while (true)
        {
            var isNewPool = _descriptorPoolIndex == _descriptorPools.Count;
            if (isNewPool) _descriptorPools.Add(CreateDescriptorPool(layout));

            var info = new VkDescriptorSetAllocateInfo { descriptorPool = _descriptorPools[_descriptorPoolIndex], descriptorSetCount = 1, pSetLayouts = &setLayout };
            var set = default(VkDescriptorSet);
            var result = _device.IsFailing(NativeCall.AllocateDescriptorSet) ? VK_ERROR_OUT_OF_HOST_MEMORY : vkAllocateDescriptorSets(_device.VkDevice, info, &set);
            if (result == VK_SUCCESS) return set;
            if (isNewPool || (result != VK_ERROR_OUT_OF_POOL_MEMORY && result != VK_ERROR_FRAGMENTED_POOL)) result.VkCheck("Unable to allocate a descriptor set.");
            _descriptorPoolIndex++;
        }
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
        CompleteSubmission();
        Release();
    }

    /// <summary>
    /// Says that a submission is completed: the recording can be submitted again. The reference of the submission must then be released.
    /// </summary>
    public void CompleteSubmission() => Interlocked.Decrement(ref _pendingCount);

    public void Release()
    {
        if (Interlocked.Decrement(ref _referenceCount) > 0) return;
        Volatile.Write(ref _releasedGeneration, Generation);
        ReleaseResources();
        if ((_device.IsFailing(NativeCall.ResetCommandPool) ? VK_ERROR_OUT_OF_HOST_MEMORY : vkResetCommandPool(_device.VkDevice, _pool, 0)) == VK_SUCCESS)
        {
            _device.ReturnRecording(this);
        }
        else
        {
            // Not usable any more. The caller has nothing to do about it.
            Destroy();
        }
    }

    public void Destroy()
    {
        foreach (var pool in _descriptorPools) vkDestroyDescriptorPool(_device.VkDevice, pool, null);
        vkDestroyCommandPool(_device.VkDevice, _pool, null);
    }

    private void ReleaseResources()
    {
        Resources.Reset();
        _uploads.Release();
        _transients.Release();
        UploadedSize = 0;

        if (!_hasDescriptorSets) return;
        for (var i = 0; i < _descriptorPools.Count && i <= _descriptorPoolIndex; i++)
        {
            // It cannot fail
            vkResetDescriptorPool(_device.VkDevice, _descriptorPools[i], default);
        }
        _descriptorPoolIndex = 0;
        _hasDescriptorSets = false;
    }

    // The pool can have at least one set of the layout
    private VkDescriptorPool CreateDescriptorPool(ResourceLayout layout)
    {
        const uint SetCount = 256;
        ReadOnlySpan<VkDescriptorType> types =
        [
            VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC, VK_DESCRIPTOR_TYPE_STORAGE_BUFFER, VK_DESCRIPTOR_TYPE_STORAGE_BUFFER_DYNAMIC,
            VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE, VK_DESCRIPTOR_TYPE_STORAGE_IMAGE, VK_DESCRIPTOR_TYPE_SAMPLER
        ];
        var sizes = stackalloc VkDescriptorPoolSize[types.Length];
        for (var i = 0; i < types.Length; i++)
        {
            var count = 0u;
            foreach (ref readonly var element in layout.Elements.AsSpan())
            {
                if (VkFormats.VdToVkDescriptorType(element.Kind, element.Options) == types[i]) count += element.Count;
            }
            sizes[i] = new VkDescriptorPoolSize { type = types[i], descriptorCount = Math.Max(SetCount * 2, count) };
        }
        var info = new VkDescriptorPoolCreateInfo { maxSets = SetCount, poolSizeCount = (uint)types.Length, pPoolSizes = sizes };
        vkCreateDescriptorPool(_device.VkDevice, info, null, out var pool).VkCheck("Unable to create a descriptor pool.");
        return pool;
    }
}

/// <summary>
/// The lengths of the arrays and of the lists of a <see cref="CommandRecording"/>.
/// </summary>
internal readonly record struct RecordingCapacity(
    int IdCount, int ResourceCount, int GuardedTextureCount, int ImageBarrierCount, int UploadChunkCount, int TransientChunkCount, int DescriptorPoolCount)
{
    /// <summary>
    /// Gets the larger one of each count.
    /// </summary>
    public static RecordingCapacity Max(in RecordingCapacity left, in RecordingCapacity right) => new(
        Math.Max(left.IdCount, right.IdCount),
        Math.Max(left.ResourceCount, right.ResourceCount),
        Math.Max(left.GuardedTextureCount, right.GuardedTextureCount),
        Math.Max(left.ImageBarrierCount, right.ImageBarrierCount),
        Math.Max(left.UploadChunkCount, right.UploadChunkCount),
        Math.Max(left.TransientChunkCount, right.TransientChunkCount),
        Math.Max(left.DescriptorPoolCount, right.DescriptorPoolCount));
}
