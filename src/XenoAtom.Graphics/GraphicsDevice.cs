// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// A logical device: it creates all the graphics resources and submits the commands to the GPU. It is created by <see cref="GraphicsAdapter.CreateDevice()"/>.
/// </summary>
/// <remarks>
/// <para>All the members can be used from any thread, except <see cref="GraphicsObject.Dispose"/>: the device must be disposed last, when nothing else uses it.</para>
/// <para>It owns the native <c>VkDevice</c>.</para>
/// </remarks>
public sealed unsafe partial class GraphicsDevice : GraphicsObject
{
    private const string MemoryBudgetExtensionName = "VK_EXT_memory_budget";
    private const string SwapchainMaintenanceExtensionName = "VK_EXT_swapchain_maintenance1";
    private const string SwapchainMaintenanceKhrExtensionName = "VK_KHR_swapchain_maintenance1";
    internal const string HdrMetadataExtensionName = "VK_EXT_hdr_metadata";
    internal const string PresentTimingExtensionName = "VK_EXT_present_timing";
    internal const string PresentId2ExtensionName = "VK_KHR_present_id2";
    internal const string PresentWait2ExtensionName = "VK_KHR_present_wait2";
    internal const string PresentIdExtensionName = "VK_KHR_present_id";
    internal const string PresentWaitExtensionName = "VK_KHR_present_wait";
    internal const string CalibratedTimestampsExtensionName = "VK_KHR_calibrated_timestamps";
    internal const string GoogleDisplayTimingExtensionName = "VK_GOOGLE_display_timing";
    private const string MutableSwapchainExtensionName = "VK_KHR_swapchain_mutable_format";

    // The version of Vulkan that introduced VK_EXT_present_timing
    private static readonly VkVersion PresentTimingExtVersion = new(1, 4, 335);

    // The version of Vulkan that introduced VK_KHR_present_id2 and VK_KHR_present_wait2
    private static readonly VkVersion PresentWait2Version = new(1, 4, 317);

    private readonly HashSet<string> _enabledExtensions;
    private readonly ConcurrentDictionary<VkFormat, VkFormatFeatureFlags> _formatFeatures = new();
    private readonly Action<GraphicsObject>? _onResourceCreated;

    internal readonly VkDevice VkDevice;
    internal readonly VkQueue VkQueue;
    internal readonly VkPipelineCache VkPipelineCache;
    internal readonly ExternalFunctions ExternalFunctions;
    internal readonly VkMemoryAllocator MemoryAllocator;
    internal readonly UploadChunkPool UploadChunks;
    internal readonly UploadChunkPool TransientChunks;
    internal readonly ObjectIdAllocator ObjectIds = new();

    internal GraphicsDevice(GraphicsAdapter adapter, in GraphicsDeviceOptions options)
    {
        Adapter = adapter;
        IsClipSpaceYInverted = !options.PreferStandardClipSpaceYDirection;
        _onResourceCreated = options.OnResourceCreated;

        adapter.Manager.AddReference();
        try
        {
            VkDevice = CreateVkDevice(adapter, options, out var features, out _enabledExtensions, out var hasPresentFences, out var hasPresentTimingExt, out var hasGoogleDisplayTiming, out var presentWait);
            Features = features;
            UsesPresentFences = hasPresentFences;
            HasPresentTimingExt = hasPresentTimingExt;
            HasGoogleDisplayTiming = hasGoogleDisplayTiming;
            PresentWait = presentWait;
            CalibrateableTimeDomains = hasPresentTimingExt ? GetCalibrateableTimeDomains(adapter) : [];
            CanUseMutableSwapchains = _enabledExtensions.Contains(MutableSwapchainExtensionName);
            vkGetDeviceQueue(VkDevice, QueueFamilyIndex, 0, out VkQueue);
            ExternalFunctions = new ExternalFunctions(VkDevice, features);

            MemoryAllocator = new VkMemoryAllocator(VkDevice, adapter, _enabledExtensions.Contains(MemoryBudgetExtensionName));

            // The runtime allocates managed memory when it looks for a native function, at the first call. These two free the upload chunks, which can happen in any frame: they are called here
            // with nothing to destroy, as Vulkan allows.
            vkDestroyBuffer(VkDevice, default, null);
            vkFreeMemory(VkDevice, default, null);
            UploadChunks = new UploadChunkPool(this, isTransient: false);
            TransientChunks = new UploadChunkPool(this, isTransient: true);
            _timeline = CreateTimeline();
            VkPipelineCache = CreatePipelineCache(options.PipelineCacheData.Span);
            VulkanInfo = new VulkanDeviceInfo(this);

            // From here, the callback of the caller can use the device
            _isUsable = true;
            PointSampler = CreateSampler(SamplerDescription.Point);
            LinearSampler = CreateSampler(SamplerDescription.Linear);
            if ((features & GraphicsFeatures.SamplerAnisotropy) != 0)
            {
                AnisotropicSampler4x = CreateSampler(SamplerDescription.Aniso4x);
            }
        }
        catch
        {
            try
            {
                Dispose();
            }
            catch (GraphicsException)
            {
                // The first failure says more than the one of the wait. The GPU may still use the native objects: they are never destroyed.
            }
            throw;
        }
    }

    /// <summary>
    /// Gets the adapter of this device.
    /// </summary>
    public GraphicsAdapter Adapter { get; }

    /// <summary>
    /// Gets a value indicating whether the Y values of the clip space increase from top (-1) to bottom (1), as Vulkan does by default. Otherwise, they increase from bottom (-1) to
    /// top (1): see <see cref="GraphicsDeviceOptions.PreferStandardClipSpaceYDirection"/>.
    /// </summary>
    public bool IsClipSpaceYInverted { get; }

    /// <summary>
    /// Gets the optional features that are enabled. An API or a shader that needs another one is not valid with this device.
    /// </summary>
    public GraphicsFeatures Features { get; }

    /// <summary>
    /// Gets the names of the Vulkan device extensions that are enabled, the ones needed by <see cref="Features"/> included.
    /// </summary>
    public IReadOnlySet<string> EnabledExtensions => _enabledExtensions;

    /// <summary>
    /// Gets the native Vulkan handles of this device.
    /// </summary>
    public VulkanDeviceInfo VulkanInfo { get; }

    /// <summary>
    /// Gets the required alignment, in bytes, of the offsets of the uniform buffers: <see cref="DeviceBufferRange.Offset"/> plus the dynamic offset must be a multiple of it.
    /// </summary>
    public uint UniformBufferMinOffsetAlignment => (uint)Adapter.VkLimits.minUniformBufferOffsetAlignment;

    /// <summary>
    /// Gets the required alignment, in bytes, of the offsets of the structured buffers: <see cref="DeviceBufferRange.Offset"/> plus the dynamic offset must be a multiple of it.
    /// </summary>
    public uint StructuredBufferMinOffsetAlignment => (uint)Adapter.VkLimits.minStorageBufferOffsetAlignment;

    /// <summary>
    /// Gets a sampler created with <see cref="SamplerDescription.Point"/>, owned by this device.
    /// </summary>
    public Sampler PointSampler { get; }

    /// <summary>
    /// Gets a sampler created with <see cref="SamplerDescription.Linear"/>, owned by this device.
    /// </summary>
    public Sampler LinearSampler { get; }

    /// <summary>
    /// Gets a sampler created with <see cref="SamplerDescription.Aniso4x"/>, owned by this device. It is null when <see cref="GraphicsFeatures.SamplerAnisotropy"/> is not enabled.
    /// </summary>
    public Sampler? AnisotropicSampler4x { get; }

    internal uint QueueFamilyIndex => Adapter.QueueFamilyIndex;

    /// <summary>
    /// True when a present can signal a fence.
    /// </summary>
    internal bool UsesPresentFences { get; set; }

    /// <summary>
    /// True when <c>VK_EXT_present_timing</c>, <c>VK_KHR_present_id2</c> and <c>VK_KHR_calibrated_timestamps</c> are enabled.
    /// </summary>
    internal bool HasPresentTimingExt { get; }

    /// <summary>
    /// True when <c>VK_GOOGLE_display_timing</c> is enabled.
    /// </summary>
    internal bool HasGoogleDisplayTiming { get; }

    /// <summary>
    /// The extension that waits for a present, enabled with the one that gives an identifier to the presents.
    /// </summary>
    internal PresentWaitKind PresentWait { get; }

    /// <summary>
    /// A test sets it, to have a window system that keeps the presents, as it can for a hidden window.
    /// </summary>
    internal bool NeverDisplaysPresents { get; set; }

    /// <summary>
    /// The calibrateable time domains of the physical device when <see cref="HasPresentTimingExt"/> is <c>true</c>.
    /// </summary>
    internal VkTimeDomainKHR[] CalibrateableTimeDomains { get; }

    /// <summary>
    /// True when the images of a window can be rendered in another format than the one of its surface.
    /// </summary>
    internal bool CanUseMutableSwapchains { get; }

    /// <summary>
    /// A test sets it, to have a surface without the format that is asked for.
    /// </summary>
    internal bool IgnoresWantedSurfaceFormats { get; set; }

    /// <summary>
    /// Gets the maximum count of samples of a 2D texture that is both a target and sampled.
    /// </summary>
    /// <param name="format">The format of the texture.</param>
    /// <param name="depthFormat"><c>true</c> for a depth target, <c>false</c> for a color target.</param>
    /// <returns>The maximum count of samples.</returns>
    /// <exception cref="ObjectDisposedException">The device is disposed.</exception>
    public TextureSampleCount GetSampleCountLimit(PixelFormat format, bool depthFormat)
    {
        ThrowIfDisposed();
        if (FormatHelpers.IsPlanarFormat(format)) return TextureSampleCount.Count1;
        var usage = VK_IMAGE_USAGE_SAMPLED_BIT | (depthFormat ? VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT : VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT);
        var result = vkGetPhysicalDeviceImageFormatProperties(Adapter.VkPhysicalDevice, VkFormats.VdToVkPixelFormat(format, depthFormat), VK_IMAGE_TYPE_2D, VK_IMAGE_TILING_OPTIMAL,
            usage, default, out var properties);
        if (result != VK_SUCCESS) return TextureSampleCount.Count1;

        // The library has no value for 64 samples
        var counts = (uint)properties.sampleCounts & 0x3f;
        return counts == 0 ? TextureSampleCount.Count1 : FormatHelpers.GetSampleCount(1u << BitOperations.Log2(counts));
    }

    /// <summary>
    /// Checks whether a texture can be created.
    /// </summary>
    /// <param name="format">The format of the texture.</param>
    /// <param name="kind">The kind of the texture.</param>
    /// <param name="usage">The usage of the texture.</param>
    /// <returns><c>true</c> if this combination is supported.</returns>
    public bool GetPixelFormatSupport(PixelFormat format, TextureKind kind, TextureUsage usage) => GetPixelFormatSupport(format, kind, usage, out _);

    /// <summary>
    /// Checks whether a texture can be created, and gets its limits.
    /// </summary>
    /// <param name="format">The format of the texture.</param>
    /// <param name="kind">The kind of the texture.</param>
    /// <param name="usage">The usage of the texture.</param>
    /// <param name="properties">The limits of the texture, when the combination is supported.</param>
    /// <returns><c>true</c> if this combination is supported.</returns>
    /// <exception cref="GraphicsException">The driver failed to answer.</exception>
    /// <exception cref="ObjectDisposedException">The device is disposed.</exception>
    public bool GetPixelFormatSupport(PixelFormat format, TextureKind kind, TextureUsage usage, out PixelFormatProperties properties)
    {
        ThrowIfDisposed();
        properties = default;
        if (GetUsageError(format, kind, usage) is not null) return false;
        if (usage == TextureUsage.Staging)
        {
            // It is a buffer: only its total size has a limit
            properties = new PixelFormatProperties(uint.MaxValue, kind == TextureKind.Texture1D ? 1 : uint.MaxValue, kind == TextureKind.Texture3D ? uint.MaxValue : 1, 32, kind == TextureKind.Texture3D ? 1 : uint.MaxValue, 1);
            return true;
        }

        if ((usage & TextureUsage.GenerateMipmaps) != 0 && !CanBlit(VkFormats.VdToVkPixelFormat(format))) return false;
        if (!TryGetTextureLimits(format, kind, usage, isExternal: false, out var vkProperties)) return false;
        properties = new PixelFormatProperties(
            vkProperties.maxExtent.width,
            vkProperties.maxExtent.height,
            vkProperties.maxExtent.depth,
            vkProperties.maxMipLevels,
            vkProperties.maxArrayLayers,
            (uint)vkProperties.sampleCounts);
        return true;
    }

    /// <summary>
    /// Gets the device memory used by the resources of this device.
    /// </summary>
    /// <returns>The statistics at the time of the call.</returns>
    /// <exception cref="ObjectDisposedException">The device is disposed.</exception>
    public GraphicsMemoryStatistics GetMemoryStatistics()
    {
        ThrowIfDisposed();
        return MemoryAllocator.GetStatistics();
    }

    /// <summary>
    /// Gets what the driver has compiled for the pipelines of this device, to give it to <see cref="GraphicsDeviceOptions.PipelineCacheData"/> in the next run.
    /// </summary>
    /// <returns>The data of the driver, and a hash that the library adds at the end to find damage.</returns>
    /// <remarks>
    /// Data that is damaged, or that comes from an older version of the library, from another GPU or from another version of the driver, is ignored by the next device. The hash finds damage, but not
    /// a change that somebody makes on purpose: store the data in a folder that only the user can write.
    /// </remarks>
    /// <exception cref="GraphicsException">The driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The device is disposed.</exception>
    public byte[] GetPipelineCacheData()
    {
        ThrowIfDisposed();
        while (true)
        {
            nuint size = 0;
            vkGetPipelineCacheData(VkDevice, VkPipelineCache, &size, null).VkCheck("Unable to get the size of the pipeline cache.");
            var data = new byte[size + PipelineCacheHash.Size];
            VkResult result;
            fixed (byte* pData = data) result = vkGetPipelineCacheData(VkDevice, VkPipelineCache, &size, pData);

            // Another thread has created a pipeline since the first call
            if (result == VK_INCOMPLETE) continue;
            result.VkCheck("Unable to get the pipeline cache.");
            Array.Resize(ref data, (int)size + PipelineCacheHash.Size);
            PipelineCacheHash.Write(data);
            return data;
        }
    }

    /// <summary>
    /// Checks that the mipmaps of an image can be generated, which the drivers do with a blit.
    /// </summary>
    internal bool CanBlit(VkFormat format)
    {
        const VkFormatFeatureFlags Blit = VK_FORMAT_FEATURE_BLIT_SRC_BIT | VK_FORMAT_FEATURE_BLIT_DST_BIT;
        return (GetFormatFeatures(format) & Blit) == Blit;
    }

    /// <summary>
    /// Gets what the images of a format, with an optimal tiling, can do.
    /// </summary>
    internal VkFormatFeatureFlags GetFormatFeatures(VkFormat format)
    {
        if (!_formatFeatures.TryGetValue(format, out var features))
        {
            vkGetPhysicalDeviceFormatProperties(Adapter.VkPhysicalDevice, format, out var properties);
            features = properties.optimalTilingFeatures;
            _formatFeatures.TryAdd(format, features);
        }
        return features;
    }

    /// <summary>
    /// Names a native object. It must be called only when <see cref="GraphicsManager.IsDebugEnabled"/> is set.
    /// </summary>
    internal void SetNativeName(VkObjectType type, nint handle, string name)
    {
        fixed (byte* pName = Util.GetNativeString(name, stackalloc byte[Util.MaxStackString]))
        {
            var info = new VkDebugUtilsObjectNameInfoEXT { objectType = type, objectHandle = (ulong)handle, pObjectName = pName };
            Adapter.Manager.vkSetDebugUtilsObjectNameEXT.Invoke(VkDevice, &info).VkCheck("Unable to name an object.");
        }
    }

    private protected override void BeforeDispose() => WaitBeforeDispose();

    internal override void Destroy()
    {
        // A part of the fields is not set when the constructor fails
        if (VkDevice != default)
        {
            PointSampler?.Dispose();
            LinearSampler?.Dispose();
            AnisotropicSampler4x?.Dispose();
            DestroySubmissions();
            UploadChunks?.Destroy();
            TransientChunks?.Destroy();
            MemoryAllocator?.Dispose();
            vkDestroyPipelineCache(VkDevice, VkPipelineCache, null);
            vkDestroyDevice(VkDevice, null);
        }
        Adapter.Manager.ReleaseReference();
    }

    /// <summary>
    /// Checks that a resource can be used by this device, which is not disposed.
    /// </summary>
    internal void ThrowIfCannotUse([NotNull] GraphicsDeviceObject? resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ThrowIfDisposed();
        if (resource.Device != this) throw new GraphicsException($"A {resource.GetType().Name} can be used only by the device that created it.");
        resource.ThrowIfDisposed();
    }

    private VkPipelineCache CreatePipelineCache(ReadOnlySpan<byte> data)
    {
        data = GetUsablePipelineCacheData(data);
        fixed (byte* pData = data)
        {
            var info = new VkPipelineCacheCreateInfo { initialDataSize = (nuint)data.Length, pInitialData = pData };
            vkCreatePipelineCache(VkDevice, info, null, out var cache).VkCheck("Unable to create a pipeline cache.");
            return cache;
        }
    }

    /// <summary>
    /// Gets the part of the data for the driver, or nothing when it cannot be used. The driver may check only the header, and crash with damaged data.
    /// </summary>
    private ReadOnlySpan<byte> GetUsablePipelineCacheData(ReadOnlySpan<byte> data)
    {
        // The application has no data yet
        if (data.IsEmpty) return default;

        string reason;
        if (!PipelineCacheHash.IsPresent(data))
        {
            reason = "it has no hash. It is incomplete, or an older version of the library wrote it";
        }
        else if (!PipelineCacheHash.IsRight(data))
        {
            reason = "its hash is wrong. It is damaged";
        }
        else
        {
            data = data[..^PipelineCacheHash.Size];
            if (Adapter.IsPipelineCacheCompatible(data)) return data;
            reason = "it comes from another GPU or another version of the driver";
        }

        Adapter.Manager.Log(DebugLogLevel.Info, DebugLogKind.General, $"The data of the pipeline cache is ignored: {reason}.");
        return default;
    }

    /// <summary>
    /// Gets the extension that tells when a present is finished. Each one needs the extension of the instance from the same family. The validation layers know the first one since longer.
    /// </summary>
    internal static string? GetSwapchainMaintenanceExtension(IReadOnlySet<string> deviceExtensions, IReadOnlySet<string> instanceExtensions)
        => deviceExtensions.Contains(SwapchainMaintenanceExtensionName) && instanceExtensions.Contains(GraphicsManager.SurfaceMaintenanceExtensionName) ? SwapchainMaintenanceExtensionName
            : deviceExtensions.Contains(SwapchainMaintenanceKhrExtensionName) && instanceExtensions.Contains(GraphicsManager.SurfaceMaintenanceKhrExtensionName) ? SwapchainMaintenanceKhrExtensionName
            : null;

    /// <summary>
    /// Says whether the active validation layer knows the structures of <c>VK_EXT_present_timing</c> and <c>VK_KHR_present_id2</c>.
    /// </summary>
    internal static bool IsPresentTimingExtCompatibleWithValidationLayer(VkVersion? validationLayerVersion)
        => IsKnownByValidationLayer(validationLayerVersion, PresentTimingExtVersion);

    /// <summary>
    /// Chooses the extension that waits for a present, from their names only: the features must be checked too.
    /// </summary>
    internal static PresentWaitKind GetPresentWait(IReadOnlySet<string> deviceExtensions, IReadOnlySet<string> instanceExtensions, VkVersion? validationLayerVersion)
    {
        if (deviceExtensions.Contains(PresentWait2ExtensionName) && deviceExtensions.Contains(PresentId2ExtensionName)
            && instanceExtensions.Contains(GraphicsManager.SurfaceCapabilitiesExtensionName) && IsKnownByValidationLayer(validationLayerVersion, PresentWait2Version))
        {
            return PresentWaitKind.PresentWait2;
        }
        return deviceExtensions.Contains(PresentWaitExtensionName) && deviceExtensions.Contains(PresentIdExtensionName) ? PresentWaitKind.PresentWait : PresentWaitKind.None;
    }

    // A validation layer reports errors for the structures that are more recent than itself
    private static bool IsKnownByValidationLayer(VkVersion? validationLayerVersion, VkVersion introducedIn)
        => validationLayerVersion is not { } version || (uint)version >= (uint)introducedIn;

    private static PresentWaitKind GetSupportedPresentWait(GraphicsAdapter adapter, bool ignoresPresentWait2)
    {
        // The wait of MoltenVK (1.4.2) ends when the GPU has finished the frame, not when the frame is on the display: MVKPresentableSwapchainImage::presentCAMetalDrawable signals it from
        // addCompletedHandler of the command buffer. This condition can go when MoltenVK signals it from addPresentedHandler of the drawable.
        if (adapter.IsMoltenVK) return PresentWaitKind.None;

        var kind = GetPresentWait(adapter.SupportedExtensions, adapter.Manager.EnabledInstanceExtensions, adapter.Manager.ValidationLayerVersion);
        if (kind == PresentWaitKind.PresentWait2)
        {
            var presentWait2 = new VkPhysicalDevicePresentWait2FeaturesKHR();
            var presentId2 = new VkPhysicalDevicePresentId2FeaturesKHR { pNext = &presentWait2 };
            var queriedFeatures = new VkPhysicalDeviceFeatures2 { pNext = &presentId2 };
            vkGetPhysicalDeviceFeatures2(adapter.VkPhysicalDevice, &queriedFeatures);
            if (!ignoresPresentWait2 && presentWait2.presentWait2 != VK_FALSE && presentId2.presentId2 != VK_FALSE) return kind;
        }
        if (adapter.SupportedExtensions.Contains(PresentWaitExtensionName) && adapter.SupportedExtensions.Contains(PresentIdExtensionName))
        {
            var presentWait = new VkPhysicalDevicePresentWaitFeaturesKHR();
            var presentId = new VkPhysicalDevicePresentIdFeaturesKHR { pNext = &presentWait };
            var queriedFeatures = new VkPhysicalDeviceFeatures2 { pNext = &presentId };
            vkGetPhysicalDeviceFeatures2(adapter.VkPhysicalDevice, &queriedFeatures);
            if (presentWait.presentWait != VK_FALSE && presentId.presentId != VK_FALSE) return PresentWaitKind.PresentWait;
        }
        return PresentWaitKind.None;
    }

    private static VkTimeDomainKHR[] GetCalibrateableTimeDomains(GraphicsAdapter adapter)
    {
        var getDomains = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceCalibrateableTimeDomainsKHR>(adapter.Manager.VkInstance);
        if (getDomains.IsNull) return [];
        uint count = 0;
        if (getDomains.Invoke(adapter.VkPhysicalDevice, &count, null) != VK_SUCCESS || count == 0) return [];
        var domains = new VkTimeDomainKHR[count];
        fixed (VkTimeDomainKHR* pDomains = domains)
        {
            if (getDomains.Invoke(adapter.VkPhysicalDevice, &count, pDomains) != VK_SUCCESS) return [];
        }
        if (count < domains.Length) Array.Resize(ref domains, (int)count);
        return domains;
    }

    private static VkDevice CreateVkDevice(GraphicsAdapter adapter, in GraphicsDeviceOptions options, out GraphicsFeatures features, out HashSet<string> extensions, out bool hasPresentFences, out bool hasPresentTimingExt, out bool hasGoogleDisplayTiming, out PresentWaitKind presentWait)
    {
        var missingFeatures = options.RequiredFeatures & ~adapter.SupportedFeatures;
        if (missingFeatures != 0)
        {
            throw new GraphicsException($"The adapter `{adapter.DeviceName}` does not support the required features: {missingFeatures}");
        }

        features = options.RequiredFeatures | (options.OptionalFeatures & adapter.SupportedFeatures);
        extensions = new HashSet<string>(StringComparer.Ordinal);
        for (var bits = (ulong)features; bits != 0; bits &= bits - 1)
        {
            foreach (var extension in VkFeatureSet.GetRequiredExtensions((GraphicsFeatures)(1UL << BitOperations.TrailingZeroCount(bits))))
            {
                extensions.Add(extension);
            }
        }

        var requiredExtensions = options.RequiredExtensions ?? [];
        var missingExtensions = Array.FindAll(requiredExtensions, name => !adapter.IsExtensionUsable(name));
        if (missingExtensions.Length > 0)
        {
            throw new GraphicsException($"The adapter `{adapter.DeviceName}` does not support the required extensions: {string.Join(", ", missingExtensions)}");
        }
        extensions.UnionWith(requiredExtensions);

        // The specification asks to enable VK_KHR_portability_subset when it is there
        ReadOnlySpan<string> optionalExtensions = [.. options.OptionalExtensions ?? [], MemoryBudgetExtensionName, "VK_KHR_portability_subset"];
        foreach (var extension in optionalExtensions)
        {
            if (adapter.IsExtensionUsable(extension))
            {
                extensions.Add(extension);
            }
        }

        // The caller can also name the extension of a feature
        features |= VkFeatureSet.GetFeatures(extensions) & adapter.SupportedFeatures;

        // Its feature is supported by all the devices that have the extension. The structures of the two extensions are the same.
        var maintenanceExtension = (features & GraphicsFeatures.Presentation) != 0 ? GetSwapchainMaintenanceExtension(adapter.SupportedExtensions, adapter.Manager.EnabledInstanceExtensions) : null;
        hasPresentFences = maintenanceExtension is not null;
        if (maintenanceExtension is not null) extensions.Add(maintenanceExtension);
        hasPresentTimingExt = false;
        hasGoogleDisplayTiming = false;
        presentWait = PresentWaitKind.None;
        var presentTimingFeatures = new VkPhysicalDevicePresentTimingFeaturesEXT();
        var presentId2Features = new VkPhysicalDevicePresentId2FeaturesKHR();
        if ((features & GraphicsFeatures.Presentation) != 0)
        {
            if (adapter.SupportedExtensions.Contains(MutableSwapchainExtensionName)) extensions.Add(MutableSwapchainExtensionName);
            if (adapter.SupportedExtensions.Contains(HdrMetadataExtensionName)) extensions.Add(HdrMetadataExtensionName);
            if (options.EnablePresentTiming)
            {
                if (IsPresentTimingExtCompatibleWithValidationLayer(adapter.Manager.ValidationLayerVersion)
                    && adapter.Manager.EnabledInstanceExtensions.Contains(GraphicsManager.SurfaceCapabilitiesExtensionName)
                    && adapter.SupportedExtensions.Contains(PresentTimingExtensionName)
                    && adapter.SupportedExtensions.Contains(PresentId2ExtensionName)
                    && adapter.SupportedExtensions.Contains(CalibratedTimestampsExtensionName))
                {
                    var queriedPresentTiming = new VkPhysicalDevicePresentTimingFeaturesEXT();
                    var queriedPresentId2 = new VkPhysicalDevicePresentId2FeaturesKHR { pNext = &queriedPresentTiming };
                    var queriedFeatures = new VkPhysicalDeviceFeatures2 { pNext = &queriedPresentId2 };
                    vkGetPhysicalDeviceFeatures2(adapter.VkPhysicalDevice, &queriedFeatures);
                    if (queriedPresentTiming.presentTiming != VK_FALSE && queriedPresentId2.presentId2 != VK_FALSE)
                    {
                        hasPresentTimingExt = true;
                        extensions.Add(PresentTimingExtensionName);
                        extensions.Add(PresentId2ExtensionName);
                        extensions.Add(CalibratedTimestampsExtensionName);
                        presentTimingFeatures.presentTiming = VK_TRUE;
                        presentId2Features.presentId2 = VK_TRUE;
                    }
                }
                if (adapter.SupportedExtensions.Contains(GoogleDisplayTimingExtensionName))
                {
                    hasGoogleDisplayTiming = true;
                    extensions.Add(GoogleDisplayTimingExtensionName);
                }
            }
            if (options.EnablePresentWait)
            {
                presentWait = GetSupportedPresentWait(adapter, options.IgnoresPresentWait2);
                ReadOnlySpan<string> presentWaitExtensions = presentWait switch
                {
                    PresentWaitKind.PresentWait2 => [PresentId2ExtensionName, PresentWait2ExtensionName],
                    PresentWaitKind.PresentWait => [PresentIdExtensionName, PresentWaitExtensionName],
                    _ => []
                };
                foreach (var extension in presentWaitExtensions) extensions.Add(extension);
                presentId2Features.presentId2 |= presentWait == PresentWaitKind.PresentWait2;
            }
        }
        var presentFenceFeature = new VkPhysicalDeviceSwapchainMaintenance1FeaturesEXT { swapchainMaintenance1 = true };
        var presentWait2Features = new VkPhysicalDevicePresentWait2FeaturesKHR { presentWait2 = true };
        var presentIdFeatures = new VkPhysicalDevicePresentIdFeaturesKHR { presentId = true };
        var presentWaitFeatures = new VkPhysicalDevicePresentWaitFeaturesKHR { presentWait = true };

        var priority = 1.0f;
        var queueInfo = new VkDeviceQueueCreateInfo
        {
            queueFamilyIndex = adapter.QueueFamilyIndex,
            queueCount = 1,
            pQueuePriorities = &priority
        };

        var featureSet = new VkFeatureSet();
        featureSet.Enable(features);
        featureSet.EnablePromoted(extensions);
        void* next = VkFeatureSet.Chain(&featureSet, features);
        var portability = new VkPhysicalDevicePortabilitySubsetFeaturesKHR { imageViewFormatReinterpretation = true };
        if (extensions.Contains("VK_KHR_portability_subset") && adapter.SupportsPlaneViews)
        {
            portability.pNext = next;
            next = &portability;
        }
        if (hasPresentFences)
        {
            presentFenceFeature.pNext = next;
            next = &presentFenceFeature;
        }
        if (presentId2Features.presentId2)
        {
            presentId2Features.pNext = next;
            next = &presentId2Features;
        }
        if (hasPresentTimingExt)
        {
            presentTimingFeatures.pNext = next;
            next = &presentTimingFeatures;
        }
        if (presentWait == PresentWaitKind.PresentWait2)
        {
            presentWait2Features.pNext = next;
            next = &presentWait2Features;
        }
        else if (presentWait == PresentWaitKind.PresentWait)
        {
            presentIdFeatures.pNext = next;
            presentWaitFeatures.pNext = &presentIdFeatures;
            next = &presentWaitFeatures;
        }
        using var nativeExtensions = new NativeStringArray(extensions);
        var createInfo = new VkDeviceCreateInfo
        {
            pNext = next,
            queueCreateInfoCount = 1,
            pQueueCreateInfos = &queueInfo,
            enabledExtensionCount = nativeExtensions.Count,
            ppEnabledExtensionNames = nativeExtensions.Pointer
        };

        vkCreateDevice(adapter.VkPhysicalDevice, createInfo, null, out var device)
            .VkCheck("Unable to create device.");
        return device;
    }
}
