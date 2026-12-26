// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// What the tracker needs to know of an image.
/// </summary>
/// <param name="id">The <see cref="GraphicsDeviceObject.Id"/> of the texture.</param>
/// <param name="image">The native image.</param>
/// <param name="aspect">All the aspects of the format.</param>
/// <param name="mipLevels">The count of mip levels.</param>
/// <param name="layers">The count of layers, 6 per element for a cube map.</param>
/// <param name="restingLayout">The layout of the image between command buffers.</param>
internal sealed class TrackedImage(int id, VkImage image, VkImageAspectFlags aspect, uint mipLevels, uint layers, VkImageLayout restingLayout)
{
    public readonly int Id = id;
    public readonly VkImage Image = image;
    public readonly VkImageAspectFlags Aspect = aspect;
    public readonly uint MipLevels = mipLevels;
    public readonly uint Layers = layers;
    public readonly VkImageLayout RestingLayout = restingLayout;

    /// <summary>
    /// The texture of the image, when a submission must check that it can use it: it is shared with the outside, or belongs to a swapchain. Otherwise null.
    /// </summary>
    public Texture? GuardedTexture { get; set; }

    /// <summary>
    /// True once the swapchain of the image is retired: the image is then destroyed at any time, whatever has a reference on its texture. See <see cref="GraphicsDevice.RetiredImagesVersion"/>.
    /// </summary>
    public bool IsRetired { get; set; }

    /// <summary>
    /// True once a command buffer has used the image. The updates by the device do not count.
    /// </summary>
    public bool IsRecorded { get; set; }

    /// <summary>
    /// True when the shaders can read the image in its resting layout.
    /// </summary>
    public bool IsRestingForShaders => RestingLayout is VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL or VK_IMAGE_LAYOUT_GENERAL;
}

internal readonly record struct SubresourceRange(uint BaseMipLevel, uint MipLevels, uint BaseLayer, uint Layers)
{
    /// <summary>
    /// Gets the range that has the subresources of this one and of another one, when nothing else is in it.
    /// </summary>
    public bool TryUnion(in SubresourceRange other, out SubresourceRange union)
    {
        var mipLevel = Math.Min(BaseMipLevel, other.BaseMipLevel);
        var layer = Math.Min(BaseLayer, other.BaseLayer);
        var mipLevelEnd = BaseMipLevel + MipLevels;
        var otherMipLevelEnd = other.BaseMipLevel + other.MipLevels;
        var layerEnd = BaseLayer + Layers;
        var otherLayerEnd = other.BaseLayer + other.Layers;
        var result = new SubresourceRange(mipLevel, Math.Max(mipLevelEnd, otherMipLevelEnd) - mipLevel, layer, Math.Max(layerEnd, otherLayerEnd) - layer);

        // What both have is counted twice
        var commonMipLevels = Math.Max(0L, (long)Math.Min(mipLevelEnd, otherMipLevelEnd) - Math.Max(BaseMipLevel, other.BaseMipLevel));
        var commonLayers = Math.Max(0L, (long)Math.Min(layerEnd, otherLayerEnd) - Math.Max(BaseLayer, other.BaseLayer));
        var isExact = (long)result.MipLevels * result.Layers == (long)MipLevels * Layers + (long)other.MipLevels * other.Layers - commonMipLevels * commonLayers;

        // At the end: the caller can replace this range by the union
        union = result;
        return isExact;
    }
}

/// <summary>
/// How a draw uses a resource. The draws of one rendering pass have rules of their own, because there is no barrier inside of a pass.
/// </summary>
internal enum PassUse : byte
{
    /// <summary>Not a use by a draw.</summary>
    None,

    /// <summary>Read by a shader or by the input of a draw.</summary>
    Read,

    /// <summary>Written by a shader. The writes of the draws of one pass are not ordered between them.</summary>
    StorageWrite,

    /// <summary>A target of the pass.</summary>
    Attachment
}

/// <summary>
/// How a command uses a resource. The layout matters only for images.
/// </summary>
internal readonly record struct ResourceAccess(VkPipelineStageFlags2 Stages, VkAccessFlags2 Access, VkImageLayout Layout = VK_IMAGE_LAYOUT_UNDEFINED, PassUse PassUse = PassUse.None)
{
    private const VkAccessFlags2 WriteMask = VK_ACCESS_2_SHADER_WRITE_BIT | VK_ACCESS_2_SHADER_STORAGE_WRITE_BIT | VK_ACCESS_2_COLOR_ATTACHMENT_WRITE_BIT
                                             | VK_ACCESS_2_DEPTH_STENCIL_ATTACHMENT_WRITE_BIT | VK_ACCESS_2_TRANSFER_WRITE_BIT | VK_ACCESS_2_HOST_WRITE_BIT | VK_ACCESS_2_MEMORY_WRITE_BIT;

    public static readonly ResourceAccess CopySource = new(VK_PIPELINE_STAGE_2_ALL_TRANSFER_BIT, VK_ACCESS_2_TRANSFER_READ_BIT, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL);
    public static readonly ResourceAccess CopyDestination = new(VK_PIPELINE_STAGE_2_ALL_TRANSFER_BIT, VK_ACCESS_2_TRANSFER_WRITE_BIT, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL);
    public static readonly ResourceAccess CopyInPlace = new(VK_PIPELINE_STAGE_2_ALL_TRANSFER_BIT, VK_ACCESS_2_TRANSFER_READ_BIT | VK_ACCESS_2_TRANSFER_WRITE_BIT, VK_IMAGE_LAYOUT_GENERAL);
    public static readonly ResourceAccess VertexInput = new(VK_PIPELINE_STAGE_2_VERTEX_ATTRIBUTE_INPUT_BIT, VK_ACCESS_2_VERTEX_ATTRIBUTE_READ_BIT, PassUse: PassUse.Read);
    public static readonly ResourceAccess IndexInput = new(VK_PIPELINE_STAGE_2_INDEX_INPUT_BIT, VK_ACCESS_2_INDEX_READ_BIT, PassUse: PassUse.Read);
    public static readonly ResourceAccess Indirect = new(VK_PIPELINE_STAGE_2_DRAW_INDIRECT_BIT, VK_ACCESS_2_INDIRECT_COMMAND_READ_BIT);
    public static readonly ResourceAccess ColorAttachment = new(VK_PIPELINE_STAGE_2_COLOR_ATTACHMENT_OUTPUT_BIT,
        VK_ACCESS_2_COLOR_ATTACHMENT_READ_BIT | VK_ACCESS_2_COLOR_ATTACHMENT_WRITE_BIT, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, PassUse.Attachment);
    public static readonly ResourceAccess DepthAttachment = new(VK_PIPELINE_STAGE_2_EARLY_FRAGMENT_TESTS_BIT | VK_PIPELINE_STAGE_2_LATE_FRAGMENT_TESTS_BIT,
        VK_ACCESS_2_DEPTH_STENCIL_ATTACHMENT_READ_BIT | VK_ACCESS_2_DEPTH_STENCIL_ATTACHMENT_WRITE_BIT, VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL, PassUse.Attachment);

    public VkAccessFlags2 Writes => Access & WriteMask;

    public bool IsWrite => Writes != 0;
}

/// <summary>
/// The barriers that the next command needs. They are given together to one <c>vkCmdPipelineBarrier2</c>.
/// </summary>
internal sealed unsafe class BarrierBatch
{
    private VkImageMemoryBarrier2[] _images = new VkImageMemoryBarrier2[16];
    private int _imageCount;

    // The barriers of the buffers, and of the images that stay in their layout, are merged into a single one
    public VkPipelineStageFlags2 SourceStages;
    public VkAccessFlags2 SourceAccess;
    public VkPipelineStageFlags2 DestinationStages;
    public VkAccessFlags2 DestinationAccess;

    public ReadOnlySpan<VkImageMemoryBarrier2> Images => _images.AsSpan(0, _imageCount);

    public bool HasMemoryBarrier => SourceStages != 0;

    public bool IsEmpty => _imageCount == 0 && !HasMemoryBarrier;

    /// <summary>
    /// The count of image barriers for which there is room.
    /// </summary>
    public int ImageCapacity => _images.Length;

    public void EnsureCapacity(int imageCount)
    {
        if (_images.Length < imageCount) Array.Resize(ref _images, imageCount);
    }

    public void AddMemory(VkPipelineStageFlags2 sourceStages, VkAccessFlags2 sourceAccess, VkPipelineStageFlags2 destinationStages, VkAccessFlags2 destinationAccess)
    {
        SourceStages |= sourceStages;
        SourceAccess |= sourceAccess;
        DestinationStages |= destinationStages;
        DestinationAccess |= destinationAccess;
    }

    public void AddImage(in VkImageMemoryBarrier2 barrier)
    {
        if (_imageCount == _images.Length) Array.Resize(ref _images, _imageCount * 2);
        _images[_imageCount++] = barrier;
    }

    /// <summary>
    /// Makes more commands wait for the transitions of an image that are not recorded yet.
    /// </summary>
    public void WidenImage(VkImage image, in SubresourceRange range, VkPipelineStageFlags2 destinationStages, VkAccessFlags2 destinationAccess)
    {
        foreach (ref var barrier in _images.AsSpan(0, _imageCount))
        {
            ref readonly var other = ref barrier.subresourceRange;
            if (barrier.image != image
                || other.baseMipLevel >= range.BaseMipLevel + range.MipLevels || range.BaseMipLevel >= other.baseMipLevel + other.levelCount
                || other.baseArrayLayer >= range.BaseLayer + range.Layers || range.BaseLayer >= other.baseArrayLayer + other.layerCount)
            {
                continue;
            }
            barrier.dstStageMask |= destinationStages;
            barrier.dstAccessMask |= destinationAccess;
        }
    }

    public void Clear()
    {
        _imageCount = 0;
        SourceStages = 0;
        SourceAccess = 0;
        DestinationStages = 0;
        DestinationAccess = 0;
    }

    public void Record(VkCommandBuffer commandBuffer)
    {
        var memory = new VkMemoryBarrier2 { srcStageMask = SourceStages, srcAccessMask = SourceAccess, dstStageMask = DestinationStages, dstAccessMask = DestinationAccess };
        fixed (VkImageMemoryBarrier2* images = _images)
        {
            var dependency = new VkDependencyInfo
            {
                memoryBarrierCount = HasMemoryBarrier ? 1u : 0u,
                pMemoryBarriers = &memory,
                imageMemoryBarrierCount = (uint)_imageCount,
                pImageMemoryBarriers = images
            };
            vkCmdPipelineBarrier2(commandBuffer, &dependency);
        }
    }
}

/// <summary>
/// The resources used by one recording: it keeps them alive, and finds the barriers that the commands need.
/// </summary>
/// <remarks>
/// <para>A recording knows nothing of the other ones: it can be submitted before or after them, or several times. This works because of an invariant: when a recording ends, each
/// resource that it wrote or moved is back in its resting layout, and what it wrote is visible to everything. So, at the first use of a resource:</para>
/// <list type="bullet">
/// <item>a read in the resting layout needs no barrier;</item>
/// <item>a write, or a change of layout, must wait for the commands of the earlier recordings that may still read the resource. One dependency from all the commands to all the
/// commands, the boundary, is recorded for that, once per recording and only when it is needed.</item>
/// </list>
/// <para>This class records nothing itself, so that it can be tested without a GPU: the caller records <see cref="Barriers"/> before each command.</para>
/// </remarks>
internal sealed class ResourceTracker
{
    private const VkPipelineStageFlags2 AllCommands = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;

    // The bits of all the stages, to compare masks: AllCommands is a bit of its own
    private const VkPipelineStageFlags2 AnyStage = (VkPipelineStageFlags2)ulong.MaxValue;
    private const VkAccessFlags2 AllAccess = VK_ACCESS_2_MEMORY_READ_BIT | VK_ACCESS_2_MEMORY_WRITE_BIT;

    // What can read a buffer in a pass. An image is nearly always read by the fragments only, and the vertices must not wait for the previous pass.
    private const VkPipelineStageFlags2 DrawStages = VK_PIPELINE_STAGE_2_DRAW_INDIRECT_BIT | VK_PIPELINE_STAGE_2_VERTEX_ATTRIBUTE_INPUT_BIT | VK_PIPELINE_STAGE_2_INDEX_INPUT_BIT
                                                     | VK_PIPELINE_STAGE_2_VERTEX_SHADER_BIT | VK_PIPELINE_STAGE_2_FRAGMENT_SHADER_BIT;

    private struct Slot
    {
        public uint Generation;
        public int Index;
    }

    private struct State
    {
        // The last write or change of layout in this recording, and the stages that can already see it
        public VkPipelineStageFlags2 WriteStages;
        public VkAccessFlags2 WriteAccess;
        public VkPipelineStageFlags2 VisibleStages;

        // In a pass, the stages whose writes follow all that was before the pass
        public VkPipelineStageFlags2 OrderedStages;

        // The stages that read the resource. A write keeps them, because its own command may read the resource too.
        public VkPipelineStageFlags2 ReadStages;

        public VkImageLayout Layout;
        public bool IsModified;

        // The batch of barriers with the last change of layout
        public uint TransitionBatch;

        // The last pass whose draws used the resource, and how
        public PassUse PassUse;
        public uint Pass;
    }

    private struct Entry
    {
        public int Id;
        public GraphicsObject? Owner;
        public TrackedImage? Image;
        public bool IsReadByHost;
        public bool HasImageWrite;
        public bool IsInModified;
        public State State;

        // Rented, one state per subresource, once they are not all in the same state
        public State[]? Subresources;
    }

    private Slot[] _slots = [];
    private Entry[] _entries = new Entry[32];
    private int _entryCount;
    private uint _generation = 1;

    // The entries with something that the next pass may read. There is always room for all of them.
    private int[] _modified = new int[32];
    private int _modifiedCount;
    private uint _batch = 1;
    private readonly List<Texture> _guardedTextures = new();
    private bool _isBoundaryRecorded;
    private bool _isBoundaryPending;

    /// <summary>
    /// The barriers to record before the next command.
    /// </summary>
    public readonly BarrierBatch Barriers = new();

    /// <summary>
    /// Changes each time a resource is written or moved: what was checked before for the same value does not have to be checked again.
    /// </summary>
    public uint Version { get; private set; } = 1;

    /// <summary>
    /// The number of the current rendering pass, or of the next one.
    /// </summary>
    public uint Pass { get; private set; } = 1;

    /// <summary>
    /// True during a rendering pass. It becomes false when a barrier is needed: the caller must then end the pass before it records the barriers.
    /// </summary>
    public bool IsInPass { get; private set; }

    public int ResourceCount => _entryCount;

    /// <summary>
    /// The count of object ids, of resources and of <see cref="GuardedTextures"/> for which there is room.
    /// </summary>
    public (int IdCount, int ResourceCount, int GuardedTextureCount) Capacity => (_slots.Length, _entries.Length, _guardedTextures.Capacity);

    public void EnsureCapacity(int idCount, int resourceCount, int guardedTextureCount)
    {
        if (_slots.Length < idCount) Array.Resize(ref _slots, idCount);
        if (_entries.Length < resourceCount)
        {
            Array.Resize(ref _entries, resourceCount);
            Array.Resize(ref _modified, resourceCount);
        }
        _guardedTextures.EnsureCapacity(guardedTextureCount);
    }

    /// <summary>
    /// True for the recording of a command buffer, and false for the ones of the device itself.
    /// </summary>
    public bool IsCommandBuffer { get; set; }

    /// <summary>
    /// The external textures and the images of swapchains used by the recording: a submission must check that it can use them.
    /// </summary>
    public ReadOnlySpan<Texture> GuardedTextures => CollectionsMarshal.AsSpan(_guardedTextures);

    public void BeginPass()
    {
        Debug.Assert(!IsInPass && Barriers.IsEmpty);
        IsInPass = true;
    }

    public void EndPass()
    {
        if (!IsInPass) return;
        IsInPass = false;
        Pass++;
    }

    /// <summary>
    /// Keeps an object alive as long as the recording.
    /// </summary>
    public void Retain(GraphicsDeviceObject value) => GetEntry(value.Id, value, (value as Texture)?.Tracking);

    public void UseBuffer(int id, GraphicsObject? owner, in ResourceAccess access)
    {
        ref var entry = ref GetEntry(id, owner);
        if (Update(ref entry.State, access with { Layout = VK_IMAGE_LAYOUT_UNDEFINED }, out var sourceStages, out var sourceAccess))
        {
            Barriers.AddMemory(sourceStages, sourceAccess, access.Stages, GetDestinationAccess(access));
        }
        if (access.IsWrite) AddModified(ref entry);
    }

    /// <summary>
    /// Says that the CPU reads the buffer once the recording is completed.
    /// </summary>
    public void SetReadByHost(int id, GraphicsObject? owner) => GetEntry(id, owner).IsReadByHost = true;

    /// <summary>
    /// Checks whether a command writes to a texture. A change of its layout is not a write.
    /// </summary>
    public bool HasWritten(Texture texture)
    {
        if (texture.Id >= _slots.Length) return false;
        ref readonly var slot = ref _slots[texture.Id];
        return slot.Generation == _generation && _entries[slot.Index].HasImageWrite;
    }

    public void UseImage(TrackedImage image, GraphicsObject? owner, in SubresourceRange range, in ResourceAccess access)
    {
        ref var entry = ref GetEntry(image.Id, owner, image);
        if (access.IsWrite) entry.HasImageWrite = true;
        if (image.IsRestingForShaders && (access.IsWrite || access.Layout != image.RestingLayout)) AddModified(ref entry);
        var isWhole = range.MipLevels == image.MipLevels && range.Layers == image.Layers;
        if (entry.Subresources is null)
        {
            if (isWhole)
            {
                UseImage(ref entry.State, image, range, access);
                return;
            }

            var count = (int)(image.MipLevels * image.Layers);
            entry.Subresources = ArrayPool<State>.Shared.Rent(count);
            entry.Subresources.AsSpan(0, count).Fill(entry.State);
        }

        // The neighbors in the same state share a barrier
        var states = entry.Subresources;
        for (var mip = range.BaseMipLevel; mip < range.BaseMipLevel + range.MipLevels; mip++)
        {
            for (var layer = range.BaseLayer; layer < range.BaseLayer + range.Layers;)
            {
                var first = mip * image.Layers + layer;
                var layerCount = CountSameStates(states, first, range.BaseLayer + range.Layers - layer);
                ref var state = ref states[first];
                UseImage(ref state, image, new SubresourceRange(mip, 1, layer, layerCount), access);
                states.AsSpan((int)first + 1, (int)layerCount - 1).Fill(state);
                layer += layerCount;
            }
        }
    }

    /// <summary>
    /// Declares an image that was never used: its content is undefined, and it goes to its resting layout at the end of the recording.
    /// </summary>
    public void AddNewImage(TrackedImage image, GraphicsObject? owner)
    {
        ref var entry = ref GetEntry(image.Id, owner, image);
        entry.State = new State { Layout = VK_IMAGE_LAYOUT_UNDEFINED, IsModified = true };
    }

    /// <summary>
    /// Adds the barriers that make all the earlier writes visible to the draws of the next pass, once its targets and the resources of its first draw are declared. Without
    /// it, the pass would have to end each time that a draw reads something else that was written before.
    /// </summary>
    public void PreparePass()
    {
        Debug.Assert(!IsInPass);
        var remainingCount = 0;
        for (var i = 0; i < _modifiedCount; i++)
        {
            var index = _modified[i];
            ref var entry = ref _entries[index];
            var isDone = true;
            var image = entry.Image;
            if (entry.IsReadByHost)
            {
                // A staging buffer
            }
            else if (entry.Subresources is not { } states)
            {
                isDone = PreparePass(ref entry.State, image, image is null ? default : new SubresourceRange(0, image.MipLevels, 0, image.Layers));
            }
            else
            {
                for (var mip = 0u; mip < image!.MipLevels; mip++)
                {
                    for (var layer = 0u; layer < image.Layers;)
                    {
                        var first = mip * image.Layers + layer;
                        var layerCount = CountSameStates(states, first, image.Layers - layer);
                        ref var state = ref states[first];
                        isDone &= PreparePass(ref state, image, new SubresourceRange(mip, 1, layer, layerCount));
                        states.AsSpan((int)first + 1, (int)layerCount - 1).Fill(state);
                        layer += layerCount;
                    }
                }
            }

            entry.IsInModified = !isDone;
            if (!isDone) _modified[remainingCount++] = index;
        }
        _modifiedCount = remainingCount;
    }

    /// <summary>
    /// Must be called when <see cref="Barriers"/> have been recorded.
    /// </summary>
    public void ClearBarriers()
    {
        _batch++;
        Barriers.Clear();
        _isBoundaryRecorded |= _isBoundaryPending;
        _isBoundaryPending = false;
    }

    /// <summary>
    /// Ends the recording: adds the barriers that give back each resource as the other recordings expect it.
    /// </summary>
    public void Finish()
    {
        Debug.Assert(!IsInPass);
        for (var i = 0; i < _entryCount; i++)
        {
            ref var entry = ref _entries[i];
            var image = entry.Image;
            if (entry.Subresources is not { } states)
            {
                Finish(entry.State, image, image is null ? default : new SubresourceRange(0, image.MipLevels, 0, image.Layers), entry.IsReadByHost);
                continue;
            }

            for (var mip = 0u; mip < image!.MipLevels; mip++)
            {
                for (var layer = 0u; layer < image.Layers;)
                {
                    var first = mip * image.Layers + layer;
                    var layerCount = CountSameStates(states, first, image.Layers - layer);
                    Finish(states[first], image, new SubresourceRange(mip, 1, layer, layerCount), false);
                    layer += layerCount;
                }
            }
        }
    }

    /// <summary>
    /// Forgets the resources and releases them.
    /// </summary>
    public void Reset()
    {
        for (var i = 0; i < _entryCount; i++)
        {
            ref var entry = ref _entries[i];
            if (entry.Subresources is not null) ArrayPool<State>.Shared.Return(entry.Subresources);
            var owner = entry.Owner;
            entry = default;
            owner?.ReleaseReference();
        }

        _guardedTextures.Clear();
        IsCommandBuffer = false;
        _entryCount = 0;
        _modifiedCount = 0;
        _batch++;
        if (++_generation == 0)
        {
            Array.Clear(_slots);
            _generation = 1;
        }
        Barriers.Clear();
        _isBoundaryRecorded = false;
        _isBoundaryPending = false;
        IsInPass = false;
        Version++;
        Pass++;
    }

    /// <summary>
    /// Says whether the recording uses an image of a retired swapchain: Vulkan can then only reset the command buffer.
    /// </summary>
    public bool HasRetiredImage()
    {
        foreach (var texture in _guardedTextures)
        {
            if (texture.Tracking!.IsRetired) return true;
        }
        return false;
    }

    public static void ThrowRetired() => throw new ObjectDisposedException(nameof(Texture), "The image belongs to a swapchain that is resized or disposed.");

    private ref Entry GetEntry(int id, GraphicsObject? owner, TrackedImage? image = null)
    {
        if (image is { IsRetired: true }) ThrowRetired();
        if (id >= _slots.Length) EnsureCapacity(Math.Max(id + 1, Math.Max(64, _slots.Length * 2)), 0, 0);
        ref var slot = ref _slots[id];
        if (slot.Generation == _generation)
        {
            // A resource destroyed by another thread, while this one was about to use it, may have given its id to a new one
            ref var known = ref _entries[slot.Index];
            if (known.Owner != owner) throw new ObjectDisposedException(owner?.GetType().FullName);
            return ref known;
        }

        // First use in this recording
        owner?.AddReference();
        if (_entryCount == _entries.Length) EnsureCapacity(0, _entryCount * 2, 0);
        slot = new Slot { Generation = _generation, Index = _entryCount };
        ref var entry = ref _entries[_entryCount++];
        entry = new Entry { Id = id, Owner = owner, Image = image };
        if (image is not null)
        {
            entry.State.Layout = image.RestingLayout;
            if (IsCommandBuffer) image.IsRecorded = true;
            if (image.GuardedTexture is { } texture) _guardedTextures.Add(texture);
        }
        return ref entry;
    }

    private void AddModified(ref Entry entry)
    {
        if (entry.IsInModified) return;
        entry.IsInModified = true;
        _modified[_modifiedCount++] = _slots[entry.Id].Index;
    }

    // Returns false when the pass itself writes the resource: the next pass will have to see it
    private bool PreparePass(ref State state, TrackedImage? image, in SubresourceRange range)
    {
        if (!state.IsModified) return true;
        var isUsedByPass = state.Pass == Pass && state.PassUse != PassUse.None;
        if (isUsedByPass && state.PassUse != PassUse.Read) return false;

        var stages = image is null ? DrawStages : VK_PIPELINE_STAGE_2_FRAGMENT_SHADER_BIT;
        if (image is not null && state.Layout != image.RestingLayout)
        {
            AddTransition(image, range, state.Layout, image.RestingLayout, state.WriteStages | state.ReadStages, state.WriteAccess, stages, VK_ACCESS_2_MEMORY_READ_BIT);
            state.Layout = image.RestingLayout;
            state.TransitionBatch = _batch;
            state.WriteStages = stages;
            state.WriteAccess = 0;
            state.VisibleStages = stages;
            state.ReadStages = stages;
            Version++;
            return true;
        }

        var newStages = stages & ~state.VisibleStages;
        if (newStages == 0) return true;
        state.VisibleStages |= newStages;
        state.ReadStages |= newStages;
        if (image is not null && state.TransitionBatch == _batch)
        {
            Barriers.WidenImage(image.Image, range, newStages, VK_ACCESS_2_MEMORY_READ_BIT);
        }
        else
        {
            Barriers.AddMemory(state.WriteStages, state.WriteAccess, newStages, VK_ACCESS_2_MEMORY_READ_BIT);
        }
        return true;
    }

    private void UseImage(ref State state, TrackedImage image, in SubresourceRange range, in ResourceAccess access)
    {
        var oldLayout = state.Layout;
        if (state.TransitionBatch == _batch && oldLayout == access.Layout)
        {
            // The same command uses the image in another way: its transition is not recorded yet, and what is recorded with it cannot follow it
            var isNewUse = access.IsWrite || (access.Stages & ~state.VisibleStages) != 0;
            if (!isNewUse) return;

            Barriers.WidenImage(image.Image, range, access.Stages, GetDestinationAccess(access));
            state.WriteStages |= access.Stages;
            state.WriteAccess |= access.Writes;
            state.OrderedStages |= access.Stages;
            state.VisibleStages = state.WriteAccess != 0 ? 0 : state.VisibleStages | access.Stages;
            state.ReadStages |= access.Stages;
            if (access.PassUse != PassUse.None)
            {
                if (state.Pass != Pass || state.PassUse < access.PassUse) state.PassUse = access.PassUse;
                state.Pass = Pass;
            }
            Version++;
            return;
        }

        if (!Update(ref state, access, out var sourceStages, out var sourceAccess)) return;

        if (oldLayout == access.Layout)
        {
            Barriers.AddMemory(sourceStages, sourceAccess, access.Stages, GetDestinationAccess(access));
        }
        else
        {
            state.TransitionBatch = _batch;
            AddTransition(image, range, oldLayout, access.Layout, sourceStages, sourceAccess, access.Stages, GetDestinationAccess(access));
        }
    }

    // Moves a state to a new use. Returns true when a barrier is needed, from the given stages and accesses.
    private bool Update(ref State state, in ResourceAccess access, out VkPipelineStageFlags2 sourceStages, out VkAccessFlags2 sourceAccess)
    {
        sourceStages = 0;
        sourceAccess = 0;
        var passUse = state.Pass == Pass ? state.PassUse : PassUse.None;
        if (access.PassUse != PassUse.None && passUse != PassUse.None && (access.PassUse == PassUse.Attachment) != (passUse == PassUse.Attachment))
        {
            throw new GraphicsException("A texture cannot be used by a shader while it is a target of the current framebuffer.");
        }

        var changesLayout = state.Layout != access.Layout;
        var isWrite = access.IsWrite;
        var needsBarrier = false;
        if (isWrite && !changesLayout && access.PassUse == PassUse.StorageWrite && passUse == PassUse.StorageWrite && (access.Stages & ~state.OrderedStages) == 0)
        {
            // The draws of a pass are not ordered between them. But what a read of the pass has seen is not all that is written any more: a later read, even one that was already checked, needs a
            // barrier.
            state.WriteStages |= access.Stages;
            state.WriteAccess |= access.Writes;
            if (state.VisibleStages != 0)
            {
                state.VisibleStages = 0;
                Version++;
            }
            return false;
        }

        if (isWrite || changesLayout)
        {
            sourceStages = state.WriteStages | state.ReadStages;
            sourceAccess = state.WriteAccess;
            needsBarrier = changesLayout || sourceStages != 0;
            var isAfterBoundary = false;
            if (!state.IsModified && !_isBoundaryRecorded)
            {
                // Earlier recordings may still use the resource. The barriers recorded together are not ordered between them: this one waits for everything by itself.
                if (!_isBoundaryPending)
                {
                    _isBoundaryPending = true;
                    EndPass();
                    Barriers.AddMemory(AllCommands, 0, AllCommands, 0);
                }
                sourceStages = AllCommands;
                needsBarrier = true;
                isAfterBoundary = !changesLayout;
            }
            else if (sourceStages == 0 && !state.IsModified)
            {
                // A stage in common with the boundary, that this barrier must follow
                sourceStages = access.Stages;
            }

            if (needsBarrier) EndPass();

            // One draw can write the resource through two sets: their barriers are recorded together, and what follows must wait for both
            var isSameDraw = access.PassUse == PassUse.StorageWrite && state.PassUse == PassUse.StorageWrite && state.Pass == Pass && !changesLayout;
            state.OrderedStages = isAfterBoundary || !needsBarrier ? AnyStage : isSameDraw ? state.OrderedStages | access.Stages : access.Stages;
            state.WriteStages = isSameDraw ? state.WriteStages | access.Stages : access.Stages;
            state.WriteAccess = isSameDraw ? state.WriteAccess | access.Writes : access.Writes;
            state.Layout = access.Layout;
            state.IsModified = true;
            state.VisibleStages = isWrite ? 0 : access.Stages;
            state.ReadStages |= isWrite ? 0 : access.Stages;
            Version++;
        }
        else
        {
            if (state.IsModified && (access.Stages & ~state.VisibleStages) != 0)
            {
                sourceStages = state.WriteStages;
                sourceAccess = state.WriteAccess;
                state.VisibleStages |= access.Stages;
                needsBarrier = true;
            }
            state.ReadStages |= access.Stages;
        }

        if (needsBarrier) EndPass();

        if (access.PassUse != PassUse.None)
        {
            // Read after the break: the draw belongs to the next pass when this one had to end
            state.PassUse = state.Pass == Pass && state.PassUse > access.PassUse ? state.PassUse : access.PassUse;
            state.Pass = Pass;
        }
        return needsBarrier;
    }

    // The reads of a stage are all made visible at once, so that one mask of stages is enough to know what a later read or write needs
    private static VkAccessFlags2 GetDestinationAccess(in ResourceAccess access) => access.Writes | VK_ACCESS_2_MEMORY_READ_BIT;

    private void Finish(in State state, TrackedImage? image, in SubresourceRange range, bool isReadByHost)
    {
        if (!state.IsModified) return;

        var sourceStages = state.WriteStages | state.ReadStages;
        if (image is not null && state.Layout != image.RestingLayout)
        {
            AddTransition(image, range, state.Layout, image.RestingLayout, sourceStages, state.WriteAccess, AllCommands, AllAccess);
        }
        else if (sourceStages != 0)
        {
            Barriers.AddMemory(sourceStages, state.WriteAccess,
                isReadByHost ? AllCommands | VK_PIPELINE_STAGE_2_HOST_BIT : AllCommands,
                isReadByHost ? AllAccess | VK_ACCESS_2_HOST_READ_BIT : AllAccess);
        }
    }

    private void AddTransition(TrackedImage image, in SubresourceRange range, VkImageLayout oldLayout, VkImageLayout newLayout,
        VkPipelineStageFlags2 sourceStages, VkAccessFlags2 sourceAccess, VkPipelineStageFlags2 destinationStages, VkAccessFlags2 destinationAccess)
    {
        Barriers.AddImage(new VkImageMemoryBarrier2
        {
            srcStageMask = sourceStages,
            srcAccessMask = sourceAccess,
            dstStageMask = destinationStages,
            dstAccessMask = destinationAccess,
            oldLayout = oldLayout,
            newLayout = newLayout,
            srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
            dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
            image = image.Image,
            subresourceRange = new VkImageSubresourceRange
            {
                aspectMask = image.Aspect,
                baseMipLevel = range.BaseMipLevel,
                levelCount = range.MipLevels,
                baseArrayLayer = range.BaseLayer,
                layerCount = range.Layers
            }
        });
    }

    private static uint CountSameStates(State[] states, uint first, uint maximum)
    {
        ref readonly var state = ref states[first];
        var count = 1u;
        while (count < maximum && AreSame(state, states[first + count])) count++;
        return count;
    }

    private static bool AreSame(in State left, in State right)
        => left.Layout == right.Layout && left.WriteStages == right.WriteStages && left.WriteAccess == right.WriteAccess && left.VisibleStages == right.VisibleStages
           && left.OrderedStages == right.OrderedStages && left.ReadStages == right.ReadStages && left.IsModified == right.IsModified && left.PassUse == right.PassUse && left.Pass == right.Pass
           && left.TransitionBatch == right.TransitionBatch;
}
