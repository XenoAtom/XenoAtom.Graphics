// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Vk;

// The transfer commands. They are recorded outside of the rendering passes.
internal sealed unsafe partial class CommandRecording
{
    // Enough for the texels of all the formats
    private const uint TexelAlignment = 16;

    public void UpdateBuffer(DeviceBuffer destination, uint offset, void* source, uint size)
    {
        var data = AllocateUpload(size, 4, out var uploadBuffer, out var uploadOffset);
        Unsafe.CopyBlockUnaligned(data, source, size);
        CopyBuffer(uploadBuffer, uploadOffset, destination, offset, size);
    }

    public void CopyBuffer(DeviceBuffer source, uint sourceOffset, DeviceBuffer destination, uint destinationOffset, uint size)
    {
        Resources.UseBuffer(source.Id, source, ResourceAccess.CopySource);
        CopyBuffer(source.VkBuffer, sourceOffset, destination, destinationOffset, size);
    }

    public void UpdateTexture(Texture destination, void* source, uint x, uint y, uint z, uint width, uint height, uint depth, uint mipLevel, uint arrayLayer)
    {
        // The caller has the data in a span, or gave its size in 32 bits
        var size = checked((uint)FormatHelpers.GetRegionSize(width, height, depth, destination.Format));
        var data = AllocateUpload(size, TexelAlignment, out var uploadBuffer, out var uploadOffset);
        Unsafe.CopyBlockUnaligned(data, source, size);

        UseImage(destination, mipLevel, arrayLayer, 1, ResourceAccess.CopyDestination);
        FlushBarriers();
        if (FormatHelpers.IsPlanarFormat(destination.Format))
        {
            var plane0Bytes = checked(width * height * FormatSizeHelpers.GetSizeInBytes(FormatHelpers.GetPlaneFormat(destination.Format, 0)));
            var regions = stackalloc VkBufferImageCopy[2];
            regions[0] = new VkBufferImageCopy
            {
                bufferOffset = uploadOffset,
                bufferRowLength = width,
                bufferImageHeight = height,
                imageSubresource = new VkImageSubresourceLayers { aspectMask = VK_IMAGE_ASPECT_PLANE_0_BIT, mipLevel = mipLevel, baseArrayLayer = arrayLayer, layerCount = 1 },
                imageOffset = new VkOffset3D((int)x, (int)y, 0),
                imageExtent = new VkExtent3D(width, height, 1)
            };
            regions[1] = new VkBufferImageCopy
            {
                bufferOffset = uploadOffset + plane0Bytes,
                bufferRowLength = width / 2,
                bufferImageHeight = height / 2,
                imageSubresource = new VkImageSubresourceLayers { aspectMask = VK_IMAGE_ASPECT_PLANE_1_BIT, mipLevel = mipLevel, baseArrayLayer = arrayLayer, layerCount = 1 },
                imageOffset = new VkOffset3D((int)(x / 2), (int)(y / 2), 0),
                imageExtent = new VkExtent3D(width / 2, height / 2, 1)
            };
            vkCmdCopyBufferToImage(CommandBuffer, uploadBuffer, destination.VkImage, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 2, regions);
            return;
        }
        var region = GetBufferImageCopy(destination, uploadOffset, width, height, x, y, z, mipLevel, arrayLayer, width, height, depth);
        vkCmdCopyBufferToImage(CommandBuffer, uploadBuffer, destination.VkImage, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &region);
    }

    public void CopyTexture(
        Texture source, uint srcX, uint srcY, uint srcZ, uint srcMipLevel, uint srcBaseArrayLayer,
        Texture destination, uint dstX, uint dstY, uint dstZ, uint dstMipLevel, uint dstBaseArrayLayer,
        uint width, uint height, uint depth, uint layerCount)
    {
        if (source.IsStaging && destination.IsStaging)
        {
            CopyStagingTexture(source, srcX, srcY, srcZ, srcMipLevel, srcBaseArrayLayer, destination, dstX, dstY, dstZ, dstMipLevel, dstBaseArrayLayer, width, height, depth, layerCount);
            return;
        }

        if (!source.IsStaging && !destination.IsStaging)
        {
            var srcAspect = source.Tracking!.Aspect;
            var dstAspect = destination.Tracking!.Aspect;
            if (srcAspect != dstAspect)
            {
                throw new GraphicsException($"Source texture with aspect `{srcAspect}` and destination texture with aspect `{dstAspect}` must have the same aspect.");
            }

            var srcAccess = ResourceAccess.CopySource;
            var dstAccess = ResourceAccess.CopyDestination;
            if (source == destination && srcMipLevel == dstMipLevel && srcBaseArrayLayer < dstBaseArrayLayer + layerCount && dstBaseArrayLayer < srcBaseArrayLayer + layerCount)
            {
                // A subresource has one layout at a time
                srcAccess = dstAccess = ResourceAccess.CopyInPlace;
                UseImage(source, srcMipLevel, Math.Min(srcBaseArrayLayer, dstBaseArrayLayer),
                    Math.Max(srcBaseArrayLayer, dstBaseArrayLayer) - Math.Min(srcBaseArrayLayer, dstBaseArrayLayer) + layerCount, srcAccess);
            }
            else
            {
                UseImage(source, srcMipLevel, srcBaseArrayLayer, layerCount, srcAccess);
                UseImage(destination, dstMipLevel, dstBaseArrayLayer, layerCount, dstAccess);
            }
            FlushBarriers();

            if (FormatHelpers.IsPlanarFormat(source.Format))
            {
                var planarRegions = stackalloc VkImageCopy[2];
                planarRegions[0] = new VkImageCopy
                {
                    srcSubresource = new VkImageSubresourceLayers { aspectMask = VK_IMAGE_ASPECT_PLANE_0_BIT, mipLevel = srcMipLevel, baseArrayLayer = srcBaseArrayLayer, layerCount = layerCount },
                    srcOffset = new VkOffset3D((int)srcX, (int)srcY, 0),
                    dstSubresource = new VkImageSubresourceLayers { aspectMask = VK_IMAGE_ASPECT_PLANE_0_BIT, mipLevel = dstMipLevel, baseArrayLayer = dstBaseArrayLayer, layerCount = layerCount },
                    dstOffset = new VkOffset3D((int)dstX, (int)dstY, 0),
                    extent = new VkExtent3D(width, height, 1)
                };
                planarRegions[1] = new VkImageCopy
                {
                    srcSubresource = new VkImageSubresourceLayers { aspectMask = VK_IMAGE_ASPECT_PLANE_1_BIT, mipLevel = srcMipLevel, baseArrayLayer = srcBaseArrayLayer, layerCount = layerCount },
                    srcOffset = new VkOffset3D((int)(srcX / 2), (int)(srcY / 2), 0),
                    dstSubresource = new VkImageSubresourceLayers { aspectMask = VK_IMAGE_ASPECT_PLANE_1_BIT, mipLevel = dstMipLevel, baseArrayLayer = dstBaseArrayLayer, layerCount = layerCount },
                    dstOffset = new VkOffset3D((int)(dstX / 2), (int)(dstY / 2), 0),
                    extent = new VkExtent3D(width / 2, height / 2, 1)
                };
                vkCmdCopyImage(CommandBuffer, source.VkImage, srcAccess.Layout, destination.VkImage, dstAccess.Layout, 2, planarRegions);
                return;
            }

            var region = new VkImageCopy
            {
                srcSubresource = new VkImageSubresourceLayers { aspectMask = srcAspect, mipLevel = srcMipLevel, baseArrayLayer = srcBaseArrayLayer, layerCount = layerCount },
                srcOffset = new VkOffset3D((int)srcX, (int)srcY, (int)srcZ),
                dstSubresource = new VkImageSubresourceLayers { aspectMask = dstAspect, mipLevel = dstMipLevel, baseArrayLayer = dstBaseArrayLayer, layerCount = layerCount },
                dstOffset = new VkOffset3D((int)dstX, (int)dstY, (int)dstZ),
                extent = new VkExtent3D(width, height, depth)
            };
            vkCmdCopyImage(CommandBuffer, source.VkImage, srcAccess.Layout, destination.VkImage, dstAccess.Layout, 1, &region);
            return;
        }

        // One region per layer, because a layer of a staging texture has all its mip levels
        var regions = ArrayPool<VkBufferImageCopy>.Shared.Rent((int)layerCount);
        try
        {
            var (staging, image) = source.IsStaging ? (source, destination) : (destination, source);
            var (stagingX, stagingY, stagingZ, stagingMipLevel, stagingLayer) = source.IsStaging
                ? (srcX, srcY, srcZ, srcMipLevel, srcBaseArrayLayer)
                : (dstX, dstY, dstZ, dstMipLevel, dstBaseArrayLayer);
            var (imageX, imageY, imageZ, imageMipLevel, imageLayer) = source.IsStaging
                ? (dstX, dstY, dstZ, dstMipLevel, dstBaseArrayLayer)
                : (srcX, srcY, srcZ, srcMipLevel, srcBaseArrayLayer);
            Util.GetMipDimensions(staging, stagingMipLevel, out var stagingWidth, out var stagingHeight, out _);
            for (var layer = 0u; layer < layerCount; layer++)
            {
                var layout = staging.GetStagingLayout(stagingMipLevel, stagingLayer + layer);
                var offset = layout.Offset + layout.GetTexelOffset(staging.Format, stagingX, stagingY, stagingZ);
                if (offset % 4 != 0 && (image.Usage & TextureUsage.DepthStencil) != 0)
                {
                    throw new GraphicsException($"The copy of a depth texture must begin at a multiple of 4 bytes in the staging texture, but it begins at {offset}.");
                }
                regions[layer] = GetBufferImageCopy(image, offset, stagingWidth, stagingHeight, imageX, imageY, imageZ, imageMipLevel, imageLayer + layer, width, height, depth);
            }

            fixed (VkBufferImageCopy* pRegions = regions)
            {
                if (source.IsStaging)
                {
                    Resources.UseBuffer(source.Id, source, ResourceAccess.CopySource);
                    UseImage(destination, dstMipLevel, dstBaseArrayLayer, layerCount, ResourceAccess.CopyDestination);
                    FlushBarriers();
                    vkCmdCopyBufferToImage(CommandBuffer, source.VkStagingBuffer, destination.VkImage, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, layerCount, pRegions);
                }
                else
                {
                    UseImage(source, srcMipLevel, srcBaseArrayLayer, layerCount, ResourceAccess.CopySource);
                    WriteStagingTexture(destination);
                    FlushBarriers();
                    vkCmdCopyImageToBuffer(CommandBuffer, source.VkImage, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, destination.VkStagingBuffer, layerCount, pRegions);
                }
            }
        }
        finally
        {
            ArrayPool<VkBufferImageCopy>.Shared.Return(regions);
        }
    }

    public void ResolveTexture(Texture source, Texture destination)
    {
        var layers = new VkImageSubresourceLayers { aspectMask = VK_IMAGE_ASPECT_COLOR_BIT, layerCount = source.ActualArrayLayers };
        UseImage(source, 0, 0, layers.layerCount, ResourceAccess.CopySource);
        UseImage(destination, 0, 0, layers.layerCount, ResourceAccess.CopyDestination);
        FlushBarriers();
        var region = new VkImageResolve
        {
            srcSubresource = layers,
            dstSubresource = layers,
            extent = new VkExtent3D(source.Width, source.Height, source.Depth)
        };
        vkCmdResolveImage(CommandBuffer, source.VkImage, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, destination.VkImage, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &region);
    }

    /// <summary>
    /// Sets all the texture to zero.
    /// </summary>
    public void ClearTexture(Texture texture)
    {
        if (texture.IsStaging)
        {
            WriteStagingTexture(texture);
            FlushBarriers();
            vkCmdFillBuffer(CommandBuffer, texture.VkStagingBuffer, 0, VK_WHOLE_SIZE, 0);
            return;
        }

        var tracking = texture.Tracking!;
        Resources.UseImage(tracking, texture, new SubresourceRange(0, tracking.MipLevels, 0, tracking.Layers), ResourceAccess.CopyDestination);
        FlushBarriers();
        var range = new VkImageSubresourceRange { aspectMask = tracking.Aspect, levelCount = tracking.MipLevels, layerCount = tracking.Layers };
        if ((tracking.Aspect & VK_IMAGE_ASPECT_COLOR_BIT) != 0)
        {
            var color = new VkClearColorValue();
            vkCmdClearColorImage(CommandBuffer, texture.VkImage, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, &color, 1, &range);
        }
        else
        {
            var depthStencil = new VkClearDepthStencilValue();
            vkCmdClearDepthStencilImage(CommandBuffer, texture.VkImage, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, &depthStencil, 1, &range);
        }
    }

    public void GenerateMipmaps(Texture texture)
    {
        if (!_device.CanBlit(texture.VkFormat)) throw new GraphicsException($"The adapter cannot generate the mipmaps of a texture with the format {texture.Format}.");

        var filter = (_device.GetFormatFeatures(texture.VkFormat) & VK_FORMAT_FEATURE_SAMPLED_IMAGE_FILTER_LINEAR_BIT) != 0 ? VK_FILTER_LINEAR : VK_FILTER_NEAREST;
        for (var level = 1u; level < texture.MipLevels; level++)
        {
            UseImage(texture, level - 1, 0, texture.ActualArrayLayers, ResourceAccess.CopySource);
            UseImage(texture, level, 0, texture.ActualArrayLayers, ResourceAccess.CopyDestination);
            FlushBarriers();

            var region = new VkImageBlit
            {
                srcSubresource = new VkImageSubresourceLayers { aspectMask = VK_IMAGE_ASPECT_COLOR_BIT, mipLevel = level - 1, layerCount = texture.ActualArrayLayers },
                dstSubresource = new VkImageSubresourceLayers { aspectMask = VK_IMAGE_ASPECT_COLOR_BIT, mipLevel = level, layerCount = texture.ActualArrayLayers }
            };
            Util.GetMipDimensions(texture, level - 1, out var width, out var height, out var depth);
            region.srcOffsets[1] = new VkOffset3D((int)width, (int)height, (int)depth);
            Util.GetMipDimensions(texture, level, out width, out height, out depth);
            region.dstOffsets[1] = new VkOffset3D((int)width, (int)height, (int)depth);
            vkCmdBlitImage(CommandBuffer, texture.VkImage, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, texture.VkImage, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &region, filter);
        }
    }

    private void CopyBuffer(VkBuffer source, uint sourceOffset, DeviceBuffer destination, uint destinationOffset, uint size)
    {
        Resources.UseBuffer(destination.Id, destination, ResourceAccess.CopyDestination);
        if (destination.IsStaging) Resources.SetReadByHost(destination.Id, destination);
        FlushBarriers();
        var region = new VkBufferCopy { srcOffset = sourceOffset, dstOffset = destinationOffset, size = size };
        vkCmdCopyBuffer(CommandBuffer, source, destination.VkBuffer, 1, &region);
    }

    private void CopyStagingTexture(
        Texture source, uint srcX, uint srcY, uint srcZ, uint srcMipLevel, uint srcBaseArrayLayer,
        Texture destination, uint dstX, uint dstY, uint dstZ, uint dstMipLevel, uint dstBaseArrayLayer,
        uint width, uint height, uint depth, uint layerCount)
    {
        var rowSize = FormatHelpers.GetRowPitch(width, source.Format);
        var rowCount = FormatHelpers.GetNumRows(height, source.Format);

        // The rows of a slice are one region when nothing separates them
        var isContiguous = source.GetStagingLayout(srcMipLevel, srcBaseArrayLayer).RowPitch == rowSize && destination.GetStagingLayout(dstMipLevel, dstBaseArrayLayer).RowPitch == rowSize;
        var regionCount = checked((int)(layerCount * depth * (isContiguous ? 1 : rowCount)));
        const int MaxStackRegions = 32;
        var rented = regionCount > MaxStackRegions ? ArrayPool<VkBufferCopy>.Shared.Rent(regionCount) : null;
        Span<VkBufferCopy> regions = rented ?? stackalloc VkBufferCopy[MaxStackRegions];
        try
        {
            var count = 0;
            for (var layer = 0u; layer < layerCount; layer++)
            {
                var srcLayout = source.GetStagingLayout(srcMipLevel, srcBaseArrayLayer + layer);
                var dstLayout = destination.GetStagingLayout(dstMipLevel, dstBaseArrayLayer + layer);
                for (var z = 0u; z < depth; z++)
                {
                    var srcOffset = srcLayout.Offset + srcLayout.GetTexelOffset(source.Format, srcX, srcY, srcZ + z);
                    var dstOffset = dstLayout.Offset + dstLayout.GetTexelOffset(destination.Format, dstX, dstY, dstZ + z);
                    if (isContiguous)
                    {
                        regions[count++] = new VkBufferCopy { srcOffset = srcOffset, dstOffset = dstOffset, size = rowSize * rowCount };
                        continue;
                    }
                    for (var row = 0u; row < rowCount; row++)
                    {
                        regions[count++] = new VkBufferCopy { srcOffset = srcOffset + row * srcLayout.RowPitch, dstOffset = dstOffset + row * dstLayout.RowPitch, size = rowSize };
                    }
                }
            }

            Resources.UseBuffer(source.Id, source, ResourceAccess.CopySource);
            WriteStagingTexture(destination);
            FlushBarriers();
            fixed (VkBufferCopy* pRegions = regions) vkCmdCopyBuffer(CommandBuffer, source.VkStagingBuffer, destination.VkStagingBuffer, (uint)count, pRegions);
        }
        finally
        {
            if (rented is not null) ArrayPool<VkBufferCopy>.Shared.Return(rented);
        }
    }

    private void WriteStagingTexture(Texture texture)
    {
        Resources.UseBuffer(texture.Id, texture, ResourceAccess.CopyDestination);
        Resources.SetReadByHost(texture.Id, texture);
    }

    private void UseImage(Texture texture, uint mipLevel, uint baseLayer, uint layerCount, in ResourceAccess access)
        => Resources.UseImage(texture.Tracking!, texture, new SubresourceRange(mipLevel, 1, baseLayer, layerCount), access);

    // The width and the height of the buffer are in texels
    private static VkBufferImageCopy GetBufferImageCopy(Texture image, uint bufferOffset, uint bufferWidth, uint bufferHeight, uint x, uint y, uint z, uint mipLevel, uint layer, uint width, uint height, uint depth)
    {
        Util.GetMipDimensions(image, mipLevel, out var mipWidth, out var mipHeight, out _);
        Debug.Assert(x < mipWidth && y < mipHeight);
        var blockSize = FormatHelpers.GetBlockSize(image.Format);
        return new VkBufferImageCopy
        {
            bufferOffset = bufferOffset,
            bufferRowLength = Util.AlignUp(bufferWidth, blockSize),
            bufferImageHeight = Util.AlignUp(bufferHeight, blockSize),
            imageSubresource = new VkImageSubresourceLayers
            {
                // A copy with a buffer takes one aspect
                aspectMask = (image.Usage & TextureUsage.DepthStencil) != 0 ? VK_IMAGE_ASPECT_DEPTH_BIT : VK_IMAGE_ASPECT_COLOR_BIT,
                mipLevel = mipLevel,
                baseArrayLayer = layer,
                layerCount = 1
            },
            imageOffset = new VkOffset3D((int)x, (int)y, (int)z),
            imageExtent = new VkExtent3D(Math.Min(width, mipWidth - x), Math.Min(height, mipHeight - y), depth)
        };
    }
}
