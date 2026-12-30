// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

// What the adapter can share with the outside
public sealed unsafe partial class GraphicsAdapter
{
    /// <summary>
    /// Gets the DRM format modifiers that a device can use for a pixel format.
    /// </summary>
    /// <param name="format">The format.</param>
    /// <returns>The modifiers. It is empty when <see cref="GraphicsFeatures.DrmFormatModifier"/> is not supported.</returns>
    /// <remarks><see cref="TryGetExternalTextureProperties(in TextureDescription, ExternalMemoryHandleType, ulong?, out ExternalTextureProperties)"/> then says if one of them is good for a given texture.</remarks>
    public DrmFormatModifierProperties[] GetDrmFormatModifiers(PixelFormat format)
    {
        if ((SupportedFeatures & GraphicsFeatures.DrmFormatModifier) == 0) return [];

        var list = new VkDrmFormatModifierPropertiesListEXT();
        var properties = new VkFormatProperties2 { pNext = &list };
        var vkFormat = VkFormats.VdToVkPixelFormat(format);
        vkGetPhysicalDeviceFormatProperties2(VkPhysicalDevice, vkFormat, &properties);
        if (list.drmFormatModifierCount == 0) return [];

        var modifiers = new VkDrmFormatModifierPropertiesEXT[list.drmFormatModifierCount];
        fixed (VkDrmFormatModifierPropertiesEXT* pModifiers = modifiers)
        {
            list.pDrmFormatModifierProperties = pModifiers;
            vkGetPhysicalDeviceFormatProperties2(VkPhysicalDevice, vkFormat, &properties);
        }
        return Array.ConvertAll(modifiers, modifier => new DrmFormatModifierProperties(
            modifier.drmFormatModifier, (int)modifier.drmFormatModifierPlaneCount, ToUsage(modifier.drmFormatModifierTilingFeatures)));
    }

    /// <summary>
    /// Checks whether the memory of a texture can be shared.
    /// </summary>
    /// <param name="description">The description of the texture.</param>
    /// <param name="handleType">The kind of the handle.</param>
    /// <param name="drmFormatModifier">The DRM format modifier, or <c>null</c>.</param>
    /// <param name="properties">What the device can do with such a texture. The size of the description is not checked against its limits.</param>
    /// <returns><c>false</c> if the device does not support this combination at all.</returns>
    /// <exception cref="GraphicsException">The driver failed to answer.</exception>
    public bool TryGetExternalTextureProperties(in TextureDescription description, ExternalMemoryHandleType handleType, ulong? drmFormatModifier, out ExternalTextureProperties properties)
        => TryGetExternalTextureProperties(description, handleType, drmFormatModifier, out properties, out _);

    /// <summary>
    /// Does the same as <see cref="TryGetExternalTextureProperties(in TextureDescription, ExternalMemoryHandleType, ulong?, out ExternalTextureProperties)"/>, and also checks the sizes and the
    /// counts of the description.
    /// </summary>
    internal bool TryGetExternalTextureSupport(in TextureDescription description, ExternalMemoryHandleType handleType, ulong? drmFormatModifier, out ExternalTextureProperties properties)
        => TryGetExternalTextureProperties(description, handleType, drmFormatModifier, out properties, out var limits) && IsInLimits(description, limits);

    /// <summary>
    /// Checks the sizes and the counts of a description.
    /// </summary>
    internal static bool IsInLimits(in TextureDescription description, in VkImageFormatProperties limits)
        => description.Width <= limits.maxExtent.width && description.Height <= limits.maxExtent.height && description.Depth <= limits.maxExtent.depth && description.MipLevels <= limits.maxMipLevels
           && description.ArrayLayers <= limits.maxArrayLayers && (limits.sampleCounts & VkFormats.VdToVkSampleCount(description.SampleCount)) != 0;

    private bool TryGetExternalTextureProperties(in TextureDescription description, ExternalMemoryHandleType handleType, ulong? drmFormatModifier, out ExternalTextureProperties properties,
        out VkImageFormatProperties limits)
    {
        properties = default;
        limits = default;
        if (VkFormats.VdToVkTextureUsage(description.Usage, isExternal: true) == 0) return false;
        if (GraphicsDevice.GetUsageError(description.Format, description.Kind, description.Usage) is not null) return false;
        if ((SupportedFeatures & GetRequiredFeature(handleType)) == 0) return false;
        if (drmFormatModifier is not null && (SupportedFeatures & GraphicsFeatures.DrmFormatModifier) == 0) return false;

        // VK_EXT_metal_objects shares the image itself. It has no external memory handle bit.
        var isSurface = handleType == ExternalMemoryHandleType.IOSurface;
        if (isSurface && (drmFormatModifier is not null || !MetalObjects.Supports(description))) return false;

        var isPlanar = FormatHelpers.IsPlanarFormat(description.Format);
        if (isPlanar && handleType == ExternalMemoryHandleType.DmaBuf && drmFormatModifier is null) return false;

        var tiling = GetTiling(handleType, drmFormatModifier);
        if (isPlanar)
        {
            if (!SupportsPlaneViews) return false;
            var plane0 = FormatHelpers.GetPlaneFormat(description.Format, 0);
            var plane1 = FormatHelpers.GetPlaneFormat(description.Format, 1);
            if (tiling == VK_IMAGE_TILING_OPTIMAL)
            {
                vkGetPhysicalDeviceFormatProperties(VkPhysicalDevice, VkFormats.VdToVkPixelFormat(plane0), out var plane0Props);
                vkGetPhysicalDeviceFormatProperties(VkPhysicalDevice, VkFormats.VdToVkPixelFormat(plane1), out var plane1Props);
                if ((plane0Props.optimalTilingFeatures & VK_FORMAT_FEATURE_SAMPLED_IMAGE_BIT) == 0
                    || (plane1Props.optimalTilingFeatures & VK_FORMAT_FEATURE_SAMPLED_IMAGE_BIT) == 0)
                {
                    return false;
                }
            }
            else if (tiling == VK_IMAGE_TILING_DRM_FORMAT_MODIFIER_EXT && drmFormatModifier is { } modifier)
            {
                if (!SupportsDrmModifierSampled(plane0, modifier) || !SupportsDrmModifierSampled(plane1, modifier))
                {
                    return false;
                }
            }
        }

        var isMutable = (description.Usage & TextureUsage.MutableFormat) != 0;
        if (isMutable && !isPlanar)
        {
            // The views read or render the texture in this format
            if (FormatHelpers.GetSrgbCounterpart(description.Format) is not { } viewFormat) return false;
            var viewUsage = description.Usage & (TextureUsage.RenderTarget | TextureUsage.Sampled);
            if (viewUsage == 0 || !TryGetExternalTextureProperties(description with { Format = viewFormat, Usage = viewUsage }, handleType, drmFormatModifier, out _)) return false;
        }

        var viewFormats = stackalloc VkFormat[2];
        var formatList = VkFormats.GetViewFormatList(description.Format, viewFormats);
        var modifierInfo = new VkPhysicalDeviceImageDrmFormatModifierInfoEXT { drmFormatModifier = drmFormatModifier.GetValueOrDefault(), sharingMode = VK_SHARING_MODE_EXCLUSIVE };
        var externalInfo = new VkPhysicalDeviceExternalImageFormatInfo { handleType = isSurface ? default : ToVulkan(handleType), pNext = drmFormatModifier is null ? null : &modifierInfo };
        if (isMutable || isPlanar)
        {
            formatList.pNext = externalInfo.pNext;
            externalInfo.pNext = &formatList;
        }
        var info = new VkPhysicalDeviceImageFormatInfo2
        {
            pNext = isSurface ? externalInfo.pNext : &externalInfo,
            format = VkFormats.VdToVkPixelFormat(description.Format, (description.Usage & TextureUsage.DepthStencil) != 0),
            type = VkFormats.VdToVkTextureType(description.Kind),
            tiling = tiling,
            usage = VkFormats.VdToVkTextureUsage(description.Usage, isExternal: true),
            flags = Texture.GetCreateFlags(description.Format, description.Usage & TextureUsage.MutableFormat)
        };
        var externalProperties = new VkExternalImageFormatProperties();
        var imageProperties = new VkImageFormatProperties2 { pNext = isSurface ? null : &externalProperties };
        var result = vkGetPhysicalDeviceImageFormatProperties2(VkPhysicalDevice, &info, &imageProperties);
        if (result == VK_ERROR_FORMAT_NOT_SUPPORTED) return false;
        result.VkCheck("Unable to get the properties of an external texture.");

        limits = imageProperties.imageFormatProperties;
        if (isSurface)
        {
            properties = new ExternalTextureProperties(true, true, true, limits.maxExtent.width, limits.maxExtent.height);
            return true;
        }
        var features = externalProperties.externalMemoryProperties.externalMemoryFeatures;
        properties = new ExternalTextureProperties(
            (features & VK_EXTERNAL_MEMORY_FEATURE_IMPORTABLE_BIT) != 0,
            (features & VK_EXTERNAL_MEMORY_FEATURE_EXPORTABLE_BIT) != 0,
            (features & VK_EXTERNAL_MEMORY_FEATURE_DEDICATED_ONLY_BIT) != 0,
            limits.maxExtent.width,
            limits.maxExtent.height);
        return true;
    }

    /// <summary>
    /// Gets what a device can do with a kind of handle of a semaphore.
    /// </summary>
    /// <param name="kind">The kind of the semaphore.</param>
    /// <param name="handleType">The kind of the handle.</param>
    /// <returns>What is possible, nothing when the feature that the handle requires is not supported.</returns>
    public ExternalSemaphoreProperties GetExternalSemaphoreProperties(SemaphoreKind kind, ExternalSemaphoreHandleType handleType)
    {
        if (handleType == ExternalSemaphoreHandleType.D3D11Fence && kind != SemaphoreKind.Timeline) return default;
        if ((SupportedFeatures & GetRequiredFeature(handleType)) == 0) return default;

        if (handleType == ExternalSemaphoreHandleType.MTLSharedEvent)
        {
            return kind == SemaphoreKind.Timeline ? new ExternalSemaphoreProperties(true, true) : default;
        }

        var type = new VkSemaphoreTypeCreateInfo { semaphoreType = kind == SemaphoreKind.Timeline ? VK_SEMAPHORE_TYPE_TIMELINE : VK_SEMAPHORE_TYPE_BINARY };
        var info = new VkPhysicalDeviceExternalSemaphoreInfo { pNext = &type, handleType = ToVulkan(handleType) };
        var properties = new VkExternalSemaphoreProperties();
        vkGetPhysicalDeviceExternalSemaphoreProperties(VkPhysicalDevice, &info, &properties);
        return new ExternalSemaphoreProperties(
            (properties.externalSemaphoreFeatures & VK_EXTERNAL_SEMAPHORE_FEATURE_IMPORTABLE_BIT) != 0,
            (properties.externalSemaphoreFeatures & VK_EXTERNAL_SEMAPHORE_FEATURE_EXPORTABLE_BIT) != 0);
    }

    internal static VkImageTiling GetTiling(ExternalMemoryHandleType handleType, ulong? drmFormatModifier)
        => drmFormatModifier is not null ? VK_IMAGE_TILING_DRM_FORMAT_MODIFIER_EXT
            : handleType == ExternalMemoryHandleType.DmaBuf ? VK_IMAGE_TILING_LINEAR
            : VK_IMAGE_TILING_OPTIMAL;

    internal static GraphicsFeatures GetRequiredFeature(ExternalMemoryHandleType handleType) => handleType switch
    {
        ExternalMemoryHandleType.OpaqueFd => GraphicsFeatures.ExternalMemoryFd,
        ExternalMemoryHandleType.DmaBuf => GraphicsFeatures.ExternalMemoryDmaBuf,
        ExternalMemoryHandleType.IOSurface => GraphicsFeatures.MetalObjects,
        ExternalMemoryHandleType.OpaqueWin32 or ExternalMemoryHandleType.D3D11Texture => GraphicsFeatures.ExternalMemoryWin32,
        _ => throw new ArgumentOutOfRangeException(nameof(handleType), handleType, null)
    };

    internal static GraphicsFeatures GetRequiredFeature(ExternalSemaphoreHandleType handleType) => handleType switch
    {
        ExternalSemaphoreHandleType.OpaqueFd or ExternalSemaphoreHandleType.SyncFd => GraphicsFeatures.ExternalSemaphoreFd,
        ExternalSemaphoreHandleType.MTLSharedEvent => GraphicsFeatures.MetalObjects,
        ExternalSemaphoreHandleType.OpaqueWin32 or ExternalSemaphoreHandleType.D3D11Fence => GraphicsFeatures.ExternalSemaphoreWin32,
        _ => throw new ArgumentOutOfRangeException(nameof(handleType), handleType, null)
    };

    internal static VkExternalMemoryHandleTypeFlags ToVulkan(ExternalMemoryHandleType handleType) => handleType switch
    {
        ExternalMemoryHandleType.OpaqueFd => VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT,
        ExternalMemoryHandleType.DmaBuf => VK_EXTERNAL_MEMORY_HANDLE_TYPE_DMA_BUF_BIT_EXT,
        ExternalMemoryHandleType.OpaqueWin32 => VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_WIN32_BIT,
        ExternalMemoryHandleType.D3D11Texture => VK_EXTERNAL_MEMORY_HANDLE_TYPE_D3D11_TEXTURE_BIT,
        _ => throw new ArgumentOutOfRangeException(nameof(handleType), handleType, null)
    };

    internal static VkExternalSemaphoreHandleTypeFlags ToVulkan(ExternalSemaphoreHandleType handleType) => handleType switch
    {
        ExternalSemaphoreHandleType.OpaqueFd => VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_OPAQUE_FD_BIT,
        ExternalSemaphoreHandleType.SyncFd => VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_SYNC_FD_BIT,
        ExternalSemaphoreHandleType.OpaqueWin32 => VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_OPAQUE_WIN32_BIT,
        ExternalSemaphoreHandleType.D3D11Fence => VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_D3D11_FENCE_BIT,
        _ => throw new ArgumentOutOfRangeException(nameof(handleType), handleType, null)
    };

    private bool SupportsDrmModifierSampled(PixelFormat format, ulong modifier)
    {
        foreach (var properties in GetDrmFormatModifiers(format))
        {
            if (properties.Modifier == modifier) return (properties.Usage & TextureUsage.Sampled) != 0;
        }
        return false;
    }

    private static TextureUsage ToUsage(VkFormatFeatureFlags features)
    {
        var usage = (TextureUsage)0;
        if ((features & VK_FORMAT_FEATURE_SAMPLED_IMAGE_BIT) != 0) usage |= TextureUsage.Sampled;
        if ((features & VK_FORMAT_FEATURE_STORAGE_IMAGE_BIT) != 0) usage |= TextureUsage.Storage;
        if ((features & VK_FORMAT_FEATURE_COLOR_ATTACHMENT_BIT) != 0) usage |= TextureUsage.RenderTarget;
        if ((features & VK_FORMAT_FEATURE_DEPTH_STENCIL_ATTACHMENT_BIT) != 0) usage |= TextureUsage.DepthStencil;
        if ((features & VK_FORMAT_FEATURE_TRANSFER_SRC_BIT) != 0) usage |= TextureUsage.TransferSource;
        if ((features & VK_FORMAT_FEATURE_TRANSFER_DST_BIT) != 0) usage |= TextureUsage.TransferDestination;
        return usage;
    }
}
