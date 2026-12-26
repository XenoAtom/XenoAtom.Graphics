// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

// The native commands. A rendering pass begins with the first draw that needs one, and ends as soon as a command cannot be in it: a transfer, a dispatch or a barrier.
public sealed unsafe partial class CommandBuffer
{
    private const int MaxViewports = 16;

    // What is bound for the draws, or for the dispatches
    private sealed class BindPoint(VkPipelineBindPoint kind)
    {
        public readonly VkPipelineBindPoint Kind = kind;
        public Pipeline? Pipeline;
        public bool IsPipelineDirty;

        // True once all that the pipeline needs was found: only another pipeline can unbind something
        public bool IsComplete;
        public SetSlot[] Slots = CreateSlots(4);

        public void EnsureSlots(int count)
        {
            if (Slots.Length >= count) return;
            Slots = [.. Slots, .. CreateSlots(count - Slots.Length)];
            EnsureCapacity(Slots[0].TransientUses.Items.Length, Slots[0].DynamicOffsets.Length);
        }

        // All the slots have room for the largest set. If each one had its own length, a later recording that binds the same sets in other slots would allocate again.
        public void EnsureCapacity(int transientUseCount, int dynamicOffsetCount)
        {
            foreach (ref var slot in Slots.AsSpan())
            {
                // What is bound keeps the previous array
                if (slot.TransientUses.Items.Length < transientUseCount) slot.TransientUses = new TransientUses(transientUseCount);
                if (slot.DynamicOffsets.Length < dynamicOffsetCount) Array.Resize(ref slot.DynamicOffsets, dynamicOffsetCount);
            }
        }

        private static SetSlot[] CreateSlots(int count)
        {
            var slots = new SetSlot[count];
            foreach (ref var slot in slots.AsSpan())
            {
                slot.TransientUses = new TransientUses(0);
                slot.DynamicOffsets = [];
            }
            return slots;
        }

        public void Clear()
        {
            Pipeline = null;
            IsPipelineDirty = false;
            IsComplete = false;
            foreach (ref var slot in Slots.AsSpan())
            {
                slot.Unbind();
                slot.TransientUses.Clear();
            }
        }
    }

    // An array for the uses of transient resources
    private struct TransientUses(int length)
    {
        public readonly ResourceUse[] Items = length == 0 ? [] : new ResourceUse[length];

        // Only the first places were written since the last clear, which would take a long time for the whole array when a set is very large
        public int WrittenCount;

        public void Clear()
        {
            Array.Clear(Items, 0, WrittenCount);
            WrittenCount = 0;
        }
    }

    private struct SetSlot
    {
        // What is bound, or null
        public ResourceLayout? Layout;
        public VkDescriptorSet DescriptorSet;
        public ResourceUses Uses;

        // The set, when it is not a transient one
        public ResourceSet? Set;
        public uint[] DynamicOffsets;
        public bool IsDirty;

        // The version of the resources for which the reads of the set need no barrier
        public uint CheckedVersion;

        // Reused by the transient resources of the slot
        public TransientUses TransientUses;

        public void Bind(ResourceLayout layout, VkDescriptorSet descriptorSet, in ResourceUses uses, ResourceSet? set)
        {
            Layout = layout;
            DescriptorSet = descriptorSet;
            Uses = uses;
            Set = set;
            CheckedVersion = 0;
        }

        public void Unbind()
        {
            Layout = null;
            Uses = default;
            Set = null;
            IsDirty = false;
        }
    }

    private struct VertexBufferSlot
    {
        public DeviceBuffer? Buffer;
        public uint Offset;
    }

    private struct PendingClear
    {
        public bool IsSet;
        public VkClearValue Value;
    }

    private CommandRecording? _recording;
    private VkCommandBuffer _cb;

    private readonly BindPoint _graphics = new(VK_PIPELINE_BIND_POINT_GRAPHICS);
    private readonly BindPoint _compute = new(VK_PIPELINE_BIND_POINT_COMPUTE);

    // Where the uses of transient resources are collected, before a slot takes them
    private TransientUses _collectedUses = new(0);
    private DescriptorData[] _descriptorData = [];

    private VertexBufferSlot[] _vertexBuffers = new VertexBufferSlot[4];
    private DeviceBuffer? _indexBuffer;
    private IndexFormat _indexFormat;
    private uint _indexBufferOffset;
    private ulong _indexBufferEnd;
    private bool _areInputsDirty;

    // The versions of the resources for which the vertex buffers and the index buffer need no barrier
    private uint _inputsCheckedVersion;
    private uint _indexCheckedVersion;

    private Framebuffer? _framebuffer;
    private bool _isOutputChecked;
    private bool _isRendering;
    private PendingClear[] _clears = new PendingClear[4];
    private bool _hasPendingClears;

    // The pixels that the passes load, clear, draw and store
    private VkRect2D _renderArea;
    private bool _isRenderAreaFull;

    private readonly VkViewport[] _viewports = new VkViewport[MaxViewports];
    private readonly VkRect2D[] _scissors = new VkRect2D[MaxViewports];
    private int _viewportCount;
    private bool _areViewportsDirty;
    private bool _areScissorsDirty;

    // The last version for which the images of the recording were checked
    private int _retiredImagesVersion;

    /// <summary>
    /// Gets the recording that a submission must execute.
    /// </summary>
    internal CommandRecording GetRecordingToSubmit(GraphicsDevice device)
    {
        ThrowIfDisposed();
        if (Device != device) throw new GraphicsException("A command buffer can be submitted only to the device that created it.");
        if (State != CommandBufferState.Recorded) throw new GraphicsException($"{nameof(CommandBuffer)}.{nameof(End)} must be called before the submission.");
        return _recording!;
    }

    /// <summary>
    /// Checks whether a command of the current recording writes to a texture.
    /// </summary>
    internal bool HasWritten(Texture texture) => _recording!.Resources.HasWritten(texture);

    internal override void DestroyNative() => ReleaseRecording();

    private protected override void SetNativeName(string name)
    {
        if (_recording is not null) Device.SetNativeName(VK_OBJECT_TYPE_COMMAND_BUFFER, Handle, name);
    }

    private void ReleaseRecording()
    {
        // The pending submissions have their own references
        _recording?.Release();
        _recording = null;
        _cb = default;
        State = CommandBufferState.Ready;

        _graphics.Clear();
        _compute.Clear();
        Array.Clear(_vertexBuffers);
        _collectedUses.Clear();
        _indexBuffer = null;
        _framebuffer = null;
        _isRendering = false;
        ForgetClears();
    }

    private void BeginCore(CommandBufferBeginFlags flags)
    {
        ReleaseRecording();
        _recording = Device.RentRecording(flags);
        _recording.Resources.IsCommandBuffer = true;
        _retiredImagesVersion = Device.RetiredImagesVersion;
        _cb = _recording.CommandBuffer;
        State = CommandBufferState.Recording;
        if (Name is { } name && Device.Adapter.Manager.IsDebugEnabled) SetNativeName(name);
    }

    private void EndCore()
    {
        try
        {
            EndPass();
            _recording!.End();
            State = CommandBufferState.Recorded;
        }
        catch
        {
            // Vulkan can only reset it
            ReleaseRecording();
            throw;
        }
    }

    private void SetPipelineCore(Pipeline pipeline)
    {
        var point = pipeline.IsComputePipeline ? _compute : _graphics;
        var previous = point.Pipeline;
        if (previous == pipeline) return;

        _recording!.Resources.Retain(pipeline);
        point.Pipeline = pipeline;
        point.IsPipelineDirty = true;
        point.IsComplete = false;
        if (!pipeline.IsComputePipeline)
        {
            _isOutputChecked = false;
            _areInputsDirty = true;
            _areScissorsDirty |= previous is null || previous.ScissorTestEnabled != pipeline.ScissorTestEnabled;
        }

        // Vulkan keeps the sets until the first layout that differs, or none when the push constants differ. After it, they must be bound again.
        var layouts = pipeline.ResourceLayouts;
        point.EnsureSlots(layouts.Length);
        var isDisturbed = previous is null || !previous.PushConstantRanges.AsSpan().SequenceEqual(pipeline.PushConstantRanges);
        for (var i = 0; i < point.Slots.Length; i++)
        {
            ref var slot = ref point.Slots[i];
            var layout = i < layouts.Length ? layouts[i] : null;
            isDisturbed = isDisturbed || layout is null || i >= previous!.ResourceLayouts.Length || !layout.IsCompatibleWith(previous.ResourceLayouts[i]);
            if (!isDisturbed || slot.Layout is null) continue;

            if (layout is not null && layout.IsCompatibleWith(slot.Layout))
            {
                slot.IsDirty = true;
            }
            else
            {
                slot.Unbind();
            }
        }
    }

    private void SetResourceSet(BindPoint point, uint index, ResourceSet set, ReadOnlySpan<uint> dynamicOffsets)
    {
        var layout = set.Layout;
        if (!layout.IsCompatibleWith(GetExpectedLayout(point, index)))
        {
            throw new GraphicsException($"Failed to bind ResourceSet to slot {index}. Its ResourceLayout does not have the same elements as the one expected by the active Pipeline.");
        }
        if (dynamicOffsets.Length != layout.DynamicBufferCount)
        {
            throw new GraphicsException(
                $"A dynamic offset must be provided for each resource that specifies {nameof(ResourceLayoutElementOptions)}.{nameof(ResourceLayoutElementOptions.DynamicBinding)}. " +
                $"{layout.DynamicBufferCount} offsets were expected, but {dynamicOffsets.Length} were provided.");
        }
        if (dynamicOffsets.Length > 0) ValidateDynamicOffsets(set, dynamicOffsets);

        ref var slot = ref point.Slots[index];
        if (slot.Set == set && dynamicOffsets.SequenceEqual(slot.DynamicOffsets.AsSpan(0, dynamicOffsets.Length))) return;

        if (slot.Set != set)
        {
            _recording!.Resources.Retain(set);
            slot.Bind(layout, set.VkDescriptorSet, set.Uses, set);
        }
        slot.IsDirty = true;
        if (dynamicOffsets.Length > 0) dynamicOffsets.CopyTo(GetDynamicOffsets(ref slot, dynamicOffsets.Length));
    }

    private void SetResources(BindPoint point, uint index, ReadOnlySpan<BindableResource> resources)
    {
        var recording = _recording!;
        var layout = GetExpectedLayout(point, index);
        ValidationHelpers.ValidateResources(Device, layout, resources, recording.Generation);

        recording.Resources.Retain(layout);
        foreach (ref readonly var resource in resources)
        {
            if (resource.Resource is { } used) recording.Resources.Retain(used);
        }

        EnsureTransientUses(resources.Length);
        if (_descriptorData.Length < resources.Length) _descriptorData = new DescriptorData[resources.Length];
        _collectedUses.WrittenCount = Math.Max(_collectedUses.WrittenCount, resources.Length);
        ResourceUse.Collect(layout, resources, _descriptorData, _collectedUses.Items, out var readCount, out var useCount);

        var descriptorSet = recording.AllocateDescriptorSet(layout);
        fixed (DescriptorData* data = _descriptorData) layout.UpdateSet(descriptorSet, resources, data);

        // The slot keeps its previous resources when something fails before
        ref var slot = ref point.Slots[index];
        (slot.TransientUses, _collectedUses) = (_collectedUses, slot.TransientUses);
        slot.Bind(layout, descriptorSet, new ResourceUses(slot.TransientUses.Items, readCount, useCount), null);
        slot.IsDirty = true;

        // The offsets are already in the descriptors
        if (layout.DynamicBufferCount > 0) GetDynamicOffsets(ref slot, layout.DynamicBufferCount).Clear();
    }

    private ResourceLayout GetExpectedLayout(BindPoint point, uint index)
    {
        var pipeline = point.Pipeline ?? throw new GraphicsException($"A {(point == _compute ? "compute" : "graphics")} Pipeline must be active before a ResourceSet can be set.");
        if (index >= pipeline.ResourceLayouts.Length)
        {
            throw new GraphicsException($"Failed to bind ResourceSet to slot {index}. The active Pipeline only contains {pipeline.ResourceLayouts.Length} ResourceLayouts.");
        }
        return pipeline.ResourceLayouts[index];
    }

    // The slots exchange their arrays with the one of the collected uses, so all of them grow together
    private void EnsureTransientUses(int count)
    {
        if (_collectedUses.Items.Length >= count) return;
        var length = Math.Max(count, _collectedUses.Items.Length * 2);
        _graphics.EnsureCapacity(length, 0);
        _compute.EnsureCapacity(length, 0);
        _collectedUses = new TransientUses(length);
    }

    private Span<uint> GetDynamicOffsets(ref SetSlot slot, int count)
    {
        if (slot.DynamicOffsets.Length < count)
        {
            _graphics.EnsureCapacity(0, count);
            _compute.EnsureCapacity(0, count);
        }
        return slot.DynamicOffsets.AsSpan(0, count);
    }

    private TransientBufferRange AllocateTransientCore(uint size, out byte* data) => _recording!.AllocateTransient(size, out data);

    private DeviceBuffer GetTransientBuffer(in TransientBufferRange range)
    {
        if (range.Buffer is null || range.Generation != _recording!.Generation)
        {
            throw new GraphicsException($"A {nameof(TransientBufferRange)} can be used only by the recording that allocated it.");
        }
        return range.Buffer;
    }

    private void ValidateDynamicOffsets(ResourceSet set, ReadOnlySpan<uint> dynamicOffsets)
    {
        var layout = set.Layout;
        var next = 0;
        for (var i = 0; i < layout.Elements.Length; i++)
        {
            if (!layout.IsDynamic(i)) continue;
            var alignment = layout.Elements[i].Kind == ResourceKind.UniformBuffer ? Device.UniformBufferMinOffsetAlignment : Device.StructuredBufferMinOffsetAlignment;
            var resource = set.GetResource(i);
            var offset = (ulong)resource.Offset + dynamicOffsets[next++];
            if (offset % alignment != 0)
            {
                throw new GraphicsException(
                    $"The effective offset of the buffer in slot {i} does not meet the alignment requirements of this device. The offset must be a multiple of {alignment}, but it is {offset}");
            }

            var buffer = (DeviceBuffer)resource.Resource!;
            if (offset + resource.SizeInBytes > buffer.SizeInBytes)
            {
                throw new GraphicsException($"The {resource.SizeInBytes} bytes bound to the slot {i}, at the effective offset {offset}, are not in their buffer of {buffer.SizeInBytes} bytes.");
            }
        }
    }

    private void SetVertexBufferCore(uint index, DeviceBuffer buffer, uint offset)
    {
        if (index >= _vertexBuffers.Length) Array.Resize(ref _vertexBuffers, Math.Max((int)index + 1, _vertexBuffers.Length * 2));
        ref var slot = ref _vertexBuffers[index];
        if (slot.Buffer == buffer && slot.Offset == offset) return;

        _recording!.Resources.Retain(buffer);
        slot = new VertexBufferSlot { Buffer = buffer, Offset = offset };
        _areInputsDirty = true;
        var vkBuffer = buffer.VkBuffer;
        VkDeviceSize vkOffset = offset;
        vkCmdBindVertexBuffers(_cb, index, 1, &vkBuffer, &vkOffset);
    }

    private void SetIndexBufferCore(DeviceBuffer buffer, IndexFormat format, uint offset, ulong end)
    {
        _indexBufferEnd = end;
        if (_indexBuffer == buffer && _indexFormat == format && _indexBufferOffset == offset) return;

        _recording!.Resources.Retain(buffer);
        _indexBuffer = buffer;
        _indexFormat = format;
        _indexBufferOffset = offset;
        _indexCheckedVersion = 0;
        vkCmdBindIndexBuffer(_cb, buffer.VkBuffer, offset, VkFormats.VdToVkIndexFormat(format));
    }

    private void SetFramebufferCore(Framebuffer framebuffer)
    {
        if (_framebuffer == framebuffer)
        {
            SetRenderAreaCore(GetFullRect(framebuffer));
            return;
        }

        EndPass();
        _recording!.Resources.Retain(framebuffer);
        _framebuffer = framebuffer;
        (_renderArea, _isRenderAreaFull) = (GetFullRect(framebuffer), true);
        _isOutputChecked = false;
        if (_clears.Length < framebuffer.AttachmentCount) _clears = new PendingClear[framebuffer.AttachmentCount];
        SetFullViewportsCore(framebuffer);
        SetFullScissorRectsCore(framebuffer);
    }

    private void SetRenderAreaCore(uint x, uint y, uint width, uint height) => SetRenderAreaCore(new VkRect2D((int)x, (int)y, width, height));

    private void SetRenderAreaCore(VkRect2D area)
    {
        if (area == _renderArea) return;

        // The clears that wait are for the area before
        EndPass();
        (_renderArea, _isRenderAreaFull) = (area, area == GetFullRect(_framebuffer!));
        _areScissorsDirty = true;
    }

    private void SetFullViewportsCore(Framebuffer framebuffer)
    {
        _viewportCount = (Device.Features & GraphicsFeatures.MultipleViewports) != 0 ? Math.Clamp(framebuffer.ColorTargets.Length, 1, MaxViewports) : 1;
        var viewport = new Viewport(0, 0, framebuffer.Width, framebuffer.Height, 0, 1);
        for (var i = 0u; i < _viewportCount; i++) SetViewportCore(i, viewport);

        // Their count is the same
        _areScissorsDirty = true;
    }

    private void SetViewportCore(uint index, in Viewport viewport)
    {
        if (!UseViewport(index)) return;

        // A negative height inverts the Y axis
        var isInverted = Device.IsClipSpaceYInverted;
        _viewports[index] = new VkViewport
        {
            x = viewport.X,
            y = isInverted ? viewport.Y : viewport.Y + viewport.Height,
            width = viewport.Width,
            height = isInverted ? viewport.Height : -viewport.Height,
            minDepth = viewport.MinDepth,
            maxDepth = viewport.MaxDepth
        };
        _areViewportsDirty = true;
    }

    private void SetFullScissorRectsCore(Framebuffer framebuffer) => SetScissors(0, MaxViewports, GetFullRect(framebuffer));

    private void SetScissorRectCore(uint index, uint x, uint y, uint width, uint height)
    {
        if (!UseViewport(index)) return;
        SetScissors((int)index, 1, new VkRect2D { offset = new VkOffset2D((int)x, (int)y), extent = new VkExtent2D(width, height) });
    }

    private void SetScissors(int first, int count, VkRect2D rectangle)
    {
        _scissors.AsSpan(first, count).Fill(rectangle);
        _areScissorsDirty = true;
    }

    // There are as many viewports as scissor rectangles. The new ones cover the framebuffer.
    private bool UseViewport(uint index)
    {
        if (index < _viewportCount) return true;
        if ((Device.Features & GraphicsFeatures.MultipleViewports) == 0) return false;

        var first = _viewportCount;
        _viewportCount = (int)index + 1;
        var viewport = new Viewport(0, 0, _framebuffer!.Width, _framebuffer.Height, 0, 1);
        for (var i = first; i < index; i++) SetViewportCore((uint)i, viewport);
        SetViewportCore(index, viewport);
        _areScissorsDirty = true;
        return true;
    }

    private static VkRect2D GetFullRect(Framebuffer framebuffer) => new() { extent = new VkExtent2D(framebuffer.Width, framebuffer.Height) };

    private void ClearColorTargetCore(uint index, RgbaFloat color)
    {
        var value = new VkClearValue { color = GetClearColor(color, _framebuffer!.ColorTargets[(int)index].Format) };
        ClearAttachment((int)index, VK_IMAGE_ASPECT_COLOR_BIT, value);
    }

    // Vulkan reads the value with the type of the target
    private static VkClearColorValue GetClearColor(RgbaFloat color, PixelFormat format)
    {
        var value = new VkClearColorValue();
        for (var i = 0; i < 4; i++)
        {
            var channel = color.ToVector4()[i];
            if (FormatHelpers.IsUnsignedIntegerFormat(format)) value.uint32[i] = (uint)channel;
            else if (FormatHelpers.IsSignedIntegerFormat(format)) value.int32[i] = (int)channel;
            else value.float32[i] = channel;
        }
        return value;
    }

    private void ClearDepthStencilCore(float depth, byte stencil)
    {
        var value = new VkClearValue { depthStencil = new VkClearDepthStencilValue { depth = depth, stencil = stencil } };
        var index = _framebuffer!.AttachmentCount - 1;
        ClearAttachment(index, _framebuffer.GetAttachment(index).Target.Tracking!.Aspect, value);
    }

    private void ClearAttachment(int index, VkImageAspectFlags aspect, in VkClearValue value)
    {
        if (!_isRendering)
        {
            // Done when the pass begins
            _clears[index] = new PendingClear { IsSet = true, Value = value };
            _hasPendingClears = true;
            return;
        }

        var clear = new VkClearAttachment { aspectMask = aspect, colorAttachment = (uint)index, clearValue = value };
        var rectangle = new VkClearRect { rect = _renderArea, layerCount = 1 };
        vkCmdClearAttachments(_cb, 1, &clear, 1, &rectangle);
    }

    private void ForgetClears()
    {
        if (!_hasPendingClears) return;
        Array.Clear(_clears);
        _hasPendingClears = false;
    }

    private void PrepareDraw(bool isIndexed, DeviceBuffer? indirectBuffer)
    {
        EnsureRecording();
        var pipeline = _graphics.Pipeline ?? throw new GraphicsException($"A graphics {nameof(Pipeline)} must be set in order to issue draw commands.");
        var framebuffer = _framebuffer ?? throw new GraphicsException($"A {nameof(Framebuffer)} must be set in order to issue draw commands.");
        if (!_isOutputChecked)
        {
            if (!pipeline.Outputs.Equals(framebuffer.OutputDescription))
            {
                throw new GraphicsException($"The {nameof(OutputDescription)} of the current graphics {nameof(Pipeline)} is not compatible with the current {nameof(Framebuffer)}.");
            }
            _isOutputChecked = true;
        }
        if (!_graphics.IsComplete) FindBindings(_graphics);

        try
        {
            // The targets are the first, so that their use by a shader is seen
            if (!_isRendering) UseAttachments();
            UseBindings(_graphics, isIndexed, indirectBuffer);
            if (_isRendering && !_recording!.Resources.IsInPass)
            {
                // Something needs a barrier: the draw goes to a new pass after it, and what was declared before the break belongs to this pass too
                vkCmdEndRendering(_cb);
                _isRendering = false;
                UseAttachments();
                UseBindings(_graphics, isIndexed, indirectBuffer);
            }
        }
        catch
        {
            // A part of the uses is declared, for a draw that does not exist
            ReleaseRecording();
            throw;
        }
        if (!_isRendering) BeginPass();

        BindPipelineAndSets(_graphics);
        if (_areViewportsDirty)
        {
            fixed (VkViewport* viewports = _viewports) vkCmdSetViewportWithCount(_cb, (uint)_viewportCount, viewports);
            _areViewportsDirty = false;
        }
        if (_areScissorsDirty)
        {
            FlushScissors(pipeline);
            _areScissorsDirty = false;
        }
    }

    private void FlushScissors(Pipeline pipeline)
    {
        if (pipeline.ScissorTestEnabled && _isRenderAreaFull)
        {
            fixed (VkRect2D* scissors = _scissors) vkCmdSetScissorWithCount(_cb, (uint)_viewportCount, scissors);
            return;
        }

        // Vulkan always has a scissor test, and nothing can be drawn outside of the render area
        var cut = stackalloc VkRect2D[MaxViewports];
        for (var i = 0; i < _viewportCount; i++) cut[i] = pipeline.ScissorTestEnabled ? Intersect(_scissors[i], _renderArea) : _renderArea;
        vkCmdSetScissorWithCount(_cb, (uint)_viewportCount, cut);
    }

    // The offsets are not negative, and the second rectangle is inside of a framebuffer.
    private static VkRect2D Intersect(in VkRect2D rectangle, in VkRect2D area)
    {
        long left = Math.Max(rectangle.offset.x, area.offset.x), top = Math.Max(rectangle.offset.y, area.offset.y);
        var right = Math.Min(rectangle.offset.x + (long)rectangle.extent.width, area.offset.x + (long)area.extent.width);
        var bottom = Math.Min(rectangle.offset.y + (long)rectangle.extent.height, area.offset.y + (long)area.extent.height);
        return left < right && top < bottom ? new VkRect2D((int)left, (int)top, (uint)(right - left), (uint)(bottom - top)) : new VkRect2D(area.offset, default);
    }

    private void PrepareDispatch(DeviceBuffer? indirectBuffer)
    {
        if (_compute.Pipeline is null) throw new GraphicsException($"A compute {nameof(Pipeline)} must be set in order to issue dispatch commands.");
        if (!_compute.IsComplete) FindBindings(_compute);

        try
        {
            // The shader may use a texture that is still to be cleared
            EndPass();
            UseBindings(_compute, isIndexed: false, indirectBuffer);
        }
        catch
        {
            ReleaseRecording();
            throw;
        }
        _recording!.FlushBarriers();
        BindPipelineAndSets(_compute);
    }

    // Checks that nothing is missing, before the uses are declared
    private void FindBindings(BindPoint point)
    {
        var pipeline = point.Pipeline!;
        for (var i = 0; i < pipeline.ResourceLayouts.Length; i++)
        {
            if (point.Slots[i].Layout is null && pipeline.ResourceLayouts[i].Elements.Length > 0) throw new GraphicsException($"The {nameof(Pipeline)} needs a {nameof(ResourceSet)} in the slot {i}.");
        }
        for (var i = 0; i < pipeline.VertexBufferCount; i++)
        {
            if (i >= _vertexBuffers.Length || _vertexBuffers[i].Buffer is null) throw new GraphicsException($"The {nameof(Pipeline)} needs a vertex buffer at the index {i}.");
        }
        point.IsComplete = true;
    }

    // Declares all that a draw or a dispatch uses. The reads are before the writes: otherwise, a read of what the same command writes would hide the write from the next commands.
    private void UseBindings(BindPoint point, bool isIndexed, DeviceBuffer? indirectBuffer)
    {
        var resources = _recording!.Resources;
        var isDraw = point == _graphics;
        var hasWrites = false;
        var slots = point.Slots.AsSpan(0, point.Pipeline!.ResourceLayouts.Length);
        for (var i = 0; i < slots.Length; i++)
        {
            ref var slot = ref slots[i];
            if (slot.Layout is null) continue;

            hasWrites |= slot.Uses.Writes.Length > 0;
            if (slot.CheckedVersion == resources.Version) continue;
            Use(resources, slot.Uses.Reads, isDraw);
            slot.CheckedVersion = resources.Version;
        }

        if (isDraw && (_areInputsDirty || _inputsCheckedVersion != resources.Version))
        {
            foreach (ref readonly var slot in _vertexBuffers.AsSpan(0, point.Pipeline.VertexBufferCount))
            {
                resources.UseBuffer(slot.Buffer!.Id, slot.Buffer, ResourceAccess.VertexInput);
            }
            _areInputsDirty = false;
            _inputsCheckedVersion = resources.Version;
        }
        if (isIndexed && _indexCheckedVersion != resources.Version)
        {
            resources.UseBuffer(_indexBuffer!.Id, _indexBuffer, ResourceAccess.IndexInput);
            _indexCheckedVersion = resources.Version;
        }

        if (indirectBuffer is not null) resources.UseBuffer(indirectBuffer.Id, indirectBuffer, ResourceAccess.Indirect);

        if (!hasWrites) return;
        foreach (ref readonly var slot in slots)
        {
            if (slot.Layout is not null) Use(resources, slot.Uses.Writes, isDraw);
        }
    }

    private static void Use(ResourceTracker resources, ReadOnlySpan<ResourceUse> uses, bool isDraw)
    {
        foreach (ref readonly var use in uses)
        {
            var access = isDraw ? use.Access : use.Access with { PassUse = PassUse.None };
            if (use.Image is null)
            {
                resources.UseBuffer(use.Resource.Id, use.Resource, access);
            }
            else
            {
                resources.UseImage(use.Image, use.Resource, use.Range, access);
            }
        }
    }

    private void BindPipelineAndSets(BindPoint point)
    {
        var pipeline = point.Pipeline!;
        if (point.IsPipelineDirty)
        {
            vkCmdBindPipeline(_cb, point.Kind, pipeline.VkPipeline);
            point.IsPipelineDirty = false;
        }

        for (var i = 0; i < pipeline.ResourceLayouts.Length; i++)
        {
            ref var slot = ref point.Slots[i];
            if (!slot.IsDirty || slot.Layout is null) continue;

            var set = slot.DescriptorSet;
            fixed (uint* offsets = slot.DynamicOffsets)
            {
                vkCmdBindDescriptorSets(_cb, point.Kind, pipeline.VkPipelineLayout, (uint)i, 1, &set, (uint)slot.Layout.DynamicBufferCount, offsets);
            }
            slot.IsDirty = false;
        }
    }

    private void UseAttachments()
    {
        var framebuffer = _framebuffer!;
        var colorCount = framebuffer.ColorTargets.Length;
        for (var i = 0; i < framebuffer.AttachmentCount; i++)
        {
            var attachment = framebuffer.GetAttachment(i);
            _recording!.Resources.UseImage(attachment.Target.Tracking!, attachment.Target, new SubresourceRange(attachment.MipLevel, 1, attachment.ArrayLayer, 1),
                i < colorCount ? ResourceAccess.ColorAttachment : ResourceAccess.DepthAttachment);
        }
    }

    private void BeginPass()
    {
        _recording!.Resources.PreparePass();
        _recording.FlushBarriers();

        var framebuffer = _framebuffer!;
        var colorCount = framebuffer.ColorTargets.Length;
        var attachments = stackalloc VkRenderingAttachmentInfo[framebuffer.AttachmentCount];
        for (var i = 0; i < framebuffer.AttachmentCount; i++)
        {
            ref readonly var clear = ref _clears[i];
            attachments[i] = new VkRenderingAttachmentInfo
            {
                imageView = framebuffer.GetView(i),
                imageLayout = i < colorCount ? ResourceAccess.ColorAttachment.Layout : ResourceAccess.DepthAttachment.Layout,
                loadOp = clear.IsSet ? VK_ATTACHMENT_LOAD_OP_CLEAR : VK_ATTACHMENT_LOAD_OP_LOAD,
                storeOp = VK_ATTACHMENT_STORE_OP_STORE,
                clearValue = clear.Value
            };
        }

        var info = new VkRenderingInfo
        {
            renderArea = _renderArea,
            layerCount = 1,
            colorAttachmentCount = (uint)colorCount,
            pColorAttachments = attachments
        };
        if (framebuffer.DepthTarget is { } depth)
        {
            info.pDepthAttachment = attachments + colorCount;
            if (FormatHelpers.IsStencilFormat(depth.Target.Format)) info.pStencilAttachment = attachments + colorCount;
        }
        vkCmdBeginRendering(_cb, &info);
        _isRendering = true;
        _recording.Resources.BeginPass();
        ForgetClears();
    }

    // Ends the pass. The clears that no draw has done yet need a pass of their own.
    private void EndPass()
    {
        if (_hasPendingClears && !_isRendering)
        {
            UseAttachments();
            BeginPass();
        }
        if (!_isRendering) return;

        vkCmdEndRendering(_cb);
        _isRendering = false;
        _recording!.Resources.EndPass();
    }

    // Ends the pass before a transfer command. The clears wait for the next draw, unless the command uses a target.
    private void LeavePass(Texture? texture, Texture? otherTexture = null)
    {
        if (_isRendering || (_hasPendingClears && ((texture is not null && _framebuffer!.Contains(texture)) || (otherTexture is not null && _framebuffer!.Contains(otherTexture)))))
        {
            EndPass();
        }
    }

    private void DrawCore(uint vertexCount, uint instanceCount, uint vertexStart, uint instanceStart)
        => vkCmdDraw(_cb, vertexCount, instanceCount, vertexStart, instanceStart);

    private void DrawIndexedCore(uint indexCount, uint instanceCount, uint indexStart, int vertexOffset, uint instanceStart)
        => vkCmdDrawIndexed(_cb, indexCount, instanceCount, indexStart, vertexOffset, instanceStart);

    private void DrawIndirectCore(DeviceBuffer buffer, uint offset, uint drawCount, uint stride) => vkCmdDrawIndirect(_cb, buffer.VkBuffer, offset, drawCount, stride);

    private void DrawIndexedIndirectCore(DeviceBuffer buffer, uint offset, uint drawCount, uint stride) => vkCmdDrawIndexedIndirect(_cb, buffer.VkBuffer, offset, drawCount, stride);

    private void DispatchCore(uint groupCountX, uint groupCountY, uint groupCountZ) => vkCmdDispatch(_cb, groupCountX, groupCountY, groupCountZ);

    private void DispatchIndirectCore(DeviceBuffer buffer, uint offset) => vkCmdDispatchIndirect(_cb, buffer.VkBuffer, offset);

    private void WriteTimestampCore(TimestampQueryPool pool, uint index, GraphicsPipelineStage stage)
    {
        var vkStage = VulkanUtil.ToVkPipelineStage(stage);
        if (stage == GraphicsPipelineStage.GeometryShader && (Device.Features & GraphicsFeatures.GeometryShader) == 0)
        {
            throw new GraphicsException($"{nameof(GraphicsPipelineStage)}.{stage} requires {nameof(GraphicsFeatures)}.{nameof(GraphicsFeatures.GeometryShader)}.");
        }

        // A query cannot be reset in a pass
        EndPass();
        _recording!.Resources.Retain(pool);
        vkCmdResetQueryPool(_cb, pool.VkQueryPool, index, 1);
        vkCmdWriteTimestamp2(_cb, vkStage, pool.VkQueryPool, index);
    }

    private void PushConstantCore(ShaderStages stages, ReadOnlySpan<byte> data, uint offset)
    {
        var pipeline = (stages == ShaderStages.Compute ? _compute : _graphics).Pipeline
            ?? throw new GraphicsException($"{nameof(SetPipeline)} must be called before {nameof(PushConstant)}.");
        pipeline.ThrowIfInvalidPushConstants(stages, offset, (uint)data.Length);
        fixed (byte* pData = data) vkCmdPushConstants(_cb, pipeline.VkPipelineLayout, VkFormats.VdToVkShaderStages(stages), offset, (uint)data.Length, pData);
    }

    // The names of the debug labels end with a zero
    private void PushDebugGroupCore(ReadOnlySpan<byte> name, in RgbaFloat color)
    {
        var begin = Device.Adapter.Manager.vkCmdBeginDebugUtilsLabelEXT;
        if (begin == default) return;
        fixed (byte* pName = name)
        {
            var label = GetLabel(pName, color);
            begin.Invoke(_cb, &label);
        }
    }

    private void PopDebugGroupCore()
    {
        var end = Device.Adapter.Manager.vkCmdEndDebugUtilsLabelEXT;
        if (end != default) end.Invoke(_cb);
    }

    private void InsertDebugMarkerCore(ReadOnlySpan<byte> name, in RgbaFloat color)
    {
        var insert = Device.Adapter.Manager.vkCmdInsertDebugUtilsLabelEXT;
        if (insert == default) return;
        fixed (byte* pName = name)
        {
            var label = GetLabel(pName, color);
            insert.Invoke(_cb, &label);
        }
    }

    private static VkDebugUtilsLabelEXT GetLabel(byte* name, in RgbaFloat color)
    {
        var label = new VkDebugUtilsLabelEXT { pLabelName = name };
        label.color[0] = color.R;
        label.color[1] = color.G;
        label.color[2] = color.B;
        label.color[3] = color.A;
        return label;
    }
}
