// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Threading;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

// The textures that are shared with the outside
public sealed unsafe partial class Texture
{
    private const ulong LinearModifier = 0;

    private readonly ExternalMemoryHandleType? _exportType;
    private bool _isWin32HandleExported;

    // The handle type used to import this texture, or null if it was not imported
    internal readonly ExternalMemoryHandleType? ImportHandleType;

    // Whether the device owns the texture after the last submission. It is protected by the lock of the queue.
    internal bool IsAcquired;

    /// <summary>
    /// Creates an image whose memory can be exported.
    /// </summary>
    internal Texture(GraphicsDevice device, in TextureDescription description, in TextureExportDescription export) : this(device, description, export.HandleType)
    {
        _exportType = export.HandleType;
        try
        {
            if (export.HandleType == ExternalMemoryHandleType.D3D11Texture)
            {
                throw new GraphicsException($"{nameof(ExternalMemoryHandleType)}.{nameof(ExternalMemoryHandleType.D3D11Texture)} can only be imported, not exported.");
            }
            if (export.DrmFormatModifiers is not null && export.HandleType != ExternalMemoryHandleType.DmaBuf)
            {
                throw new GraphicsException($"DRM format modifiers can be used only with {nameof(ExternalMemoryHandleType)}.{nameof(ExternalMemoryHandleType.DmaBuf)}.");
            }

            var modifiers = GetExportableModifiers(description, export);
            VkTiling = GraphicsAdapter.GetTiling(export.HandleType, modifiers?[0]);
            fixed (ulong* pModifiers = modifiers)
            {
                var modifierInfo = new VkImageDrmFormatModifierListCreateInfoEXT { drmFormatModifierCount = (uint)(modifiers?.Length ?? 0), pDrmFormatModifiers = pModifiers };
                VkImage = CreateExternalImage(export.HandleType, modifiers is null ? null : &modifierInfo);
            }
            _ownsImage = true;

            vkGetImageMemoryRequirements(device.VkDevice, VkImage, out var requirements);
            var exportInfo = new VkExportMemoryAllocateInfo();
            if (export.HandleType != ExternalMemoryHandleType.IOSurface) exportInfo.handleTypes = GraphicsAdapter.ToVulkan(export.HandleType);
            Memory = device.MemoryAllocator.AllocateExternal(VkImage, requirements.size, requirements.memoryTypeBits, exportInfo.handleTypes == 0 ? null : &exportInfo);
            BindExternalMemory();
            if (modifiers is not null)
            {
                var properties = new VkImageDrmFormatModifierPropertiesEXT();
                device.ExternalFunctions.vkGetImageDrmFormatModifierPropertiesEXT.Invoke(device.VkDevice, VkImage, &properties).VkCheck("Unable to get the DRM format modifier of an image.");
                DrmFormatModifier = properties.drmFormatModifier;
            }
            PlaneCount = GetPlaneCount(export.HandleType);
            Tracking = CreateTracking(GetExternalRestingLayout(export.HandleType));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates an image with the memory of another one.
    /// </summary>
    internal Texture(GraphicsDevice device, in TextureDescription description, in TextureImportDescription import) : this(device, description, import.HandleType)
    {
        ImportHandleType = import.HandleType;
        try
        {
            var handleType = import.HandleType;
            DrmFormatModifier = import.DrmFormatModifier;
            if (DrmFormatModifier is null && handleType == ExternalMemoryHandleType.DmaBuf && IsImportable(description, handleType, LinearModifier))
            {
                // The modifier lets the producer choose the offset and the pitch
                DrmFormatModifier = LinearModifier;
            }
            if (!device.Adapter.TryGetExternalTextureSupport(description, handleType, DrmFormatModifier, out var properties) || !properties.IsImportable)
            {
                throw new GraphicsException($"The device cannot import a {handleType} with this description{(DrmFormatModifier is null ? "" : $" and the DRM format modifier 0x{DrmFormatModifier:x}")}.");
            }

            if (handleType == ExternalMemoryHandleType.IOSurface) MetalObjects.ValidateSurface(import.Handle, description);

            var planes = import.Planes ?? [];
            VkTiling = GraphicsAdapter.GetTiling(handleType, DrmFormatModifier);
            PlaneCount = GetPlaneCount(handleType);
            if (planes.Length != PlaneCount) throw new GraphicsException($"The image has {PlaneCount} memory planes, but {planes.Length} are described.");
            var layouts = stackalloc VkSubresourceLayout[Math.Max(planes.Length, 1)];
            for (var i = 0; i < planes.Length; i++) layouts[i] = new VkSubresourceLayout { offset = planes[i].Offset, rowPitch = planes[i].RowPitch };
            var modifierInfo = new VkImageDrmFormatModifierExplicitCreateInfoEXT
            {
                drmFormatModifier = DrmFormatModifier.GetValueOrDefault(), drmFormatModifierPlaneCount = (uint)planes.Length, pPlaneLayouts = layouts
            };
            VkImage = CreateExternalImage(handleType, DrmFormatModifier is null ? null : &modifierInfo, import.Handle);
            _ownsImage = true;

            if (handleType == ExternalMemoryHandleType.DmaBuf && DrmFormatModifier is null && GetNativePlaneLayout(0) is var layout && layout != planes[0])
            {
                throw new GraphicsException($"The device lays out this linear image with {layout}, but the memory has {planes[0]}.");
            }
            vkGetImageMemoryRequirements(device.VkDevice, VkImage, out var requirements);
            Memory = handleType == ExternalMemoryHandleType.IOSurface
                ? device.MemoryAllocator.AllocateExternal(VkImage, requirements.size, requirements.memoryTypeBits, null)
                : ImportMemory(import, requirements, properties.IsDedicatedOnly);
            BindExternalMemory();
            Tracking = CreateTracking(GetExternalRestingLayout(handleType));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Wraps an image that belongs to other code.
    /// </summary>
    internal Texture(GraphicsDevice device, in TextureDescription description, nint image) : this(device, description, (ExternalMemoryHandleType?)null)
    {
        VkImage = new VkImage(new(image));
        Tracking = CreateTracking(GetRestingLayout(Usage));
    }

    // What is common to the external textures
    private Texture(GraphicsDevice device, in TextureDescription description, ExternalMemoryHandleType? handleType)
        : this(device, Validate(device, description, handleType), VkFormats.VdToVkPixelFormat(description.Format, (description.Usage & TextureUsage.DepthStencil) != 0))
    {
        IsExternal = true;
        VkUsage = VkFormats.VdToVkTextureUsage(Usage, isExternal: true);
    }

    /// <summary>
    /// Gets a value indicating whether the texture is shared with the outside: another device, API or process, or a display.
    /// </summary>
    /// <remarks>
    /// <para>At first, such a texture belongs to the outside. A submission acquires it with <see cref="SubmitDescription.AcquiredTextures"/>, and it can be used by the command buffers of
    /// this submission and of the next ones, until a submission gives it back with <see cref="SubmitDescription.ReleasedTextures"/>. The caller says in which layout the texture is
    /// outside, and orders the accesses with semaphores.</para>
    /// <para>The library never clears it. It has only the usages that were asked for: the copies need <see cref="TextureUsage.TransferSource"/> and
    /// <see cref="TextureUsage.TransferDestination"/>.</para>
    /// </remarks>
    public bool IsExternal { get; }

    /// <summary>
    /// Gets the DRM format modifier of the image, or <c>null</c> when it has none.
    /// </summary>
    public ulong? DrmFormatModifier { get; }

    /// <summary>
    /// Gets the count of memory planes of a dma-buf, or 0 for another texture.
    /// </summary>
    public int PlaneCount { get; }

    /// <summary>
    /// Gets where a memory plane of a dma-buf is.
    /// </summary>
    /// <param name="plane">The index of the plane.</param>
    /// <returns>The offset and the pitch of the plane.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The plane does not exist.</exception>
    /// <exception cref="ObjectDisposedException">The texture is disposed.</exception>
    public TexturePlaneLayout GetPlaneLayout(int plane)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(plane);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(plane, PlaneCount);
        AddReference();
        try
        {
            return GetNativePlaneLayout(plane);
        }
        finally
        {
            ReleaseReference();
        }
    }

    private TexturePlaneLayout GetNativePlaneLayout(int plane)
    {
        var subresource = new VkImageSubresource { aspectMask = DrmFormatModifier is null ? VK_IMAGE_ASPECT_COLOR_BIT : (VkImageAspectFlags)((uint)VK_IMAGE_ASPECT_MEMORY_PLANE_0_BIT_EXT << plane) };
        vkGetImageSubresourceLayout(Device.VkDevice, VkImage, subresource, out var layout);
        return new TexturePlaneLayout(layout.offset, layout.rowPitch);
    }

    /// <summary>
    /// Exports the memory of a texture created by <see cref="GraphicsDevice.CreateExportableTexture"/>.
    /// </summary>
    /// <param name="info">What the importer must know with an opaque handle.</param>
    /// <returns>The handle, to be closed by the caller. The memory lives until the last handle and the last texture that use it are released.</returns>
    /// <remarks>It can be called from any thread, several times for a file descriptor or IOSurface, once for a Windows handle.
    /// Release each exported IOSurfaceRef with <c>CFRelease</c>.</remarks>
    /// <exception cref="InvalidOperationException">The texture was not created to be exported, or the export of its Windows handle was already tried.</exception>
    /// <exception cref="GraphicsException">The driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The texture is disposed.</exception>
    public nint ExportMemory(out ExternalMemoryInfo info)
    {
        ThrowIfDisposed();
        if (_exportType is not { } exportType) throw new InvalidOperationException($"The texture was not created by {nameof(GraphicsDevice)}.{nameof(GraphicsDevice.CreateExportableTexture)}.");

        AddReference();
        try
        {
            var block = Memory.Block!;
            info = new ExternalMemoryInfo(block.Size, block.MemoryTypeIndex, IsDedicated: true);
            return ExportNativeMemory(block.Memory, exportType);
        }
        finally
        {
            ReleaseReference();
        }
    }

    private nint ExportNativeMemory(VkDeviceMemory memory, ExternalMemoryHandleType exportType)
    {
        if (exportType == ExternalMemoryHandleType.IOSurface)
        {
            var surface = new VkExportMetalIOSurfaceInfoEXT { image = VkImage };
            var objects = new VkExportMetalObjectsInfoEXT { pNext = &surface };
            Device.ExternalFunctions.vkExportMetalObjectsEXT.Invoke(Device.VkDevice, &objects);
            if (surface.ioSurface.Value.Handle == 0) throw new GraphicsException("The driver did not export an IOSurface.");
            return MetalObjects.CFRetain(surface.ioSurface.Value.Handle);
        }
        if (exportType == ExternalMemoryHandleType.OpaqueWin32)
        {
            // Vulkan allows a single call, even when it fails
            if (Interlocked.Exchange(ref _isWin32HandleExported, true)) throw new InvalidOperationException("The Windows handle of a texture can be exported only once: duplicate it with DuplicateHandle.");
            var handleInfo = new VkMemoryGetWin32HandleInfoKHR { memory = memory, handleType = GraphicsAdapter.ToVulkan(exportType) };
            nint handle;
            Device.ExternalFunctions.vkGetMemoryWin32HandleKHR.Invoke(Device.VkDevice, &handleInfo, &handle).VkCheck("Unable to export the memory of a texture.");
            return handle;
        }

        var fdInfo = new VkMemoryGetFdInfoKHR { memory = memory, handleType = GraphicsAdapter.ToVulkan(exportType) };
        int fd;
        Device.ExternalFunctions.vkGetMemoryFdKHR.Invoke(Device.VkDevice, &fdInfo, &fd).VkCheck("Unable to export the memory of a texture.");
        return fd;
    }

    private static ref readonly TextureDescription Validate(GraphicsDevice device, in TextureDescription description, ExternalMemoryHandleType? handleType)
    {
        const TextureUsage Forbidden = TextureUsage.Staging | TextureUsage.Cubemap;
        if (VkFormats.VdToVkTextureUsage(description.Usage, isExternal: true) == 0) throw new GraphicsException("An external texture must have a usage.");
        device.ThrowIfInvalid(description, isExternal: true);
        if (description.Kind != TextureKind.Texture2D) throw new GraphicsException("An external texture must be a 2D one.");
        if ((description.Usage & Forbidden) != 0) throw new GraphicsException($"An external texture cannot have {nameof(TextureUsage)}.{description.Usage & Forbidden}.");
        if ((description.Usage & TextureUsage.MutableFormat) != 0 && FormatHelpers.GetSrgbCounterpart(description.Format) is null && !FormatHelpers.IsPlanarFormat(description.Format))
        {
            throw new GraphicsException($"An external texture with {nameof(TextureUsage)}.{nameof(TextureUsage.MutableFormat)} must have a format that exists with and without sRGB, not {description.Format}.");
        }
        if (handleType is { } type)
        {
            var feature = GraphicsAdapter.GetRequiredFeature(type);
            if ((device.Features & feature) == 0)
            {
                var extension = type == ExternalMemoryHandleType.IOSurface ? " (VK_EXT_metal_objects on macOS)" : "";
                throw new GraphicsException($"{nameof(ExternalMemoryHandleType)}.{type} requires {nameof(GraphicsFeatures)}.{feature}{extension}.");
            }
            if (type == ExternalMemoryHandleType.IOSurface && !MetalObjects.Supports(description))
            {
                throw new GraphicsException($"An IOSurface requires a supported color format (BGRA8, RGBA8, RGBA16F or NV12), one mip level, one layer and one sample. Requested {description.Format}.");
            }
            if (type == ExternalMemoryHandleType.DmaBuf && (description.MipLevels != 1 || description.ArrayLayers != 1 || description.SampleCount != TextureSampleCount.Count1 || (description.Usage & TextureUsage.DepthStencil) != 0))
            {
                throw new GraphicsException("The texture of a dma-buf must be a color one, with a single mip level, array layer and sample.");
            }
        }
        return ref description;
    }

    // Returns the modifiers among which the driver can choose, or null when the image has no modifier
    private ulong[]? GetExportableModifiers(in TextureDescription description, in TextureExportDescription export)
    {
        if (export.DrmFormatModifiers is not { } requested)
        {
            if (Device.Adapter.TryGetExternalTextureSupport(description, export.HandleType, null, out var properties) && properties.IsExportable) return null;
            throw new GraphicsException($"The device cannot export a texture with this description as {export.HandleType}.");
        }

        ThrowIfNoModifiers();
        var modifiers = new List<ulong>(requested.Length);
        foreach (var modifier in requested)
        {
            if (Device.Adapter.TryGetExternalTextureSupport(description, export.HandleType, modifier, out var properties) && properties.IsExportable) modifiers.Add(modifier);
        }
        if (modifiers.Count == 0) throw new GraphicsException("The device cannot export a texture with this description and one of the requested DRM format modifiers.");
        return modifiers.ToArray();
    }

    private bool IsImportable(in TextureDescription description, ExternalMemoryHandleType handleType, ulong modifier)
        => (Device.Features & GraphicsFeatures.DrmFormatModifier) != 0
           && Device.Adapter.TryGetExternalTextureSupport(description, handleType, modifier, out var properties) && properties.IsImportable;

    private int GetPlaneCount(ExternalMemoryHandleType handleType)
    {
        if (DrmFormatModifier is not { } modifier) return handleType == ExternalMemoryHandleType.DmaBuf ? 1 : 0;

        ThrowIfNoModifiers();
        foreach (var properties in Device.Adapter.GetDrmFormatModifiers(Format))
        {
            if (properties.Modifier == modifier) return properties.PlaneCount;
        }
        throw new GraphicsException($"The device does not support the DRM format modifier 0x{modifier:x} with {Format}.");
    }

    private void ThrowIfNoModifiers()
    {
        if ((Device.Features & GraphicsFeatures.DrmFormatModifier) == 0) throw new GraphicsException($"A DRM format modifier requires {nameof(GraphicsFeatures)}.{nameof(GraphicsFeatures.DrmFormatModifier)}.");
    }

    private VkImage CreateExternalImage(ExternalMemoryHandleType handleType, void* pNext, nint importHandle = 0)
    {
        var viewFormats = stackalloc VkFormat[2];
        var formatList = VkFormats.GetViewFormatList(Format, viewFormats);
        formatList.pNext = pNext;
        var hasFormatList = (Usage & TextureUsage.MutableFormat) != 0 || FormatHelpers.IsPlanarFormat(Format);
        if (hasFormatList) pNext = &formatList;
        var externalInfo = new VkExternalMemoryImageCreateInfo { pNext = pNext };
        var exportSurface = new VkExportMetalObjectCreateInfoEXT { pNext = pNext, exportObjectType = VK_EXPORT_METAL_OBJECT_TYPE_METAL_IOSURFACE_BIT_EXT };
        var importSurface = new VkImportMetalIOSurfaceInfoEXT { pNext = pNext, ioSurface = new __IOSurface(importHandle) };
        if (handleType == ExternalMemoryHandleType.IOSurface)
        {
            pNext = importHandle == 0 ? &exportSurface : &importSurface;
        }
        else
        {
            externalInfo.handleTypes = GraphicsAdapter.ToVulkan(handleType);
            pNext = &externalInfo;
        }
        var info = new VkImageCreateInfo
        {
            pNext = pNext,
            flags = GetCreateFlags(Format, Usage),
            mipLevels = MipLevels,
            arrayLayers = ArrayLayers,
            imageType = VK_IMAGE_TYPE_2D,
            initialLayout = VK_IMAGE_LAYOUT_UNDEFINED,
            usage = VkUsage,
            tiling = VkTiling,
            format = VkFormat,
            extent = new(Width, Height, 1),
            samples = VkFormats.VdToVkSampleCount(SampleCount)
        };
        vkCreateImage(Device.VkDevice, info, null, out var image).VkCheck("Unable to create an external image.");
        return image;
    }

    // A transfer-only IOSurface needs a transition from GENERAL on acquisition, even on first import.
    private VkImageLayout GetExternalRestingLayout(ExternalMemoryHandleType type)
    {
        var layout = GetRestingLayout(Usage);
        if (type != ExternalMemoryHandleType.IOSurface || layout != VK_IMAGE_LAYOUT_GENERAL) return layout;
        if ((Usage & TextureUsage.TransferSource) != 0) return VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL;
        if ((Usage & TextureUsage.TransferDestination) != 0) return VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
        return layout;
    }

    private void BindExternalMemory() => vkBindImageMemory(Device.VkDevice, VkImage, Memory.Block!.Memory, 0).VkCheck("Unable to bind the memory of an external image.");

    private VkMemoryAllocation ImportMemory(in TextureImportDescription import, in VkMemoryRequirements requirements, bool isDedicatedOnly)
    {
        var memoryInfo = import.MemoryInfo;
        if (import.HandleType is ExternalMemoryHandleType.OpaqueFd or ExternalMemoryHandleType.OpaqueWin32)
        {
            if (memoryInfo.Size < requirements.size || memoryInfo.MemoryTypeIndex >= 32) throw new GraphicsException("The memory is not the one of a texture with the same description.");
            if (isDedicatedOnly && !memoryInfo.IsDedicated) throw new GraphicsException("The device requires a memory that is dedicated to the texture.");
        }

        var allocator = Device.MemoryAllocator;
        var typeBits = requirements.memoryTypeBits;
        var vkHandleType = GraphicsAdapter.ToVulkan(import.HandleType);
        if (import.HandleType is ExternalMemoryHandleType.OpaqueWin32 or ExternalMemoryHandleType.D3D11Texture)
        {
            if (import.Handle == 0 || import.Handle == -1) throw new GraphicsException("The Windows handle is invalid.");

            // Vulkan does not take a Windows NT handle: the caller still owns it and can close it after this call
            var importInfo = new VkImportMemoryWin32HandleInfoKHR { handleType = vkHandleType, handle = import.Handle };
            if (import.HandleType == ExternalMemoryHandleType.D3D11Texture)
            {
                var properties = new VkMemoryWin32HandlePropertiesKHR();
                var result = Device.ExternalFunctions.vkGetMemoryWin32HandlePropertiesKHR.Invoke(Device.VkDevice, vkHandleType, import.Handle, &properties);
                if (result == VK_ERROR_INVALID_EXTERNAL_HANDLE)
                {
                    throw new GraphicsException("The Windows handle is not a valid shared Direct3D 11 texture handle.");
                }
                result.VkCheck("Unable to get the memory types of a Direct3D 11 texture handle.");
                return allocator.AllocateExternal(VkImage, requirements.size, typeBits & properties.memoryTypeBits, &importInfo);
            }

            return allocator.AllocateExternal(memoryInfo.IsDedicated ? VkImage : default, memoryInfo.Size, typeBits & (1u << (int)memoryInfo.MemoryTypeIndex), &importInfo);
        }

        var fd = FileDescriptor.Duplicate(import.Handle);
        var isTaken = false;
        try
        {
            VkMemoryAllocation allocation;
            var importInfo = new VkImportMemoryFdInfoKHR { handleType = vkHandleType, fd = fd };
            if (import.HandleType == ExternalMemoryHandleType.DmaBuf)
            {
                var properties = new VkMemoryFdPropertiesKHR();
                Device.ExternalFunctions.vkGetMemoryFdPropertiesKHR.Invoke(Device.VkDevice, vkHandleType, fd, &properties).VkCheck("Unable to get the memory types of a dma-buf.");

                // The size of a dedicated memory is the one that the image requires. The dma-buf comes from the outside: the GPU must not access more than it has.
                var size = FileDescriptor.GetSize(fd);
                if (size < requirements.size) throw new GraphicsException($"The dma-buf has {size} bytes, but the image requires {requirements.size} bytes.");
                allocation = allocator.AllocateExternal(VkImage, requirements.size, typeBits & properties.memoryTypeBits, &importInfo);
            }
            else
            {
                allocation = allocator.AllocateExternal(memoryInfo.IsDedicated ? VkImage : default, memoryInfo.Size, typeBits & (1u << (int)memoryInfo.MemoryTypeIndex), &importInfo);
            }
            isTaken = true;
            return allocation;
        }
        finally
        {
            if (!isTaken) FileDescriptor.Close(fd);
        }
    }
}
