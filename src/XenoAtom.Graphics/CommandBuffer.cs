// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;

namespace XenoAtom.Graphics;

/// <summary>
/// Records commands for the GPU, submitted with <see cref="GraphicsDevice.Submit(CommandBuffer)"/>.
/// </summary>
/// <remarks>
/// <para>A recording is made of <see cref="Begin()"/>, the commands, then <see cref="End"/>. As soon as it is submitted, another recording can begin: there is no need to wait for the
/// GPU. A recording can also be submitted several times: see <see cref="CommandBufferBeginFlags"/>.</para>
/// <para>The commands see all that the previous ones wrote, in the same command buffer and in those submitted before: the library finds the barriers and the layouts. The only exception is
/// what the shaders of the draws write in a <see cref="ResourceKind.StructuredBufferReadWrite"/> or a <see cref="ResourceKind.TextureReadWrite"/>, which is not ordered between the draws
/// to the same framebuffer: see <see cref="InsertStorageBarrier"/>.</para>
/// <para>The resources can be disposed as soon as they are recorded: the recording keeps them alive.</para>
/// <para>One thread at a time can use a command buffer. Several threads can record with a command buffer each.</para>
/// </remarks>
public sealed partial class CommandBuffer : GraphicsDeviceObject
{
    internal CommandBuffer(GraphicsDevice device) : base(device)
    {
    }

    /// <summary>
    /// Gets the state of this command buffer.
    /// </summary>
    public CommandBufferState State { get; private set; }

    /// <summary>
    /// Gets the native <c>VkCommandBuffer</c> of the current recording, or 0. It is owned by the device, and is another one after the next <see cref="Begin()"/>.
    /// </summary>
    /// <remarks>
    /// The commands recorded with it must end with the state that they found: the pipelines, the bindings and the layouts are not read again by this command buffer.
    /// </remarks>
    public nint Handle => _recording?.CommandBuffer.Value.Handle ?? 0;

    /// <summary>
    /// Gets a token that says when nothing can execute the current recording any more. It can be read from <see cref="Begin()"/> until the next one, also after the submission.
    /// </summary>
    /// <exception cref="GraphicsException">There is no recording: <see cref="State"/> is <see cref="CommandBufferState.Ready"/>.</exception>
    public RecordingToken CurrentRecording
        => new(_recording ?? throw new GraphicsException($"There is no recording: {nameof(CommandBuffer)}.{nameof(Begin)} must be called before."));

    /// <summary>
    /// Begins a recording that can be submitted several times, once the previous submission is completed.
    /// </summary>
    /// <inheritdoc cref="Begin(CommandBufferBeginFlags)" path="/exception" />
    public void Begin() => Begin(CommandBufferBeginFlags.None);

    /// <summary>
    /// Begins a recording. The previous one is released, once the GPU has completed it.
    /// </summary>
    /// <param name="flags">How the recording will be submitted.</param>
    /// <exception cref="ArgumentException">The flags are unknown, or are both <see cref="CommandBufferBeginFlags.OneTime"/> and <see cref="CommandBufferBeginFlags.Simultaneous"/>.</exception>
    /// <exception cref="GraphicsException">A recording is not ended, or the driver failed.</exception>
    /// <exception cref="ObjectDisposedException">This command buffer or the device is disposed.</exception>
    public void Begin(CommandBufferBeginFlags flags)
    {
        ThrowIfDisposed();
        Device.ThrowIfDisposed();
        if (flags is not (CommandBufferBeginFlags.None or CommandBufferBeginFlags.OneTime or CommandBufferBeginFlags.Simultaneous))
        {
            throw new ArgumentException($"The flags {flags} are not valid: a recording is submitted once, or several times at once, or none of them.", nameof(flags));
        }
        if (State == CommandBufferState.Recording) throw new GraphicsException($"{nameof(CommandBuffer)}.{nameof(End)} must be called before another {nameof(Begin)}.");
        BeginCore(flags);
    }

    /// <summary>
    /// Ends the recording: it can now be submitted. When it fails, the recording is lost, and another one can begin.
    /// </summary>
    /// <exception cref="GraphicsException">No recording has begun, or the driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The recording uses an image of a <see cref="SurfaceSwapchain"/> that was resized or disposed since. The next command, whatever it is, throws it too.</exception>
    public void End()
    {
        EnsureRecording();
        EndCore();
    }

    /// <summary>
    /// Forgets the recording and lets go of its resources, without beginning another one.
    /// </summary>
    /// <exception cref="ObjectDisposedException">This command buffer is disposed.</exception>
    public void Reset()
    {
        ThrowIfDisposed();
        ReleaseRecording();
    }

    /// <summary>
    /// Sets the pipeline of the next draws, or of the next dispatches: they are independent. The resource sets stay bound where both pipelines have the same layout.
    /// </summary>
    /// <param name="pipeline">The pipeline.</param>
    /// <exception cref="GraphicsException">No recording has begun.</exception>
    /// <exception cref="ObjectDisposedException">The pipeline is disposed.</exception>
    public void SetPipeline(Pipeline pipeline)
    {
        EnsureCanUse(pipeline);
        SetPipelineCore(pipeline);
    }

    /// <summary>
    /// Writes the time at which the GPU has completed a stage of all the previous commands. The draws after it are in another rendering pass.
    /// </summary>
    /// <param name="queryPool">The pool that stores the time.</param>
    /// <param name="index">The index of the query in the pool.</param>
    /// <param name="stage">The stage.</param>
    /// <exception cref="ArgumentOutOfRangeException">The index is not in the pool.</exception>
    /// <exception cref="GraphicsException">No recording has begun.</exception>
    /// <exception cref="ObjectDisposedException">The pool is disposed.</exception>
    public void WriteTimestamp(TimestampQueryPool queryPool, uint index, GraphicsPipelineStage stage)
    {
        EnsureCanUse(queryPool);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, queryPool.QueryCount);
        WriteTimestampCore(queryPool, index, stage);
    }

    /// <summary>
    /// Updates the push constants of the current pipeline: the compute one for <see cref="ShaderStages.Compute"/>, the graphics one otherwise.
    /// </summary>
    /// <param name="shaderStages">All the stages of the <see cref="PushConstantRangeDescription"/> that is updated.</param>
    /// <param name="data">The data. Its size is a multiple of 4.</param>
    /// <param name="offset">The offset of the first byte to update, a multiple of 4.</param>
    /// <exception cref="GraphicsException">No recording has begun, no pipeline is set, or it has no range with these stages that contains the data.</exception>
    public void PushConstant(ShaderStages shaderStages, ReadOnlySpan<byte> data, uint offset = 0)
    {
        EnsureRecording();
        PushConstantCore(shaderStages, data, offset);
    }

    /// <summary>
    /// Updates the push constants of the current pipeline with one value: the compute one for <see cref="ShaderStages.Compute"/>, the graphics one otherwise.
    /// </summary>
    /// <typeparam name="T">The type of the value. Its size is a multiple of 4.</typeparam>
    /// <param name="shaderStages">All the stages of the <see cref="PushConstantRangeDescription"/> that is updated.</param>
    /// <param name="value">The value.</param>
    /// <param name="offset">The offset of the first byte to update, a multiple of 4.</param>
    /// <inheritdoc cref="PushConstant(ShaderStages, ReadOnlySpan{byte}, uint)" path="/exception" />
    public void PushConstant<T>(ShaderStages shaderStages, in T value, uint offset = 0) where T : unmanaged
        => PushConstant(shaderStages, MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)), offset);

    /// <summary>
    /// Sets a vertex buffer.
    /// </summary>
    /// <param name="index">The index of the vertex layout that reads the buffer.</param>
    /// <param name="buffer">The buffer.</param>
    /// <inheritdoc cref="SetVertexBuffer(uint, DeviceBuffer, uint)" path="/exception" />
    public void SetVertexBuffer(uint index, DeviceBuffer buffer) => SetVertexBuffer(index, buffer, 0);

    /// <summary>
    /// Sets a vertex buffer.
    /// </summary>
    /// <param name="index">The index of the vertex layout that reads the buffer.</param>
    /// <param name="buffer">The buffer.</param>
    /// <param name="offset">The offset of the first vertex, in bytes.</param>
    /// <exception cref="GraphicsException">No recording has begun, or the buffer does not have <see cref="BufferUsage.VertexBuffer"/>, or the offset is not in the buffer.</exception>
    /// <exception cref="ObjectDisposedException">The buffer is disposed.</exception>
    public void SetVertexBuffer(uint index, DeviceBuffer buffer, uint offset)
    {
        EnsureCanUse(buffer);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Device.Adapter.VkLimits.maxVertexInputBindings);
        if ((buffer.Usage & BufferUsage.VertexBuffer) == 0)
        {
            throw new GraphicsException("Buffer cannot be bound as a vertex buffer because it was not created with BufferUsage.VertexBuffer.");
        }
        if (offset >= buffer.SizeInBytes) throw new GraphicsException($"The offset of the vertices ({offset}) is not in the buffer of {buffer.SizeInBytes} bytes.");
        SetVertexBufferCore(index, buffer, offset);
    }

    /// <summary>
    /// Sets a vertex buffer with data of this recording.
    /// </summary>
    /// <param name="index">The index of the vertex layout that reads the data.</param>
    /// <param name="range">The data.</param>
    /// <exception cref="GraphicsException">No recording has begun, or the data belongs to another recording.</exception>
    public void SetVertexBuffer(uint index, in TransientBufferRange range)
    {
        EnsureRecording();
        SetVertexBuffer(index, GetTransientBuffer(range), range.Offset);
    }

    /// <summary>
    /// Sets the index buffer with data of this recording.
    /// </summary>
    /// <param name="range">The data.</param>
    /// <param name="format">The format of the indices.</param>
    /// <exception cref="GraphicsException">No recording has begun, or the data belongs to another recording.</exception>
    public void SetIndexBuffer(in TransientBufferRange range, IndexFormat format)
    {
        EnsureRecording();
        SetIndexBuffer(GetTransientBuffer(range), format, range.Offset, (ulong)range.Offset + range.SizeInBytes);
    }

    /// <summary>
    /// Sets the index buffer.
    /// </summary>
    /// <param name="buffer">The buffer.</param>
    /// <param name="format">The format of the indices.</param>
    /// <inheritdoc cref="SetIndexBuffer(DeviceBuffer, IndexFormat, uint)" path="/exception" />
    public void SetIndexBuffer(DeviceBuffer buffer, IndexFormat format) => SetIndexBuffer(buffer, format, 0);

    /// <summary>
    /// Sets the index buffer.
    /// </summary>
    /// <param name="buffer">The buffer.</param>
    /// <param name="format">The format of the indices.</param>
    /// <param name="offset">The offset of the first index, in bytes.</param>
    /// <exception cref="GraphicsException">
    /// No recording has begun, the buffer does not have <see cref="BufferUsage.IndexBuffer"/>, or the offset is not in the buffer or not a multiple of the size of an index.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The buffer is disposed.</exception>
    public void SetIndexBuffer(DeviceBuffer buffer, IndexFormat format, uint offset)
    {
        EnsureCanUse(buffer);
        SetIndexBuffer(buffer, format, offset, buffer.SizeInBytes);
    }

    private void SetIndexBuffer(DeviceBuffer buffer, IndexFormat format, uint offset, ulong end)
    {
        EnsureCanUse(buffer);
        if ((buffer.Usage & BufferUsage.IndexBuffer) == 0)
        {
            throw new GraphicsException("Buffer cannot be bound as an index buffer because it was not created with BufferUsage.IndexBuffer.");
        }
        if (offset >= buffer.SizeInBytes || offset % GetIndexSize(format) != 0)
        {
            throw new GraphicsException($"The offset of the indices ({offset}) must be a multiple of {GetIndexSize(format)} in the buffer of {buffer.SizeInBytes} bytes.");
        }
        SetIndexBufferCore(buffer, format, offset, end);
    }

    /// <summary>
    /// Sets the resources of a slot of the graphics pipeline.
    /// </summary>
    /// <param name="slot">The index of the layout in the pipeline.</param>
    /// <param name="set">The resources.</param>
    /// <inheritdoc cref="SetGraphicsResourceSet(uint, ResourceSet, ReadOnlySpan{uint})" path="/exception" />
    public void SetGraphicsResourceSet(uint slot, ResourceSet set) => SetGraphicsResourceSet(slot, set, []);

    /// <summary>
    /// Sets the resources of a slot of the graphics pipeline.
    /// </summary>
    /// <param name="slot">The index of the layout in the pipeline.</param>
    /// <param name="set">The resources.</param>
    /// <param name="dynamicOffsets">An offset, in bytes, for each element of the layout with <see cref="ResourceLayoutElementOptions.DynamicBinding"/>.</param>
    /// <exception cref="GraphicsException">No recording has begun, no pipeline is set, the set does not match the layout of the slot, or an offset is missing or not aligned.</exception>
    /// <exception cref="ObjectDisposedException">The set is disposed.</exception>
    public void SetGraphicsResourceSet(uint slot, ResourceSet set, params ReadOnlySpan<uint> dynamicOffsets)
    {
        EnsureCanUse(set);
        SetResourceSet(_graphics, slot, set, dynamicOffsets);
    }

    /// <summary>
    /// Sets the resources of a slot of the graphics pipeline, for this recording only. A <see cref="ResourceSet"/> costs less when the same resources are used again.
    /// </summary>
    /// <param name="slot">The index of the layout in the pipeline.</param>
    /// <param name="resources">The resources, in the order of the layout: see <see cref="ResourceSetDescription.BoundResources"/>.</param>
    /// <exception cref="GraphicsException">No recording has begun, no pipeline is set, or a resource does not match the layout of the slot or belongs to another recording.</exception>
    /// <exception cref="ObjectDisposedException">A resource is disposed.</exception>
    public void SetGraphicsResources(uint slot, params ReadOnlySpan<BindableResource> resources)
    {
        EnsureRecording();
        SetResources(_graphics, slot, resources);
    }

    /// <summary>
    /// Sets the resources of a slot of the compute pipeline, for this recording only. A <see cref="ResourceSet"/> costs less when the same resources are used again.
    /// </summary>
    /// <param name="slot">The index of the layout in the pipeline.</param>
    /// <param name="resources">The resources, in the order of the layout: see <see cref="ResourceSetDescription.BoundResources"/>.</param>
    /// <inheritdoc cref="SetGraphicsResources" path="/exception" />
    public void SetComputeResources(uint slot, params ReadOnlySpan<BindableResource> resources)
    {
        EnsureRecording();
        SetResources(_compute, slot, resources);
    }

    /// <summary>
    /// Allocates memory for data that only this recording uses, such as the constants, the vertices or the indices of a frame. The GPU reads it without a copy.
    /// </summary>
    /// <param name="sizeInBytes">The size of the data.</param>
    /// <param name="data">The memory to write, not initialized. It must not be used after <see cref="End"/>, and is slow to read.</param>
    /// <returns>The range to bind. It is aligned for all the uses.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The size is zero or is over <see cref="int.MaxValue"/>.</exception>
    /// <exception cref="GraphicsException">No recording has begun, or the driver failed.</exception>
    public TransientBufferRange AllocateTransient(uint sizeInBytes, out Span<byte> data)
    {
        EnsureRecording();
        ArgumentOutOfRangeException.ThrowIfZero(sizeInBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sizeInBytes, (uint)int.MaxValue);
        unsafe
        {
            var range = AllocateTransientCore(sizeInBytes, out var pointer);
            data = new Span<byte>(pointer, (int)sizeInBytes);
            return range;
        }
    }

    /// <summary>
    /// Copies values that only this recording uses, such as the vertices or the indices of a frame.
    /// </summary>
    /// <typeparam name="T">The type of the values.</typeparam>
    /// <param name="values">The values.</param>
    /// <returns>The range to bind. It is aligned for all the uses.</returns>
    /// <exception cref="ArgumentOutOfRangeException">There are no values, or their size is over <see cref="int.MaxValue"/>.</exception>
    /// <exception cref="GraphicsException">No recording has begun, or the driver failed.</exception>
    public TransientBufferRange WriteTransient<T>(ReadOnlySpan<T> values) where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(values);
        var range = AllocateTransient((uint)bytes.Length, out var data);
        bytes.CopyTo(data);
        return range;
    }

    /// <summary>
    /// Copies a value that only this recording uses, such as the constants of a draw.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <inheritdoc cref="WriteTransient{T}(ReadOnlySpan{T})" path="/returns" />
    /// <exception cref="GraphicsException">No recording has begun, or the driver failed.</exception>
    public TransientBufferRange WriteTransient<T>(in T value) where T : unmanaged => WriteTransient(new ReadOnlySpan<T>(in value));

    /// <summary>
    /// Sets the resources of a slot of the compute pipeline.
    /// </summary>
    /// <param name="slot">The index of the layout in the pipeline.</param>
    /// <param name="set">The resources.</param>
    /// <inheritdoc cref="SetGraphicsResourceSet(uint, ResourceSet, ReadOnlySpan{uint})" path="/exception" />
    public void SetComputeResourceSet(uint slot, ResourceSet set) => SetComputeResourceSet(slot, set, []);

    /// <summary>
    /// Sets the resources of a slot of the compute pipeline.
    /// </summary>
    /// <param name="slot">The index of the layout in the pipeline.</param>
    /// <param name="set">The resources.</param>
    /// <param name="dynamicOffsets">An offset, in bytes, for each element of the layout with <see cref="ResourceLayoutElementOptions.DynamicBinding"/>.</param>
    /// <inheritdoc cref="SetGraphicsResourceSet(uint, ResourceSet, ReadOnlySpan{uint})" path="/exception" />
    public void SetComputeResourceSet(uint slot, ResourceSet set, params ReadOnlySpan<uint> dynamicOffsets)
    {
        EnsureCanUse(set);
        SetResourceSet(_compute, slot, set, dynamicOffsets);
    }

    /// <summary>
    /// Sets the targets of the next draws and clears. The render area is all of them again. If they are other targets than before, the viewports and the scissor
    /// rectangles are set to cover them too.
    /// </summary>
    /// <param name="framebuffer">The framebuffer.</param>
    /// <exception cref="GraphicsException">No recording has begun.</exception>
    /// <exception cref="ObjectDisposedException">The framebuffer is disposed.</exception>
    public void SetFramebuffer(Framebuffer framebuffer)
    {
        EnsureCanUse(framebuffer);
        SetFramebufferCore(framebuffer);
    }

    /// <summary>
    /// Limits the next draws and clears to a part of the framebuffer. What is outside of it keeps its content.
    /// </summary>
    /// <param name="x">The left of the area.</param>
    /// <param name="y">The top of the area.</param>
    /// <param name="width">The width of the area.</param>
    /// <param name="height">The height of the area.</param>
    /// <exception cref="ArgumentOutOfRangeException">The area is empty, or it is not inside of the framebuffer.</exception>
    /// <exception cref="GraphicsException">No recording has begun, or no framebuffer is set.</exception>
    /// <remarks>
    /// <para>
    /// Many GPUs, such as the ones that draw in tiles, load the targets from memory before the draws and store them afterwards. They only do it for the area, so a frame
    /// that changes a small part of a large target takes less time than with a scissor rectangle alone.
    /// </para>
    /// <para>
    /// The area holds until the next call, or until the next <see cref="SetFramebuffer(Framebuffer)"/>, also when a copy or a dispatch comes between two draws. The scissor
    /// rectangles stay as they are, and a draw changes the pixels that are in both. This is also so for a pipeline without
    /// <see cref="RasterizerStateDescription.ScissorTestEnabled"/>. The viewports do not change either.
    /// </para>
    /// <para>
    /// The clears before this call are for the area before. Another area between two draws splits the pass, so set it before the first one.
    /// </para>
    /// </remarks>
    public void SetRenderArea(uint x, uint y, uint width, uint height)
    {
        var framebuffer = EnsureFramebuffer();
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, framebuffer.Width);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, framebuffer.Height);
        ArgumentOutOfRangeException.ThrowIfZero(width);
        ArgumentOutOfRangeException.ThrowIfZero(height);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, framebuffer.Width - x);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, framebuffer.Height - y);
        SetRenderAreaCore(x, y, width, height);
    }

    /// <summary>
    /// Clears a color target of the framebuffer, inside of the render area. It costs the least before the first draw.
    /// </summary>
    /// <param name="index">The index of the target.</param>
    /// <param name="color">
    /// The color. When the target has an integer format, each component is converted to an integer, which must fit in the format. A <see cref="float"/> is exact until 16777216.
    /// </param>
    /// <exception cref="GraphicsException">No recording has begun, no framebuffer is set, or it does not have this target.</exception>
    public void ClearColorTarget(uint index, RgbaFloat color)
    {
        if (EnsureFramebuffer().ColorTargets.Length <= index)
        {
            throw new GraphicsException("ClearColorTarget index must be less than the current Framebuffer's color target count.");
        }
        ClearColorTargetCore(index, color);
    }

    /// <summary>
    /// Clears the depth target of the framebuffer, inside of the render area, and its stencil to 0.
    /// </summary>
    /// <param name="depth">The depth.</param>
    /// <inheritdoc cref="ClearDepthStencil(float, byte)" path="/exception" />
    public void ClearDepthStencil(float depth) => ClearDepthStencil(depth, 0);

    /// <summary>
    /// Clears the depth target of the framebuffer, inside of the render area. It costs the least before the first draw.
    /// </summary>
    /// <param name="depth">The depth.</param>
    /// <param name="stencil">The stencil.</param>
    /// <exception cref="GraphicsException">No recording has begun, no framebuffer is set, or it does not have a depth target.</exception>
    public void ClearDepthStencil(float depth, byte stencil)
    {
        if (EnsureFramebuffer().DepthTarget is null)
        {
            throw new GraphicsException("The current Framebuffer has no depth target, so ClearDepthStencil cannot be used.");
        }
        ClearDepthStencilCore(depth, stencil);
    }

    /// <summary>
    /// Sets all the texels of a texture to zero.
    /// </summary>
    /// <param name="texture">The texture. It cannot have a compressed format.</param>
    /// <exception cref="GraphicsException">No recording has begun, or the texture has a compressed format.</exception>
    /// <exception cref="ObjectDisposedException">The texture is disposed.</exception>
    public void ClearTexture(Texture texture)
    {
        EnsureCanUse(texture);
        if (!texture.IsStaging && (FormatHelpers.IsCompressedFormat(texture.Format) || FormatHelpers.IsPlanarFormat(texture.Format)))
        {
            throw new GraphicsException($"A texture with the format {texture.Format} cannot be cleared.");
        }
        EnsureTransfer(texture, TextureUsage.TransferDestination);
        LeavePass(texture);
        _recording!.ClearTexture(texture);
    }

    /// <summary>
    /// Sets the viewports to cover the framebuffer: one per color target when <see cref="GraphicsFeatures.MultipleViewports"/> is enabled, one otherwise.
    /// </summary>
    /// <exception cref="GraphicsException">No recording has begun, or no framebuffer is set.</exception>
    public void SetFullViewports() => SetFullViewportsCore(EnsureFramebuffer());

    /// <summary>
    /// Sets a viewport to cover the framebuffer.
    /// </summary>
    /// <param name="index">The index of the viewport.</param>
    /// <inheritdoc cref="SetViewport(uint, in Viewport)" path="/exception" />
    /// <inheritdoc cref="SetViewport(uint, in Viewport)" path="/remarks" />
    public void SetFullViewport(uint index)
    {
        var framebuffer = EnsureFramebuffer();
        SetViewport(index, new Viewport(0, 0, framebuffer.Width, framebuffer.Height, 0, 1));
    }

    /// <summary>
    /// Sets a viewport.
    /// </summary>
    /// <param name="index">The index of the viewport.</param>
    /// <param name="viewport">The viewport.</param>
    /// <exception cref="ArgumentOutOfRangeException">The index is not below 16.</exception>
    /// <exception cref="GraphicsException">No recording has begun, or no framebuffer is set.</exception>
    /// <remarks>Only the viewport 0 is used when <see cref="GraphicsFeatures.MultipleViewports"/> is not enabled.</remarks>
    public void SetViewport(uint index, in Viewport viewport)
    {
        EnsureFramebuffer();
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, (uint)MaxViewports);
        SetViewportCore(index, viewport);
    }

    /// <summary>
    /// Sets the scissor rectangles to cover the framebuffer: one per color target when <see cref="GraphicsFeatures.MultipleViewports"/> is enabled, one otherwise.
    /// </summary>
    /// <exception cref="GraphicsException">No recording has begun, or no framebuffer is set.</exception>
    public void SetFullScissorRects() => SetFullScissorRectsCore(EnsureFramebuffer());

    /// <summary>
    /// Sets a scissor rectangle to cover the framebuffer.
    /// </summary>
    /// <param name="index">The index of the rectangle.</param>
    /// <inheritdoc cref="SetScissorRect(uint, uint, uint, uint, uint)" path="/exception" />
    /// <inheritdoc cref="SetScissorRect(uint, uint, uint, uint, uint)" path="/remarks" />
    public void SetFullScissorRect(uint index)
    {
        var framebuffer = EnsureFramebuffer();
        SetScissorRect(index, 0, 0, framebuffer.Width, framebuffer.Height);
    }

    /// <summary>
    /// Sets a scissor rectangle.
    /// </summary>
    /// <param name="index">The index of the rectangle: the one of its viewport.</param>
    /// <param name="x">The left of the rectangle.</param>
    /// <param name="y">The top of the rectangle.</param>
    /// <param name="width">The width of the rectangle.</param>
    /// <param name="height">The height of the rectangle.</param>
    /// <exception cref="ArgumentOutOfRangeException">The index is not below 16.</exception>
    /// <exception cref="GraphicsException">No recording has begun, or no framebuffer is set.</exception>
    /// <remarks>
    /// The rectangles have no effect on a pipeline without <see cref="RasterizerStateDescription.ScissorTestEnabled"/>. Only the rectangle 0 is used when
    /// <see cref="GraphicsFeatures.MultipleViewports"/> is not enabled.
    /// </remarks>
    public void SetScissorRect(uint index, uint x, uint y, uint width, uint height)
    {
        EnsureFramebuffer();
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, (uint)MaxViewports);
        SetScissorRectCore(index, x, y, width, height);
    }

    /// <summary>
    /// Draws one instance of vertices without indices.
    /// </summary>
    /// <param name="vertexCount">The count of vertices.</param>
    /// <inheritdoc cref="Draw(uint, uint, uint, uint)" path="/exception" />
    /// <inheritdoc cref="Draw(uint, uint, uint, uint)" path="/remarks" />
    public void Draw(uint vertexCount) => Draw(vertexCount, 1, 0, 0);

    /// <summary>
    /// Draws vertices without indices.
    /// </summary>
    /// <param name="vertexCount">The count of vertices.</param>
    /// <param name="instanceCount">The count of instances.</param>
    /// <param name="vertexStart">The first vertex.</param>
    /// <param name="instanceStart">The first instance.</param>
    /// <remarks>If a texture is both a target and used by a shader, or if another thread has disposed a resource, the recording is lost: another one must begin.</remarks>
    /// <exception cref="GraphicsException">
    /// No recording has begun, something that the pipeline needs is not set, or a texture is both a target and used by a shader. Or <paramref name="instanceStart"/> is not 0, the pipeline
    /// has a <see cref="VertexLayoutDescription.InstanceStepRate"/> above 1, and the adapter does not support both.
    /// </exception>
    public void Draw(uint vertexCount, uint instanceCount, uint vertexStart, uint instanceStart)
    {
        ValidateInstanceStart(instanceStart);
        PrepareDraw(isIndexed: false, null);
        DrawCore(vertexCount, instanceCount, vertexStart, instanceStart);
    }

    /// <summary>
    /// Draws one instance of indexed vertices.
    /// </summary>
    /// <param name="indexCount">The count of indices.</param>
    /// <inheritdoc cref="Draw(uint, uint, uint, uint)" path="/exception" />
    /// <inheritdoc cref="Draw(uint, uint, uint, uint)" path="/remarks" />
    public void DrawIndexed(uint indexCount) => DrawIndexed(indexCount, 1, 0, 0, 0);

    /// <summary>
    /// Draws indexed vertices.
    /// </summary>
    /// <param name="indexCount">The count of indices.</param>
    /// <param name="instanceCount">The count of instances.</param>
    /// <param name="indexStart">The first index.</param>
    /// <param name="vertexOffset">The value added to each index.</param>
    /// <param name="instanceStart">The first instance.</param>
    /// <inheritdoc cref="Draw(uint, uint, uint, uint)" path="/exception" />
    /// <inheritdoc cref="Draw(uint, uint, uint, uint)" path="/remarks" />
    public void DrawIndexed(uint indexCount, uint instanceCount, uint indexStart, int vertexOffset, uint instanceStart)
    {
        EnsureRecording();
        EnsureIndexBuffer();
        var bytesNeeded = ((ulong)indexStart + indexCount) * GetIndexSize(_indexFormat);
        var availableBytes = _indexBufferEnd - _indexBufferOffset;
        if (availableBytes < bytesNeeded)
        {
            throw new GraphicsException(
                $"The active index buffer does not contain enough data to satisfy the given draw command. {bytesNeeded} bytes are needed, but there are only {availableBytes}.");
        }
        ValidateInstanceStart(instanceStart);
        PrepareDraw(isIndexed: true, null);
        DrawIndexedCore(indexCount, instanceCount, indexStart, vertexOffset, instanceStart);
    }

    /// <summary>
    /// Draws with arguments read by the GPU.
    /// </summary>
    /// <param name="indirectBuffer">The buffer that contains the arguments: some <see cref="IndirectDrawArguments"/>.</param>
    /// <param name="offset">The offset of the first arguments, in bytes. It is a multiple of 4.</param>
    /// <param name="drawCount">The count of draws. More than one requires <see cref="GraphicsFeatures.MultiDrawIndirect"/>.</param>
    /// <param name="stride">The distance between the arguments, in bytes. It is a multiple of 4.</param>
    /// <inheritdoc cref="Draw(uint, uint, uint, uint)" path="/remarks" />
    /// <exception cref="GraphicsException">An argument is not valid or not in the buffer, the adapter does not support this count of draws, no recording has begun, something that the pipeline needs is not set, or a texture is both a target and used by a shader.</exception>
    /// <exception cref="ObjectDisposedException">The buffer is disposed.</exception>
    public void DrawIndirect(DeviceBuffer indirectBuffer, uint offset, uint drawCount, uint stride)
    {
        EnsureCanUse(indirectBuffer);
        ValidateIndirectDraws(indirectBuffer, offset, drawCount, stride, (uint)Unsafe.SizeOf<IndirectDrawArguments>());
        PrepareDraw(isIndexed: false, indirectBuffer);
        DrawIndirectCore(indirectBuffer, offset, drawCount, stride);
    }

    /// <summary>
    /// Draws indexed vertices with arguments read by the GPU.
    /// </summary>
    /// <param name="indirectBuffer">The buffer that contains the arguments: some <see cref="IndirectDrawIndexedArguments"/>.</param>
    /// <param name="offset">The offset of the first arguments, in bytes. It is a multiple of 4.</param>
    /// <param name="drawCount">The count of draws. More than one requires <see cref="GraphicsFeatures.MultiDrawIndirect"/>.</param>
    /// <param name="stride">The distance between the arguments, in bytes. It is a multiple of 4.</param>
    /// <inheritdoc cref="DrawIndirect(DeviceBuffer, uint, uint, uint)" />
    public void DrawIndexedIndirect(DeviceBuffer indirectBuffer, uint offset, uint drawCount, uint stride)
    {
        EnsureCanUse(indirectBuffer);
        ValidateIndirectDraws(indirectBuffer, offset, drawCount, stride, (uint)Unsafe.SizeOf<IndirectDrawIndexedArguments>());
        EnsureIndexBuffer();
        PrepareDraw(isIndexed: true, indirectBuffer);
        DrawIndexedIndirectCore(indirectBuffer, offset, drawCount, stride);
    }

    /// <summary>
    /// Orders what the shaders of the draws write in the storage buffers and textures: the next draws see what the previous ones wrote, and write after them.
    /// </summary>
    /// <remarks>
    /// It is needed only between the draws to the same framebuffer, when both write the same resource. The library orders all the rest. It begins another rendering pass.
    /// </remarks>
    /// <exception cref="GraphicsException">No recording has begun.</exception>
    public void InsertStorageBarrier()
    {
        EnsureRecording();
        LeavePass(null);
    }

    /// <summary>
    /// Runs the compute pipeline.
    /// </summary>
    /// <param name="groupCountX">The count of groups along X.</param>
    /// <param name="groupCountY">The count of groups along Y.</param>
    /// <param name="groupCountZ">The count of groups along Z.</param>
    /// <remarks>If another thread has disposed a resource, the recording is lost: another one must begin.</remarks>
    /// <exception cref="GraphicsException">No recording has begun, or something that the pipeline needs is not set.</exception>
    public void Dispatch(uint groupCountX, uint groupCountY, uint groupCountZ)
    {
        EnsureRecording();
        PrepareDispatch(null);
        DispatchCore(groupCountX, groupCountY, groupCountZ);
    }

    /// <summary>
    /// Runs the compute pipeline with arguments read by the GPU.
    /// </summary>
    /// <param name="indirectBuffer">The buffer that contains the arguments: an <see cref="IndirectDispatchArguments"/>.</param>
    /// <param name="offset">The offset of the arguments, in bytes. It is a multiple of 4.</param>
    /// <inheritdoc cref="Dispatch(uint, uint, uint)" path="/remarks" />
    /// <exception cref="GraphicsException">An argument is not valid or not in the buffer, no recording has begun, or something that the pipeline needs is not set.</exception>
    /// <exception cref="ObjectDisposedException">The buffer is disposed.</exception>
    public void DispatchIndirect(DeviceBuffer indirectBuffer, uint offset)
    {
        EnsureCanUse(indirectBuffer);
        ValidateIndirect(indirectBuffer, offset, (uint)Unsafe.SizeOf<IndirectDispatchArguments>());
        PrepareDispatch(indirectBuffer);
        DispatchIndirectCore(indirectBuffer, offset);
    }

    /// <summary>
    /// Resolves the samples of all the array layers of a color texture into the first mip level of another one.
    /// </summary>
    /// <param name="source">The multisample texture.</param>
    /// <param name="destination">The texture with one sample per texel, and the same size, format and count of array layers.</param>
    /// <exception cref="GraphicsException">
    /// A texture has the wrong count of samples, is a depth or a staging texture, the textures have not the same size, format or count of array layers, or no recording has begun.
    /// </exception>
    /// <exception cref="ObjectDisposedException">A texture is disposed.</exception>
    public void ResolveTexture(Texture source, Texture destination)
    {
        EnsureCanUse(source);
        EnsureCanUse(destination);
        if (source.SampleCount == TextureSampleCount.Count1)
        {
            throw new GraphicsException($"The {nameof(source)} parameter of {nameof(ResolveTexture)} must be a multisample texture.");
        }
        if (destination.SampleCount != TextureSampleCount.Count1)
        {
            throw new GraphicsException(
                $"The {nameof(destination)} parameter of {nameof(ResolveTexture)} must be a non-multisample texture. Instead, it is a texture with {FormatHelpers.GetSampleCountUInt32(destination.SampleCount)} samples.");
        }
        if (((source.Usage | destination.Usage) & (TextureUsage.DepthStencil | TextureUsage.Staging)) != 0)
        {
            throw new GraphicsException($"A depth or a staging texture cannot be used with {nameof(ResolveTexture)}.");
        }
        if (source.Width != destination.Width || source.Height != destination.Height || source.Depth != destination.Depth || source.ActualArrayLayers != destination.ActualArrayLayers || source.VkFormat != destination.VkFormat)
        {
            throw new GraphicsException($"The textures of {nameof(ResolveTexture)} must have the same size, format and count of array layers.");
        }
        EnsureTransfer(source, TextureUsage.TransferSource);
        EnsureTransfer(destination, TextureUsage.TransferDestination);
        LeavePass(source, destination);
        _recording!.ResolveTexture(source, destination);
    }

    /// <summary>
    /// Updates a buffer with one value.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="buffer">The buffer.</param>
    /// <param name="bufferOffsetInBytes">The offset of the first byte to write.</param>
    /// <param name="source">The value.</param>
    /// <inheritdoc cref="UpdateBuffer(DeviceBuffer, uint, nint, uint)" path="/exception" />
    /// <inheritdoc cref="UpdateBuffer(DeviceBuffer, uint, nint, uint)" path="/remarks" />
    public unsafe void UpdateBuffer<T>(DeviceBuffer buffer, uint bufferOffsetInBytes, in T source) where T : unmanaged
    {
        fixed (T* pSource = &source) UpdateBuffer(buffer, bufferOffsetInBytes, (nint)pSource, (uint)sizeof(T));
    }

    /// <summary>
    /// Updates a buffer with several values.
    /// </summary>
    /// <typeparam name="T">The type of the values.</typeparam>
    /// <param name="buffer">The buffer.</param>
    /// <param name="bufferOffsetInBytes">The offset of the first byte to write.</param>
    /// <param name="source">The values.</param>
    /// <inheritdoc cref="UpdateBuffer(DeviceBuffer, uint, nint, uint)" path="/exception" />
    /// <inheritdoc cref="UpdateBuffer(DeviceBuffer, uint, nint, uint)" path="/remarks" />
    public unsafe void UpdateBuffer<T>(DeviceBuffer buffer, uint bufferOffsetInBytes, ReadOnlySpan<T> source) where T : unmanaged
    {
        fixed (T* pSource = source) UpdateBuffer(buffer, bufferOffsetInBytes, (nint)pSource, checked((uint)source.Length * (uint)sizeof(T)));
    }

    /// <inheritdoc cref="UpdateBuffer{T}(DeviceBuffer, uint, ReadOnlySpan{T})" />
    public void UpdateBuffer<T>(DeviceBuffer buffer, uint bufferOffsetInBytes, T[] source) where T : unmanaged
        => UpdateBuffer(buffer, bufferOffsetInBytes, (ReadOnlySpan<T>)source);

    /// <summary>
    /// Updates a buffer.
    /// </summary>
    /// <param name="buffer">The buffer.</param>
    /// <param name="bufferOffsetInBytes">The offset of the first byte to write.</param>
    /// <param name="source">The data.</param>
    /// <param name="sizeInBytes">The size of the data.</param>
    /// <exception cref="ArgumentNullException">The data is null, and its size is not 0.</exception>
    /// <exception cref="GraphicsException">The data does not fit in the buffer, or no recording has begun.</exception>
    /// <exception cref="ObjectDisposedException">The buffer is disposed.</exception>
    /// <remarks>
    /// The data is copied before this method returns, and the buffer is updated at this place among the commands. The draws after it are in another rendering pass: update the buffers
    /// before the first draw when it is possible.
    /// </remarks>
    public unsafe void UpdateBuffer(DeviceBuffer buffer, uint bufferOffsetInBytes, nint source, uint sizeInBytes)
    {
        EnsureCanUse(buffer);
        if ((ulong)bufferOffsetInBytes + sizeInBytes > buffer.SizeInBytes)
        {
            throw new GraphicsException(
                $"The DeviceBuffer's capacity ({buffer.SizeInBytes}) is not large enough to store the amount of data specified ({sizeInBytes}) at the given offset ({bufferOffsetInBytes}).");
        }
        if (sizeInBytes == 0) return;
        ArgumentNullException.ThrowIfNull((void*)source, nameof(source));

        LeavePass(null);
        _recording!.UpdateBuffer(buffer, bufferOffsetInBytes, (void*)source, sizeInBytes);
    }

    /// <summary>
    /// Copies a part of a buffer.
    /// </summary>
    /// <param name="source">The source.</param>
    /// <param name="sourceOffset">The offset of the first byte to read.</param>
    /// <param name="destination">The destination.</param>
    /// <param name="destinationOffset">The offset of the first byte to write.</param>
    /// <param name="sizeInBytes">The count of bytes.</param>
    /// <exception cref="GraphicsException">A part is not in its buffer, the parts of one buffer overlap, or no recording has begun.</exception>
    /// <exception cref="ObjectDisposedException">A buffer is disposed.</exception>
    public void CopyBuffer(DeviceBuffer source, uint sourceOffset, DeviceBuffer destination, uint destinationOffset, uint sizeInBytes)
    {
        EnsureCanUse(source);
        EnsureCanUse(destination);
        if ((ulong)sourceOffset + sizeInBytes > source.SizeInBytes || (ulong)destinationOffset + sizeInBytes > destination.SizeInBytes)
        {
            throw new GraphicsException($"The copy of {sizeInBytes} bytes, from the offset {sourceOffset} of a buffer of {source.SizeInBytes} bytes to the offset {destinationOffset} of a buffer of {destination.SizeInBytes} bytes, is out of bounds.");
        }
        if (sizeInBytes == 0) return;
        if (source == destination && Overlap(sourceOffset, destinationOffset, sizeInBytes)) throw new GraphicsException("The parts of a copy in one buffer cannot overlap.");

        LeavePass(null);
        _recording!.CopyBuffer(source, sourceOffset, destination, destinationOffset, sizeInBytes);
    }

    /// <summary>
    /// Copies a whole texture to another one with the same description, usages excepted.
    /// </summary>
    /// <param name="source">The source.</param>
    /// <param name="destination">The destination.</param>
    /// <exception cref="GraphicsException">The textures are different, or no recording has begun.</exception>
    /// <exception cref="ObjectDisposedException">A texture is disposed.</exception>
    public void CopyTexture(Texture source, Texture destination)
    {
        if (!HaveSameShape(source, destination) || source.ActualArrayLayers != destination.ActualArrayLayers || source.MipLevels != destination.MipLevels)
        {
            throw new GraphicsException("Source and destination Textures are not compatible to be copied.");
        }

        for (var level = 0u; level < source.MipLevels; level++)
        {
            Util.GetMipDimensions(source, level, out var width, out var height, out var depth);
            CopyTexture(source, 0, 0, 0, level, 0, destination, 0, 0, 0, level, 0, width, height, depth, source.ActualArrayLayers);
        }
    }

    /// <summary>
    /// Copies a subresource of a texture to the same one of another texture.
    /// </summary>
    /// <param name="source">The source.</param>
    /// <param name="destination">The destination.</param>
    /// <param name="mipLevel">The mip level.</param>
    /// <param name="arrayLayer">The array layer. An element of a cube map has 6 of them.</param>
    /// <exception cref="GraphicsException">The textures have not the same size, format or count of samples, one of them does not have the subresource, or no recording has begun.</exception>
    /// <exception cref="ObjectDisposedException">A texture is disposed.</exception>
    public void CopyTexture(Texture source, Texture destination, uint mipLevel, uint arrayLayer)
    {
        if (!HaveSameShape(source, destination))
        {
            throw new GraphicsException("Source and destination Textures are not compatible to be copied.");
        }
        if (mipLevel >= source.MipLevels || mipLevel >= destination.MipLevels || arrayLayer >= source.ActualArrayLayers || arrayLayer >= destination.ActualArrayLayers)
        {
            throw new GraphicsException($"{nameof(mipLevel)} and {nameof(arrayLayer)} must be less than the given Textures' mip level count and array layer count.");
        }

        Util.GetMipDimensions(source, mipLevel, out var width, out var height, out var depth);
        CopyTexture(source, 0, 0, 0, mipLevel, arrayLayer, destination, 0, 0, 0, mipLevel, arrayLayer, width, height, depth, 1);
    }

    /// <summary>
    /// Copies a region of a texture to another one.
    /// </summary>
    /// <param name="source">The source.</param>
    /// <param name="srcX">The first column to read.</param>
    /// <param name="srcY">The first row to read.</param>
    /// <param name="srcZ">The first slice to read.</param>
    /// <param name="srcMipLevel">The mip level to read.</param>
    /// <param name="srcBaseArrayLayer">The first array layer to read. An element of a cube map has 6 of them.</param>
    /// <param name="destination">The destination.</param>
    /// <param name="dstX">The first column to write.</param>
    /// <param name="dstY">The first row to write.</param>
    /// <param name="dstZ">The first slice to write.</param>
    /// <param name="dstMipLevel">The mip level to write.</param>
    /// <param name="dstBaseArrayLayer">The first array layer to write. An element of a cube map has 6 of them.</param>
    /// <param name="width">The width of the region, in texels.</param>
    /// <param name="height">The height of the region, in texels.</param>
    /// <param name="depth">The depth of the region, in texels.</param>
    /// <param name="layerCount">The count of array layers.</param>
    /// <remarks>
    /// The texels are not converted: the formats must have the same size of texel, or of block, and be equal between two depth textures. The regions of compressed textures are made of
    /// whole blocks, except at the edge of a mip level. The stencil of a depth texture is copied only when no texture is a staging one, and a 1D texture cannot be copied to a 2D or 3D one, nor the opposite, without a staging one.
    /// </remarks>
    /// <exception cref="GraphicsException">
    /// The region is empty, not in both textures or cuts a block, the regions overlap, the formats or the counts of samples do not allow the copy, or no recording has begun.
    /// </exception>
    /// <exception cref="ObjectDisposedException">A texture is disposed.</exception>
    public void CopyTexture(
        Texture source, uint srcX, uint srcY, uint srcZ, uint srcMipLevel, uint srcBaseArrayLayer,
        Texture destination, uint dstX, uint dstY, uint dstZ, uint dstMipLevel, uint dstBaseArrayLayer,
        uint width, uint height, uint depth, uint layerCount)
    {
        EnsureCanUse(source);
        EnsureCanUse(destination);
        if (width == 0 || height == 0 || depth == 0) throw new GraphicsException("The given copy region is empty.");
        if (layerCount == 0) throw new GraphicsException($"{nameof(layerCount)} must be greater than 0.");
        ValidateCopyRegion(source, "source", srcX, srcY, srcZ, srcMipLevel, srcBaseArrayLayer, width, height, depth, layerCount);
        ValidateCopyRegion(destination, "destination", dstX, dstY, dstZ, dstMipLevel, dstBaseArrayLayer, width, height, depth, layerCount);
        ValidateCopyFormats(source, destination);
        if (source == destination && srcMipLevel == dstMipLevel && Overlap(srcBaseArrayLayer, dstBaseArrayLayer, layerCount)
            && Overlap(srcX, dstX, width) && Overlap(srcY, dstY, height) && Overlap(srcZ, dstZ, depth))
        {
            throw new GraphicsException("The regions of a copy in one texture cannot overlap.");
        }

        // The sizes were checked after a rounding to the blocks, but a region must stop where the mip levels do
        ClampToMip(source, srcX, srcY, srcMipLevel, ref width, ref height);
        ClampToMip(destination, dstX, dstY, dstMipLevel, ref width, ref height);
        ValidateCopyBlocks(source, "source", srcX, srcY, srcMipLevel, width, height);
        ValidateCopyBlocks(destination, "destination", dstX, dstY, dstMipLevel, width, height);

        EnsureTransfer(source, TextureUsage.TransferSource);
        EnsureTransfer(destination, TextureUsage.TransferDestination);
        LeavePass(source, destination);
        _recording!.CopyTexture(
            source, srcX, srcY, srcZ, srcMipLevel, srcBaseArrayLayer,
            destination, dstX, dstY, dstZ, dstMipLevel, dstBaseArrayLayer,
            width, height, depth, layerCount);
    }

    // It is implied for the textures that are not shared
    private static void EnsureTransfer(Texture texture, TextureUsage usage)
    {
        if (texture.IsExternal && (texture.Usage & usage) != usage) throw new GraphicsException($"This command requires an external texture created with {nameof(TextureUsage)}.{usage}.");
    }

    private static bool HaveSameShape(Texture source, Texture destination)
        => source.SampleCount == destination.SampleCount && source.Width == destination.Width && source.Height == destination.Height && source.Depth == destination.Depth
           && source.Format == destination.Format;

    private static void ValidateCopyRegion(Texture texture, string name, uint x, uint y, uint z, uint mipLevel, uint baseArrayLayer, uint width, uint height, uint depth, uint layerCount)
    {
        if (mipLevel >= texture.MipLevels) throw new GraphicsException($"The mip level must be less than the number of mip levels in the {name} Texture.");
        if ((ulong)baseArrayLayer + layerCount > texture.ActualArrayLayers) throw new GraphicsException($"An invalid range of array layers was given for the {name} Texture.");

        Util.GetMipDimensions(texture, mipLevel, out var mipWidth, out var mipHeight, out var mipDepth);
        if (FormatHelpers.IsPlanarFormat(texture.Format))
        {
            if ((ulong)x + width > mipWidth || (ulong)y + height > mipHeight || (ulong)z + depth > mipDepth)
            {
                throw new GraphicsException($"The given copy region is not valid for the {name} Texture.");
            }
            if ((x & 1) != 0 || (y & 1) != 0 || (width & 1) != 0 || (height & 1) != 0)
            {
                throw new GraphicsException($"The copy region of the planar {name} Texture must have an even offset and size.");
            }
            return;
        }
        var blockSize = FormatHelpers.GetBlockSize(texture.Format);
        if ((ulong)x + width > Util.AlignUp(mipWidth, blockSize) || (ulong)y + height > Util.AlignUp(mipHeight, blockSize) || (ulong)z + depth > mipDepth)
        {
            throw new GraphicsException($"The given copy region is not valid for the {name} Texture.");
        }
        if (x % blockSize != 0 || y % blockSize != 0)
        {
            throw new GraphicsException($"The copy region must begin at a block of the {name} Texture.");
        }
    }

    private static void ValidateCopyFormats(Texture source, Texture destination)
    {
        if (source.SampleCount != destination.SampleCount || (source.SampleCount != TextureSampleCount.Count1 && (source.IsStaging || destination.IsStaging)))
        {
            throw new GraphicsException($"A Texture with {source.SampleCount} cannot be copied to one with {destination.SampleCount}, and a staging one must have a single sample.");
        }

        // Different kinds can only be a 3D texture and the layers of a 2D one
        if (source.Kind != destination.Kind && !source.IsStaging && !destination.IsStaging && (source.Kind == TextureKind.Texture1D || destination.Kind == TextureKind.Texture1D))
        {
            throw new GraphicsException("A 1D Texture cannot be copied to a 2D or 3D one, nor the opposite: copy it to a staging one first.");
        }

        if (FormatHelpers.IsPlanarFormat(source.Format) || FormatHelpers.IsPlanarFormat(destination.Format))
        {
            if (source.Format != destination.Format)
            {
                throw new GraphicsException($"A Texture with the format {source.Format} cannot be copied to one with the format {destination.Format}.");
            }
            return;
        }

        var areDepths = ((source.Usage | destination.Usage) & TextureUsage.DepthStencil) != 0 && !source.IsStaging && !destination.IsStaging;
        if (FormatHelpers.GetBlockSize(source.Format) != FormatHelpers.GetBlockSize(destination.Format)
            || FormatHelpers.GetTexelBlockSizeInBytes(source.Format) != FormatHelpers.GetTexelBlockSizeInBytes(destination.Format)
            || (areDepths && source.VkFormat != destination.VkFormat))
        {
            throw new GraphicsException($"A Texture with the format {source.Format} cannot be copied to one with the format {destination.Format}.");
        }
    }

    private static bool Overlap(uint first, uint second, uint length) => (first > second ? first - second : second - first) < length;

    private static void ClampToMip(Texture texture, uint x, uint y, uint mipLevel, ref uint width, ref uint height)
    {
        // The rows of a staging texture are made of whole blocks
        if (texture.IsStaging) return;
        Util.GetMipDimensions(texture, mipLevel, out var mipWidth, out var mipHeight, out _);
        width = Math.Min(width, mipWidth - x);
        height = Math.Min(height, mipHeight - y);
    }

    private static void ValidateCopyBlocks(Texture texture, string name, uint x, uint y, uint mipLevel, uint width, uint height)
    {
        if (FormatHelpers.IsPlanarFormat(texture.Format)) return;
        Util.GetMipDimensions(texture, mipLevel, out var mipWidth, out var mipHeight, out _);
        var blockSize = FormatHelpers.GetBlockSize(texture.Format);
        if ((width % blockSize != 0 && x + width < mipWidth) || (height % blockSize != 0 && y + height < mipHeight))
        {
            throw new GraphicsException($"The copy region must end with a block of the {name} Texture.");
        }
    }

    /// <summary>
    /// Generates all the mip levels of a texture from the first one.
    /// </summary>
    /// <param name="texture">The texture.</param>
    /// <exception cref="GraphicsException">The texture does not have <see cref="TextureUsage.GenerateMipmaps"/>, the adapter cannot filter its format, or no recording has begun.</exception>
    /// <exception cref="ObjectDisposedException">The texture is disposed.</exception>
    public void GenerateMipmaps(Texture texture)
    {
        EnsureCanUse(texture);
        if ((texture.Usage & TextureUsage.GenerateMipmaps) == 0)
        {
            throw new GraphicsException($"{nameof(GenerateMipmaps)} requires a target Texture with {nameof(TextureUsage)}.{nameof(TextureUsage.GenerateMipmaps)}");
        }
        if (texture.MipLevels <= 1) return;

        EnsureTransfer(texture, TextureUsage.TransferSource | TextureUsage.TransferDestination);
        LeavePass(texture);
        _recording!.GenerateMipmaps(texture);
    }

    /// <summary>
    /// Begins a group of commands, shown by the graphics debuggers. It does nothing when <see cref="GraphicsManager.IsDebugEnabled"/> is false.
    /// </summary>
    /// <param name="name">The name of the group.</param>
    /// <param name="color">The color of the group.</param>
    /// <exception cref="GraphicsException">No recording has begun.</exception>
    public void PushDebugGroup(string name, in RgbaFloat color = default)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(name);
        if (Device.Adapter.Manager.IsDebugEnabled) PushDebugGroupCore(Util.GetNativeString(name, stackalloc byte[Util.MaxStackString]), color);
    }

    /// <inheritdoc cref="PushDebugGroup(string, in RgbaFloat)" />
    public void PushDebugGroup(ReadOnlySpanUtf8 name, in RgbaFloat color = default)
    {
        EnsureRecording();
        if (Device.Adapter.Manager.IsDebugEnabled) PushDebugGroupCore(Util.GetNativeString(name.Bytes, stackalloc byte[Util.MaxStackString]), color);
    }

    /// <summary>
    /// Ends the group begun by the last <see cref="PushDebugGroup(string, in RgbaFloat)"/>.
    /// </summary>
    /// <exception cref="GraphicsException">No recording has begun.</exception>
    public void PopDebugGroup()
    {
        EnsureRecording();
        PopDebugGroupCore();
    }

    /// <summary>
    /// Inserts a marker, shown by the graphics debuggers. It does nothing when <see cref="GraphicsManager.IsDebugEnabled"/> is false.
    /// </summary>
    /// <param name="name">The name of the marker.</param>
    /// <param name="color">The color of the marker.</param>
    /// <exception cref="GraphicsException">No recording has begun.</exception>
    public void InsertDebugMarker(string name, in RgbaFloat color = default)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(name);
        if (Device.Adapter.Manager.IsDebugEnabled) InsertDebugMarkerCore(Util.GetNativeString(name, stackalloc byte[Util.MaxStackString]), color);
    }

    /// <inheritdoc cref="InsertDebugMarker(string, in RgbaFloat)" />
    public void InsertDebugMarker(ReadOnlySpanUtf8 name, in RgbaFloat color = default)
    {
        EnsureRecording();
        if (Device.Adapter.Manager.IsDebugEnabled) InsertDebugMarkerCore(Util.GetNativeString(name.Bytes, stackalloc byte[Util.MaxStackString]), color);
    }

    private void EnsureRecording()
    {
        if (State != CommandBufferState.Recording) ThrowNotRecording();
        if (_retiredImagesVersion != Device.RetiredImagesVersion) CheckRetiredImages();
    }

    // The images of a window are destroyed by its swapchain. Vulkan can then only reset a command buffer that uses one.
    private void CheckRetiredImages()
    {
        _retiredImagesVersion = Device.RetiredImagesVersion;
        if (!_recording!.Resources.HasRetiredImage()) return;
        ReleaseRecording();
        ResourceTracker.ThrowRetired();
    }

    private void EnsureCanUse(GraphicsDeviceObject resource)
    {
        EnsureRecording();
        Device.ThrowIfCannotUse(resource);
    }

    private Framebuffer EnsureFramebuffer([CallerMemberName] string? caller = null)
    {
        EnsureRecording();
        return _framebuffer ?? throw new GraphicsException($"Cannot use {caller}. There is no Framebuffer bound.");
    }

    private void EnsureIndexBuffer()
    {
        if (_indexBuffer is null) throw new GraphicsException("An index buffer must be set before an indexed draw.");
    }

    private static uint GetIndexSize(IndexFormat format) => format == IndexFormat.UInt16 ? 2u : 4u;

    private void ThrowNotRecording()
    {
        ThrowIfDisposed();
        throw new GraphicsException($"{nameof(CommandBuffer)}.{nameof(Begin)} must be called before the commands.");
    }

    private static void ValidateIndirect(DeviceBuffer indirectBuffer, uint offset, ulong size)
    {
        if ((indirectBuffer.Usage & BufferUsage.IndirectBuffer) == 0)
        {
            throw new GraphicsException($"{nameof(indirectBuffer)} parameter must have been created with BufferUsage.IndirectBuffer. Instead, it was {indirectBuffer.Usage}.");
        }
        if (offset % 4 != 0) throw new GraphicsException($"{nameof(offset)} must be a multiple of 4.");
        if (offset + size > indirectBuffer.SizeInBytes)
        {
            throw new GraphicsException($"The {size} bytes of arguments at the offset {offset} are not in the buffer of {indirectBuffer.SizeInBytes} bytes.");
        }
    }

    private void ValidateInstanceStart(uint instanceStart)
    {
        if (instanceStart != 0 && _graphics.Pipeline is { HasInstanceDivisor: true } && !Device.Adapter.SupportsFirstInstanceWithDivisor)
        {
            throw new GraphicsException("The adapter does not support a first instance other than 0 with a vertex layout whose InstanceStepRate is above 1.");
        }
    }

    private void ValidateIndirectDraws(DeviceBuffer indirectBuffer, uint offset, uint drawCount, uint stride, uint argumentSize)
    {
        if (drawCount > 1 && (Device.Features & GraphicsFeatures.MultiDrawIndirect) == 0)
        {
            throw new GraphicsException("Indirect draws with a draw count above 1 require GraphicsFeatures.MultiDrawIndirect.");
        }
        if (stride < argumentSize || stride % 4 != 0)
        {
            throw new GraphicsException($"{nameof(stride)} parameter must be a multiple of 4, and cannot be smaller than the size of the corresponding argument structure.");
        }
        if (drawCount > Device.Adapter.VkLimits.maxDrawIndirectCount)
        {
            throw new GraphicsException($"The adapter cannot execute more than {Device.Adapter.VkLimits.maxDrawIndirectCount} indirect draws at once.");
        }
        ValidateIndirect(indirectBuffer, offset, drawCount == 0 ? 0 : (ulong)(drawCount - 1) * stride + argumentSize);
    }
}
