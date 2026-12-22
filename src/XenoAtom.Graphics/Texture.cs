// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Threading;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// An image that the GPU can access, or a buffer with the same shape that the CPU can access for a texture with <see cref="TextureUsage.Staging"/>.
/// See <see cref="TextureDescription"/>.
/// </summary>
/// <remarks>
/// <para>It owns its native image or buffer, and its memory, except when it is created by <see cref="GraphicsDevice.WrapTexture"/>.</para>
/// <para>The library manages the layout of the image. It has a meaning for the caller only outside of the library: see <see cref="IsExternal"/>.</para>
/// </remarks>
public sealed unsafe partial class Texture : GraphicsDeviceObject, IMappableResource
{
    // An image, or a buffer when the texture is a staging one
    internal readonly VkImage VkImage;
    internal readonly VkBuffer VkStagingBuffer;
    internal readonly VkMemoryAllocation Memory;
    internal readonly VkFormat VkFormat;
    internal readonly VkImageUsageFlags VkUsage;
    internal readonly VkImageTiling VkTiling;
    internal readonly uint ActualArrayLayers;

    // Null for a staging texture
    internal readonly TrackedImage? Tracking;

    private readonly bool _ownsImage;
    private long _fullView;

    internal Texture(GraphicsDevice device, in TextureDescription description) : this(device, description,
        VkFormats.VdToVkPixelFormat(description.Format, (description.Usage & TextureUsage.DepthStencil) != 0))
    {
        if (IsStaging)
        {
            var bufferInfo = new VkBufferCreateInfo
            {
                usage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT | VK_BUFFER_USAGE_TRANSFER_DST_BIT,
                
                // vkCmdFillBuffer clears a multiple of 4 bytes
                size = Util.AlignUp(checked(Util.ComputeArrayLayerSize(this) * ArrayLayers), 4)
            };
            vkCreateBuffer(device.VkDevice, bufferInfo, null, out VkStagingBuffer).VkCheck("Unable to create the buffer of a staging texture.");
            try
            {
                Memory = device.MemoryAllocator.AllocateFor(VkStagingBuffer, VkMemoryKind.Staging);
            }
            catch
            {
                vkDestroyBuffer(device.VkDevice, VkStagingBuffer, null);
                throw;
            }
            return;
        }

        var info = new VkImageCreateInfo
        {
            mipLevels = MipLevels,
            arrayLayers = ActualArrayLayers,
            imageType = VkFormats.VdToVkTextureType(Kind),
            initialLayout = VK_IMAGE_LAYOUT_UNDEFINED,
            usage = VkUsage,
            tiling = VK_IMAGE_TILING_OPTIMAL,
            format = VkFormat,
            extent = new(Width, Height, Depth),
            samples = VkFormats.VdToVkSampleCount(SampleCount)
        };
        if ((Usage & TextureUsage.MutableFormat) != 0) info.flags |= VK_IMAGE_CREATE_MUTABLE_FORMAT_BIT;
        if ((Usage & TextureUsage.Cubemap) != 0) info.flags |= VK_IMAGE_CREATE_CUBE_COMPATIBLE_BIT;

        vkCreateImage(device.VkDevice, info, null, out VkImage).VkCheck("Unable to create an image.");
        _ownsImage = true;
        try
        {
            Memory = device.MemoryAllocator.AllocateFor(VkImage, VkMemoryKind.Device);
        }
        catch
        {
            vkDestroyImage(device.VkDevice, VkImage, null);
            throw;
        }

        Tracking = CreateTracking(GetRestingLayout(Usage));
        device.InitializeTexture(this);
    }

    /// <summary>
    /// Wraps an image owned by a swapchain. It has a single mip level and a single layer. The swapchain calls <see cref="GraphicsDevice.InitializeTexture"/> when it can use it.
    /// </summary>
    internal Texture(GraphicsDevice device, VkImage image, VkFormat format, uint width, uint height, VkImageLayout restingLayout)
        : this(device, TextureDescription.Texture2D(width, height, 1, 1, VkFormats.VkToVdPixelFormat(format), TextureUsage.RenderTarget), format)
    {
        VkImage = image;
        Tracking = CreateTracking(restingLayout);
    }

    private Texture(GraphicsDevice device, in TextureDescription description, VkFormat format) : base(device)
    {
        Width = description.Width;
        Height = description.Height;
        Depth = description.Depth;
        MipLevels = description.MipLevels;
        ArrayLayers = description.ArrayLayers;
        Format = description.Format;
        Usage = description.Usage;
        Kind = description.Kind;
        SampleCount = description.SampleCount;
        ActualArrayLayers = (Usage & TextureUsage.Cubemap) != 0 ? ArrayLayers * 6 : ArrayLayers;
        VkFormat = format;
        VkUsage = VkFormats.VdToVkTextureUsage(Usage);
        VkTiling = VK_IMAGE_TILING_OPTIMAL;
    }

    /// <summary>
    /// Gets the native <c>VkImage</c>, or the native <c>VkBuffer</c> of a texture with <see cref="TextureUsage.Staging"/>.
    /// </summary>
    public nint Handle => IsStaging ? VkStagingBuffer.Value.Handle : VkImage.Value.Handle;

    /// <summary>
    /// Gets the format of the texels.
    /// </summary>
    public PixelFormat Format { get; }

    /// <summary>
    /// Gets the width of the first mip level, in texels.
    /// </summary>
    public uint Width { get; }

    /// <summary>
    /// Gets the height of the first mip level, in texels.
    /// </summary>
    public uint Height { get; }

    /// <summary>
    /// Gets the depth of the first mip level, in texels.
    /// </summary>
    public uint Depth { get; }

    /// <summary>
    /// Gets the count of mip levels.
    /// </summary>
    public uint MipLevels { get; }

    /// <summary>
    /// Gets the count of array layers. An element of a cube map counts for one.
    /// </summary>
    public uint ArrayLayers { get; }

    /// <summary>
    /// Gets the permitted uses of the texture.
    /// </summary>
    public TextureUsage Usage { get; }

    /// <summary>
    /// Gets the kind of the texture.
    /// </summary>
    public TextureKind Kind { get; }

    /// <summary>
    /// Gets the count of samples of a texel.
    /// </summary>
    public TextureSampleCount SampleCount { get; }

    internal bool IsStaging => (Usage & TextureUsage.Staging) != 0;

    /// <summary>
    /// Calculates the index of a subresource, for <see cref="GraphicsDevice.Map(IMappableResource, MapMode, uint)"/>.
    /// </summary>
    /// <param name="mipLevel">The mip level.</param>
    /// <param name="arrayLayer">The array layer.</param>
    /// <returns>The index of the subresource.</returns>
    public uint CalculateSubresource(uint mipLevel, uint arrayLayer) => arrayLayer * MipLevels + mipLevel;

    /// <summary>
    /// Gets where a subresource of a staging texture is in its buffer.
    /// </summary>
    internal StagingLayout GetStagingLayout(uint mipLevel, uint arrayLayer)
    {
        Util.GetMipDimensions(this, mipLevel, out var width, out var height, out var depth);
        var rowPitch = FormatHelpers.GetRowPitch(width, Format);
        var depthPitch = FormatHelpers.GetDepthPitch(rowPitch, height, Format);
        return new StagingLayout(Util.ComputeArrayLayerSize(this) * arrayLayer + Util.ComputeMipOffset(this, mipLevel), rowPitch, depthPitch, depthPitch * depth);
    }

    /// <summary>
    /// Gets a view of all the texture. It is a part of the texture, so that a texture is not kept alive by its own view.
    /// </summary>
    internal VkImageView GetFullView()
    {
        var view = Volatile.Read(ref _fullView);
        if (view == 0)
        {
            var created = TextureView.CreateNativeView(this, new TextureViewDescription(this));
            view = Interlocked.CompareExchange(ref _fullView, created.Value.Handle, 0);
            if (view == 0) return created;
            vkDestroyImageView(Device.VkDevice, created, null);
        }
        return new VkImageView(new((nint)view));
    }

    private protected override void SetNativeName(string name)
        => Device.SetNativeName(IsStaging ? VK_OBJECT_TYPE_BUFFER : VK_OBJECT_TYPE_IMAGE, Handle, name);

    internal override void DestroyNative()
    {
        if (_fullView != 0) vkDestroyImageView(Device.VkDevice, new VkImageView(new((nint)_fullView)), null);
        if (IsStaging)
        {
            vkDestroyBuffer(Device.VkDevice, VkStagingBuffer, null);
        }
        else if (_ownsImage)
        {
            vkDestroyImage(Device.VkDevice, VkImage, null);
        }
        Device.MemoryAllocator.Free(Memory);
    }

    private TrackedImage CreateTracking(VkImageLayout restingLayout)
    {
        var aspect = (Usage & TextureUsage.DepthStencil) == 0 ? VK_IMAGE_ASPECT_COLOR_BIT
            : FormatHelpers.IsStencilFormat(Format) ? VK_IMAGE_ASPECT_DEPTH_BIT | VK_IMAGE_ASPECT_STENCIL_BIT
            : VK_IMAGE_ASPECT_DEPTH_BIT;
        return new TrackedImage(Id, VkImage, aspect, MipLevels, ActualArrayLayers, restingLayout) { ExternalTexture = IsExternal ? this : null };
    }

    // The layout between command buffers is the one of the most common use, so that this use needs no barrier.
    private static VkImageLayout GetRestingLayout(TextureUsage usage)
    {
        if ((usage & TextureUsage.Storage) != 0) return VK_IMAGE_LAYOUT_GENERAL;
        if ((usage & TextureUsage.Sampled) != 0) return VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
        if ((usage & TextureUsage.RenderTarget) != 0) return VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;
        if ((usage & TextureUsage.DepthStencil) != 0) return VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;
        return VK_IMAGE_LAYOUT_GENERAL;
    }
}

/// <summary>
/// Where a subresource of a staging texture is in its buffer, in bytes.
/// </summary>
internal readonly record struct StagingLayout(uint Offset, uint RowPitch, uint DepthPitch, uint Size)
{
    /// <summary>
    /// Gets where a texel is, from the start of the subresource.
    /// </summary>
    public uint GetTexelOffset(PixelFormat format, uint x, uint y, uint z)
    {
        var blockSize = FormatHelpers.GetBlockSize(format);
        return z * DepthPitch + y / blockSize * RowPitch + x / blockSize * FormatHelpers.GetTexelBlockSizeInBytes(format);
    }
}
