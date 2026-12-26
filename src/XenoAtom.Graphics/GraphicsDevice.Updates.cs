// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Runtime.CompilerServices;
using System.Threading;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

// The access of the CPU to the resources
public sealed unsafe partial class GraphicsDevice
{
    /// <summary>
    /// Gives access to the memory of a buffer, or of the first subresource of a texture.
    /// </summary>
    /// <param name="resource">A <see cref="DeviceBuffer"/> or a <see cref="Texture"/>.</param>
    /// <param name="mode">The accesses that will be made.</param>
    /// <returns>The mapped memory, valid until <see cref="Unmap(IMappableResource)"/>.</returns>
    /// <inheritdoc cref="Map(IMappableResource, MapMode, uint)" path="/exception" />
    /// <inheritdoc cref="Map(IMappableResource, MapMode, uint)" path="/remarks" />
    public MappedResource Map(IMappableResource resource, MapMode mode) => Map(resource, mode, 0);

    /// <summary>
    /// Gives access to the memory of a subresource.
    /// </summary>
    /// <param name="resource">A <see cref="DeviceBuffer"/> or a <see cref="Texture"/>.</param>
    /// <param name="mode">The accesses that will be made.</param>
    /// <param name="subresource">The subresource: see <see cref="Texture.CalculateSubresource"/>. It is 0 for a buffer.</param>
    /// <returns>The mapped memory, valid until <see cref="Unmap(IMappableResource, uint)"/>.</returns>
    /// <exception cref="GraphicsException">The resource cannot be mapped with this mode or belongs to another device, or the subresource does not exist.</exception>
    /// <exception cref="ObjectDisposedException">The resource is disposed.</exception>
    /// <remarks>
    /// <para>This does not wait for the GPU. Before a read, wait for the submission that writes the resource. Before a write, wait for the submissions that use it.</para>
    /// <para>Each map needs its unmap: until then, the memory stays valid, even when the resource is disposed.</para>
    /// </remarks>
    public MappedResource Map(IMappableResource resource, MapMode mode, uint subresource)
    {
        ThrowIfCannotUse(resource?.DeviceObject);
        if (resource is DeviceBuffer buffer)
        {
            if ((buffer.Usage & BufferUsage.Dynamic) != BufferUsage.Dynamic
                && (buffer.Usage & BufferUsage.Staging) != BufferUsage.Staging)
            {
                throw new GraphicsException("Buffers must have the Staging or Dynamic usage flag to be mapped.");
            }
            if (subresource != 0)
            {
                throw new GraphicsException("Subresource must be 0 for Buffer resources.");
            }
            if ((mode == MapMode.Read || mode == MapMode.ReadWrite) && (buffer.Usage & BufferUsage.Staging) == 0)
            {
                throw new GraphicsException(
                    $"{nameof(MapMode)}.{nameof(MapMode.Read)} and {nameof(MapMode)}.{nameof(MapMode.ReadWrite)} can only be used on buffers created with {nameof(BufferUsage)}.{nameof(BufferUsage.Staging)}.");
            }
        }
        else if (resource is Texture tex)
        {
            if ((tex.Usage & TextureUsage.Staging) == 0)
            {
                throw new GraphicsException("Texture must have the Staging usage flag to be mapped.");
            }
            if (subresource >= tex.ArrayLayers * tex.MipLevels)
            {
                throw new GraphicsException(
                    "Subresource must be less than the number of subresources in the Texture being mapped.");
            }
        }

        var mapped = resource.DeviceObject;
        GetMappedRegion(resource, subresource, out var memory, out var layout);
        mapped.AddReference();
        try
        {
            if (mode != MapMode.Write) MemoryAllocator.Invalidate(memory, layout.Offset, layout.Size);
        }
        catch
        {
            mapped.ReleaseReference();
            throw;
        }
        Interlocked.Increment(ref GetMapCount(resource, subresource));
        return new MappedResource(resource, mode, (nint)(memory.MappedPointer + layout.Offset), layout.Size, subresource, layout.RowPitch, layout.DepthPitch);
    }

    /// <summary>
    /// Gives a typed access to the memory of a buffer, or of the first subresource of a texture.
    /// </summary>
    /// <typeparam name="T">The type of the elements.</typeparam>
    /// <inheritdoc cref="Map(IMappableResource, MapMode)" />
    public MappedResourceView<T> Map<T>(IMappableResource resource, MapMode mode) where T : unmanaged => Map<T>(resource, mode, 0);

    /// <summary>
    /// Gives a typed access to the memory of a subresource.
    /// </summary>
    /// <typeparam name="T">The type of the elements. There cannot be more than <see cref="int.MaxValue"/> of them.</typeparam>
    /// <inheritdoc cref="Map(IMappableResource, MapMode, uint)" />
    public MappedResourceView<T> Map<T>(IMappableResource resource, MapMode mode, uint subresource) where T : unmanaged
    {
        var mapped = Map(resource, mode, subresource);
        try
        {
            return new MappedResourceView<T>(mapped);
        }
        catch
        {
            Unmap(resource, subresource);
            throw;
        }
    }

    /// <summary>
    /// Ends the access to a buffer, or to the first subresource of a texture. The GPU sees what was written.
    /// </summary>
    /// <param name="resource">The mapped resource.</param>
    /// <inheritdoc cref="Unmap(IMappableResource, uint)" path="/exception" />
    public void Unmap(IMappableResource resource) => Unmap(resource, 0);

    /// <summary>
    /// Ends the access to a subresource. The GPU sees what was written.
    /// </summary>
    /// <param name="resource">The mapped resource.</param>
    /// <param name="subresource">The mapped subresource.</param>
    /// <exception cref="GraphicsException">The subresource is not mapped.</exception>
    /// <exception cref="ObjectDisposedException">The device is disposed.</exception>
    public void Unmap(IMappableResource resource, uint subresource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ThrowIfDisposed();
        var mapped = resource.DeviceObject;
        ref var mapCount = ref GetMapCount(resource, subresource);
        var count = Volatile.Read(ref mapCount);
        while (true)
        {
            if (count == 0 || mapped.Device != this) throw new GraphicsException("The subresource is not mapped by this device.");
            var previous = Interlocked.CompareExchange(ref mapCount, count - 1, count);
            if (previous == count) break;
            count = previous;
        }

        try
        {
            GetMappedRegion(resource, subresource, out var memory, out var layout);
            MemoryAllocator.Flush(memory, layout.Offset, layout.Size);
        }
        finally
        {
            mapped.ReleaseReference();
        }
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
    public void UpdateBuffer<T>(DeviceBuffer buffer, uint bufferOffsetInBytes, in T source) where T : unmanaged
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
    public void UpdateBuffer<T>(DeviceBuffer buffer, uint bufferOffsetInBytes, ReadOnlySpan<T> source) where T : unmanaged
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
    /// <exception cref="GraphicsException">The data does not fit in the buffer, or the buffer belongs to another device.</exception>
    /// <exception cref="ObjectDisposedException">The buffer is disposed.</exception>
    /// <remarks>
    /// <para>The data is copied before this method returns. The commands submitted before the call do not see it, those submitted after do.</para>
    /// <para>This does not hold for a buffer with <see cref="BufferUsage.Dynamic"/> or <see cref="BufferUsage.Staging"/>: it is written at once, also when the GPU uses it.</para>
    /// </remarks>
    public void UpdateBuffer(DeviceBuffer buffer, uint bufferOffsetInBytes, nint source, uint sizeInBytes)
    {
        ThrowIfCannotUse(buffer);
        if ((ulong)bufferOffsetInBytes + sizeInBytes > buffer.SizeInBytes)
        {
            throw new GraphicsException(
                $"The data size given to {nameof(UpdateBuffer)} is too large. The given buffer can only hold {buffer.SizeInBytes} total bytes. The requested update would require {(ulong)bufferOffsetInBytes + sizeInBytes} bytes.");
        }
        if (sizeInBytes == 0) return;
        ArgumentNullException.ThrowIfNull((void*)source, nameof(source));

        if (buffer.IsHostVisible)
        {
            // Another thread can dispose it meanwhile
            buffer.AddReference();
            try
            {
                Unsafe.CopyBlockUnaligned(buffer.Memory.MappedPointer + bufferOffsetInBytes, (void*)source, sizeInBytes);
                MemoryAllocator.Flush(buffer.Memory, bufferOffsetInBytes, sizeInBytes);
            }
            finally
            {
                buffer.ReleaseReference();
            }
            return;
        }

        lock (_uploadLock)
        {
            GetUploadRecording().UpdateBuffer(buffer, bufferOffsetInBytes, (void*)source, sizeInBytes);
            if (!SubmitLargeUploads()) return;
        }
        Refresh();
    }

    /// <summary>
    /// Updates a region of a texture with several values.
    /// </summary>
    /// <typeparam name="T">The type of the values.</typeparam>
    /// <param name="texture">The texture.</param>
    /// <param name="source">The texels, without padding between the rows. A row of a compressed format is a row of blocks.</param>
    /// <param name="x">The first column of the region.</param>
    /// <param name="y">The first row of the region.</param>
    /// <param name="z">The first slice of the region.</param>
    /// <param name="width">The width of the region.</param>
    /// <param name="height">The height of the region.</param>
    /// <param name="depth">The depth of the region.</param>
    /// <param name="mipLevel">The mip level.</param>
    /// <param name="arrayLayer">The array layer. An element of a cube map has 6 of them.</param>
    /// <inheritdoc cref="UpdateTexture(Texture, nint, uint, uint, uint, uint, uint, uint, uint, uint, uint)" />
    public void UpdateTexture<T>(Texture texture, ReadOnlySpan<T> source, uint x, uint y, uint z, uint width, uint height, uint depth, uint mipLevel, uint arrayLayer) where T : unmanaged
    {
        fixed (T* pSource = source)
        {
            UpdateTexture(texture, (nint)pSource, checked((uint)source.Length * (uint)sizeof(T)), x, y, z, width, height, depth, mipLevel, arrayLayer);
        }
    }

    /// <inheritdoc cref="UpdateTexture{T}(Texture, ReadOnlySpan{T}, uint, uint, uint, uint, uint, uint, uint, uint)" />
    public void UpdateTexture<T>(Texture texture, T[] source, uint x, uint y, uint z, uint width, uint height, uint depth, uint mipLevel, uint arrayLayer) where T : unmanaged
        => UpdateTexture(texture, (ReadOnlySpan<T>)source, x, y, z, width, height, depth, mipLevel, arrayLayer);

    /// <summary>
    /// Updates a region of a texture.
    /// </summary>
    /// <param name="texture">The texture.</param>
    /// <param name="source">The texels, without padding between the rows. A row of a compressed format is a row of blocks.</param>
    /// <param name="sizeInBytes">The size of the data.</param>
    /// <param name="x">The first column of the region.</param>
    /// <param name="y">The first row of the region.</param>
    /// <param name="z">The first slice of the region.</param>
    /// <param name="width">The width of the region.</param>
    /// <param name="height">The height of the region.</param>
    /// <param name="depth">The depth of the region.</param>
    /// <param name="mipLevel">The mip level.</param>
    /// <param name="arrayLayer">The array layer. An element of a cube map has 6 of them.</param>
    /// <exception cref="ArgumentNullException">The data is null.</exception>
    /// <exception cref="GraphicsException">
    /// The region is empty or not in the texture, the data is too small, or the texture has several samples, is external or belongs to another device.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The texture is disposed.</exception>
    /// <remarks>
    /// <para>The data is copied before this method returns. The commands submitted before the call do not see it, those submitted after do.</para>
    /// <para>This does not hold for a texture with <see cref="TextureUsage.Staging"/>: it is written at once, also when the GPU uses it.</para>
    /// <para>The data of a depth texture has only the depth, in 4 bytes per texel for the formats with a stencil: see <see cref="PixelFormat.D32_Float_S8_UInt"/>. The stencil does not change.</para>
    /// </remarks>
    public void UpdateTexture(Texture texture, nint source, uint sizeInBytes, uint x, uint y, uint z, uint width, uint height, uint depth, uint mipLevel, uint arrayLayer)
    {
        ThrowIfCannotUse(texture);
        if (texture.IsExternal || texture.Owner is not null)
        {
            throw new GraphicsException(FormatHelpers.IsPlanarFormat(texture.Format)
                ? $"An external planar texture can be updated only while it is acquired: update a non-external planar texture with {nameof(UpdateTexture)} and copy it with {nameof(CommandBuffer)}.{nameof(CommandBuffer.CopyTexture)}."
                : $"An external texture or the image of a swapchain can be updated only while it is acquired: use {nameof(CommandBuffer)}.{nameof(CommandBuffer.CopyTexture)} with a staging texture.");
        }
        ValidateUpdateTextureParameters(texture, sizeInBytes, x, y, z, width, height, depth, mipLevel, arrayLayer);
        ArgumentNullException.ThrowIfNull((void*)source, nameof(source));

        if (texture.IsStaging)
        {
            texture.AddReference();
            try
            {
                var layout = texture.GetStagingLayout(mipLevel, arrayLayer);
                var rowPitch = FormatHelpers.GetRowPitch(width, texture.Format);
                Util.CopyTextureRegion((byte*)source, rowPitch, FormatHelpers.GetDepthPitch(rowPitch, height, texture.Format),
                    texture.Memory.MappedPointer + layout.Offset + layout.GetTexelOffset(texture.Format, x, y, z), layout.RowPitch, layout.DepthPitch,
                    rowPitch, FormatHelpers.GetNumRows(height, texture.Format), depth);
                MemoryAllocator.Flush(texture.Memory, layout.Offset, layout.Size);
            }
            finally
            {
                texture.ReleaseReference();
            }
            return;
        }

        lock (_uploadLock)
        {
            GetUploadRecording().UpdateTexture(texture, (void*)source, x, y, z, width, height, depth, mipLevel, arrayLayer);
            if (!SubmitLargeUploads()) return;
        }
        Refresh();
    }

    /// <summary>
    /// Gives its first layout to an image, before any other use. A target is also cleared.
    /// </summary>
    internal void InitializeTexture(Texture texture)
    {
        lock (_uploadLock)
        {
            var recording = GetUploadRecording();
            recording.Resources.AddNewImage(texture.Tracking!, texture);
            if ((texture.Usage & (TextureUsage.RenderTarget | TextureUsage.DepthStencil)) != 0) recording.ClearTexture(texture);
        }
    }

    private static ref int GetMapCount(IMappableResource resource, uint subresource)
    {
        if (resource is Texture { MapCounts: { } counts } && subresource < counts.Length) return ref counts[subresource];
        if (resource is DeviceBuffer buffer && subresource == 0) return ref buffer.MapCount;
        throw new GraphicsException("The resource has no such subresource to map.");
    }

    private static void GetMappedRegion(IMappableResource resource, uint subresource, out VkMemoryAllocation memory, out StagingLayout layout)
    {
        if (resource is DeviceBuffer buffer)
        {
            memory = buffer.Memory;
            layout = new StagingLayout(0, 0, 0, buffer.SizeInBytes);
        }
        else
        {
            var texture = (Texture)resource;
            memory = texture.Memory;
            layout = texture.GetStagingLayout(subresource % texture.MipLevels, subresource / texture.MipLevels);
        }
    }

    private static void ValidateUpdateTextureParameters(Texture texture, uint sizeInBytes, uint x, uint y, uint z, uint width, uint height, uint depth, uint mipLevel, uint arrayLayer)
    {
        if (mipLevel >= texture.MipLevels)
        {
            throw new GraphicsException($"{nameof(mipLevel)} ({mipLevel}) must be less than the Texture's mip level count ({texture.MipLevels}).");
        }
        if (arrayLayer >= texture.ActualArrayLayers)
        {
            throw new GraphicsException($"{nameof(arrayLayer)} ({arrayLayer}) must be less than the Texture's effective array layer count ({texture.ActualArrayLayers}).");
        }

        if (width == 0 || height == 0 || depth == 0) throw new GraphicsException("The given region is empty.");
        if (texture.SampleCount != TextureSampleCount.Count1) throw new GraphicsException("A texture with several samples cannot be updated: only a draw can write its samples.");

        // The size of a compressed mip level does not have to be a multiple of the size of a block, but its data is
        Util.GetMipDimensions(texture, mipLevel, out var mipWidth, out var mipHeight, out var mipDepth);
        if (FormatHelpers.IsPlanarFormat(texture.Format))
        {
            if ((ulong)x + width > mipWidth || (ulong)y + height > mipHeight || (ulong)z + depth > mipDepth)
            {
                throw new GraphicsException("The given region does not fit into the Texture.");
            }
            if ((x & 1) != 0 || (y & 1) != 0 || (width & 1) != 0 || (height & 1) != 0)
            {
                throw new GraphicsException($"Updates to the planar format {texture.Format} require an even offset and size.");
            }
        }
        else
        {
            var blockSize = FormatHelpers.GetBlockSize(texture.Format);
            if ((ulong)x + width > Util.AlignUp(mipWidth, blockSize) || (ulong)y + height > Util.AlignUp(mipHeight, blockSize) || (ulong)z + depth > mipDepth)
            {
                throw new GraphicsException("The given region does not fit into the Texture.");
            }
            if (x % blockSize != 0 || y % blockSize != 0 || (width % blockSize != 0 && x + width < mipWidth) || (height % blockSize != 0 && y + height < mipHeight))
            {
                throw new GraphicsException("Updates to block-compressed textures must use a region that is block-size aligned and sized.");
            }
        }

        var expectedSize = FormatHelpers.GetRegionSize(width, height, depth, texture.Format);
        if (sizeInBytes < expectedSize)
        {
            throw new GraphicsException(
                $"The data size is less than expected for the given update region. At least {expectedSize} bytes must be provided, but only {sizeInBytes} were.");
        }
    }
}
