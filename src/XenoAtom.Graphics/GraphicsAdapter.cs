// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// A graphics adapter of the system, capable of creating a <see cref="GraphicsDevice"/>. It belongs to its <see cref="GraphicsManager"/>.
/// </summary>
/// <remarks>Except for window queries, the members of this class can be used from any thread.</remarks>
public sealed unsafe partial class GraphicsAdapter
{
    private readonly GraphicsVersion _apiVersion;
    private readonly GraphicsVersion _driverVersion;
    private readonly Guid _deviceUuid;
    private readonly Guid _driverUuid;
    private readonly HashSet<string> _extensions;

    internal readonly VkPhysicalDevice VkPhysicalDevice;
    internal readonly VkPhysicalDeviceLimits VkLimits;
    internal readonly VkPhysicalDeviceMemoryProperties MemoryProperties;
    internal readonly ulong MaxMemoryAllocationSize;
    internal readonly uint MaxPerSetDescriptors;
    internal readonly Guid PipelineCacheUuid;

    // The family with graphics and compute used by the devices, or uint.MaxValue.
    internal readonly uint QueueFamilyIndex = uint.MaxValue;

    internal readonly bool SupportsTimestamps;

    // A test changes it, to have a small limit with any driver
    internal ulong MaxTimelineValueDifference;
    internal readonly bool SupportsComputeSubgroupSize;
    internal readonly uint MaxVertexAttributeDivisor;

    // Can be changed by the tests
    internal bool SupportsFirstInstanceWithDivisor { get; set; }

    internal GraphicsAdapter(GraphicsManager manager, VkPhysicalDevice physicalDevice)
    {
        Manager = manager;
        VkPhysicalDevice = physicalDevice;

        vkGetPhysicalDeviceProperties(physicalDevice, out var baseProperties);
        var version = new VkVersion(baseProperties.apiVersion);
        _apiVersion = new((int)version.Major, (int)version.Minor, (int)version.Patch, 0);
        var hasMinimumVersion = baseProperties.apiVersion >= GraphicsManager.VkApiVersion;
        VkLimits = baseProperties.limits;
        Limits = new GraphicsLimits(baseProperties.limits);
        vkGetPhysicalDeviceMemoryProperties(physicalDevice, out MemoryProperties);

        // An older adapter cannot create a device: it is listed with its identity, which exists since Vulkan 1.1
        var hasIdentity = baseProperties.apiVersion >= VK_API_VERSION_1_1;
        var properties = new VkPhysicalDeviceProperties2();
        var id = new VkPhysicalDeviceIDProperties();
        var vulkan11 = new VkPhysicalDeviceVulkan11Properties();
        var vulkan12 = new VkPhysicalDeviceVulkan12Properties { pNext = &vulkan11 };
        var vulkan13 = new VkPhysicalDeviceVulkan13Properties { pNext = &vulkan12 };
        if (hasIdentity)
        {
            properties.pNext = hasMinimumVersion ? &vulkan13 : &id;
            vkGetPhysicalDeviceProperties2(physicalDevice, &properties);
        }

        SubgroupSize = vulkan11.subgroupSize;
        MinSubgroupSize = vulkan13.minSubgroupSize;
        MaxSubgroupSize = vulkan13.maxSubgroupSize;
        SupportsComputeSubgroupSize = (vulkan13.requiredSubgroupSizeStages & VK_SHADER_STAGE_COMPUTE_BIT) != 0;
        MaxMemoryAllocationSize = vulkan11.maxMemoryAllocationSize;
        MaxPerSetDescriptors = vulkan11.maxPerSetDescriptors;
        MaxTimelineValueDifference = vulkan12.maxTimelineSemaphoreValueDifference;

        DeviceName = Marshal.PtrToStringUTF8((nint)baseProperties.deviceName)!;
        DriverName = Marshal.PtrToStringUTF8((nint)vulkan12.driverName)!;
        DriverInfo = Marshal.PtrToStringUTF8((nint)vulkan12.driverInfo)!;
        IsMoltenVK = vulkan12.driverID == VK_DRIVER_ID_MOLTENVK;
        VendorId = baseProperties.vendorID;
        DeviceId = baseProperties.deviceID;

        var driverVersion = new VkVersion(baseProperties.driverVersion);
        _driverVersion = new((int)driverVersion.Major, (int)driverVersion.Minor, (int)driverVersion.Patch, 0);

        Kind = baseProperties.deviceType switch
        {
            VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU => GraphicsAdapterKind.DiscreteGpu,
            VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU => GraphicsAdapterKind.IntegratedGpu,
            VK_PHYSICAL_DEVICE_TYPE_VIRTUAL_GPU => GraphicsAdapterKind.VirtualGpu,
            VK_PHYSICAL_DEVICE_TYPE_CPU => GraphicsAdapterKind.Cpu,
            _ => GraphicsAdapterKind.Other
        };

        _deviceUuid = new Guid(new ReadOnlySpan<byte>(hasMinimumVersion ? vulkan11.deviceUUID : id.deviceUUID, 16), bigEndian: true);
        _driverUuid = new Guid(new ReadOnlySpan<byte>(hasMinimumVersion ? vulkan11.driverUUID : id.driverUUID, 16), bigEndian: true);
        PipelineCacheUuid = new Guid(new ReadOnlySpan<byte>(baseProperties.pipelineCacheUUID, 16), bigEndian: true);
        if (hasMinimumVersion ? vulkan11.deviceLUIDValid : id.deviceLUIDValid) DeviceLuid = *(ulong*)(hasMinimumVersion ? vulkan11.deviceLUID : id.deviceLUID);

        vkEnumerateDeviceExtensionProperties(physicalDevice, default, out var extensionCount)
            .VkCheck("Unable to enumerate the device extensions.");
        var extensions = new VkExtensionProperties[extensionCount];
        vkEnumerateDeviceExtensionProperties(physicalDevice, default, extensions)
            .VkCheck("Unable to enumerate the device extensions.");
        _extensions = GraphicsManager.ToNames(extensions);

        if (hasIdentity && _extensions.Contains("VK_EXT_physical_device_drm"))
        {
            var drm = new VkPhysicalDeviceDrmPropertiesEXT();
            properties.pNext = &drm;
            vkGetPhysicalDeviceProperties2(physicalDevice, &properties);
            if (drm.hasPrimary) DrmPrimaryNode = new DrmNode((uint)drm.primaryMajor, (uint)drm.primaryMinor);
            if (drm.hasRender) DrmRenderNode = new DrmNode((uint)drm.renderMajor, (uint)drm.renderMinor);
        }

        if (!hasMinimumVersion) return;

        if (_extensions.Contains("VK_KHR_portability_subset"))
        {
            // A plane view has a different component count from its multi-planar image.
            var portability = new VkPhysicalDevicePortabilitySubsetFeaturesKHR();
            var features = new VkPhysicalDeviceFeatures2 { pNext = &portability };
            vkGetPhysicalDeviceFeatures2(physicalDevice, &features);
            SupportsPlaneViews = portability.imageViewFormatReinterpretation;
        }

        if (_extensions.Contains(VkFeatureSet.VertexAttributeDivisorExtensionName))
        {
            var divisor = new VkPhysicalDeviceVertexAttributeDivisorProperties();
            properties.pNext = &divisor;
            vkGetPhysicalDeviceProperties2(physicalDevice, &properties);
            MaxVertexAttributeDivisor = divisor.maxVertexAttribDivisor;
            SupportsFirstInstanceWithDivisor = divisor.supportsNonZeroFirstInstance;
        }

        vkGetPhysicalDeviceQueueFamilyProperties(physicalDevice, out var familyCount);
        var families = new VkQueueFamilyProperties[familyCount];
        vkGetPhysicalDeviceQueueFamilyProperties(physicalDevice, families);
        const VkQueueFlags requiredFlags = VK_QUEUE_GRAPHICS_BIT | VK_QUEUE_COMPUTE_BIT;
        for (var i = 0; i < families.Length; i++)
        {
            if ((families[i].queueFlags & requiredFlags) == requiredFlags)
            {
                QueueFamilyIndex = (uint)i;
                SupportsTimestamps = families[i].timestampValidBits != 0;
                break;
            }
        }

        SupportedFeatures = VkFeatureSet.GetSupported(physicalDevice, IsExtensionUsable, out var hasBaseline);
        IsSupported = hasBaseline && QueueFamilyIndex != uint.MaxValue;
    }

    /// <summary>
    /// Gets the manager associated with this adapter.
    /// </summary>
    public GraphicsManager Manager { get; }

    /// <summary>
    /// Gets a value indicating whether a device can be created: the adapter supports <see cref="GraphicsManager.MinimumApiVersion"/> and has
    /// a queue for graphics and compute.
    /// </summary>
    public bool IsSupported { get; }

    /// <summary>
    /// Gets the optional features that a device of this adapter can enable.
    /// </summary>
    public GraphicsFeatures SupportedFeatures { get; }

    /// <summary>
    /// Gets the maximum sizes and counts of this adapter.
    /// </summary>
    public GraphicsLimits Limits { get; internal set; }

    /// <summary>
    /// Gets the names of the Vulkan device extensions that a device of this adapter can enable.
    /// </summary>
    public IReadOnlySet<string> SupportedExtensions => _extensions;

    /// <summary>
    /// Gets the name of the device.
    /// </summary>
    public string DeviceName { get; }

    /// <summary>
    /// Gets the name of the driver. It is empty when the adapter is older than <see cref="GraphicsManager.MinimumApiVersion"/>.
    /// </summary>
    public string DriverName { get; }

    /// <summary>
    /// Gets information about the driver. It is empty when the adapter is older than <see cref="GraphicsManager.MinimumApiVersion"/>.
    /// </summary>
    public string DriverInfo { get; }

    /// <summary>
    /// True for MoltenVK, whose swapchain differs from the ones of the other drivers.
    /// </summary>
    internal bool IsMoltenVK { get; }

    internal bool SupportsPlaneViews { get; } = true;

    /// <summary>
    /// Gets the PCI id of the vendor, or the id that Khronos gives to the vendor.
    /// </summary>
    public uint VendorId { get; }

    /// <summary>
    /// Gets the id that the vendor gives to the device.
    /// </summary>
    public uint DeviceId { get; }

    /// <summary>
    /// Gets the version of Vulkan supported by this adapter (major, minor and patch).
    /// </summary>
    public ref readonly GraphicsVersion ApiVersion => ref _apiVersion;

    /// <summary>
    /// Gets the version of the driver for this adapter. Its meaning depends on the vendor.
    /// </summary>
    public ref readonly GraphicsVersion DriverVersion => ref _driverVersion;

    /// <summary>
    /// Gets the UUID of the device: the same in every process and API that exposes it, as long as the driver and the device do not change.
    /// </summary>
    /// <remarks>
    /// Notice that this GUID is a Variant 1 UUID, big-endian (see https://en.wikipedia.org/wiki/Universally_unique_identifier#Encoding).
    /// </remarks>
    public ref readonly Guid DeviceUuid => ref _deviceUuid;

    /// <summary>
    /// Gets the UUID of the driver. Opaque external handles can only be shared between devices with the same device and driver UUIDs.
    /// </summary>
    /// <remarks>
    /// Notice that this GUID is a Variant 1 UUID, big-endian (see https://en.wikipedia.org/wiki/Universally_unique_identifier#Encoding).
    /// </remarks>
    public ref readonly Guid DriverUuid => ref _driverUuid;

    /// <summary>
    /// Gets the LUID of the device, which Windows gives to an adapter until the next reboot, or <c>null</c> when the driver has none.
    /// </summary>
    public ulong? DeviceLuid { get; }

    /// <summary>
    /// Gets the primary node of the device in the DRM subsystem of Linux (<c>/dev/dri/card*</c>), or <c>null</c> when the driver does not tell it.
    /// </summary>
    public DrmNode? DrmPrimaryNode { get; }

    /// <summary>
    /// Gets the render node of the device in the DRM subsystem of Linux (<c>/dev/dri/renderD*</c>), or <c>null</c> when the driver does not tell it.
    /// </summary>
    public DrmNode? DrmRenderNode { get; }

    /// <summary>
    /// Gets the kind of the adapter.
    /// </summary>
    public GraphicsAdapterKind Kind { get; }

    /// <summary>
    /// Gets the default subgroup size of the shaders.
    /// </summary>
    public uint SubgroupSize { get; }

    /// <summary>
    /// Gets the minimum value of <see cref="ComputePipelineDescription.RequestedSubgroupSize"/>.
    /// </summary>
    public uint MinSubgroupSize { get; }

    /// <summary>
    /// Gets the maximum value of <see cref="ComputePipelineDescription.RequestedSubgroupSize"/>.
    /// </summary>
    public uint MaxSubgroupSize { get; }

    /// <summary>
    /// Creates a new <see cref="GraphicsDevice"/> with the default options.
    /// </summary>
    /// <returns>A new device, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The adapter is not supported (<see cref="IsSupported"/>), or the driver failed to create the device.</exception>
    public GraphicsDevice CreateDevice() => CreateDevice(new GraphicsDeviceOptions());

    /// <summary>
    /// Creates a new <see cref="GraphicsDevice"/> with the specified options.
    /// </summary>
    /// <param name="options">The graphics device options.</param>
    /// <returns>A new device, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The adapter is not supported (<see cref="IsSupported"/>), does not have a required feature or
    /// extension, or the driver failed to create the device.</exception>
    public GraphicsDevice CreateDevice(in GraphicsDeviceOptions options)
    {
        if (!IsSupported)
        {
            throw new GraphicsException($"The adapter `{DeviceName}` (Vulkan {ApiVersion}) cannot be used: Vulkan 1.3 and a queue for graphics and compute are required.");
        }

        return new GraphicsDevice(this, options);
    }

    /// <summary>Lists the native image formats and color spaces this adapter can use together on a surface.</summary>
    /// <param name="source">The window or layer to ask about. Call on its thread, also while a swapchain uses it.</param>
    /// <returns>The supported pairs, not the physical limits of the screen. Query again after a screen change.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="GraphicsException">The surface cannot be created or queried.</exception>
    /// <exception cref="ObjectDisposedException">The native instance has been destroyed.</exception>
    public SwapchainFormat[] GetSwapchainFormats(SwapchainSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!IsSupported || (SupportedFeatures & GraphicsFeatures.Presentation) == 0) return [];

        Manager.AddReference();
        VkSurfaceKHR surface = default;
        try
        {
            surface = VkSurfaceUtil.CreateSurface(Manager, source);
            vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceSupportKHR>(Manager.VkInstance)
                .Invoke(VkPhysicalDevice, QueueFamilyIndex, surface, out var canPresent).VkCheck("Unable to query the support of the surface.");
            if (!canPresent) return [];

            var formats = new List<SwapchainFormat>();
            foreach (var native in VkSurfaceUtil.GetFormats(this, surface))
            {
                if (VkSurfaceUtil.GetFormat(native, Manager.EnabledInstanceExtensions) is { } format) formats.Add(format);
            }
            return formats.ToArray();
        }
        finally
        {
            if (surface != default) vkGetInstanceProcAddr<PFN_vkDestroySurfaceKHR>(Manager.VkInstance).Invoke(Manager.VkInstance, surface, null);
            Manager.ReleaseReference();
        }
    }

    /// <inheritdoc />
    public override string ToString() => $"{DeviceName} ({Kind}, Vulkan {ApiVersion})";

    // VK_KHR_swapchain is only valid with the instance extension it depends on
    internal bool IsExtensionUsable(string name)
        => _extensions.Contains(name) && (name != "VK_KHR_swapchain" || Manager.EnabledInstanceExtensions.Contains(GraphicsManager.SurfaceExtensionName));

    /// <summary>
    /// Checks the header of the data of a pipeline cache: another GPU or version of the driver cannot use it.
    /// </summary>
    internal bool IsPipelineCacheCompatible(ReadOnlySpan<byte> data)
    {
        if (data.Length < sizeof(VkPipelineCacheHeaderVersionOne)) return false;
        var header = MemoryMarshal.Read<VkPipelineCacheHeaderVersionOne>(data);
        return header.headerSize == sizeof(VkPipelineCacheHeaderVersionOne)
               && header.headerVersion == VK_PIPELINE_CACHE_HEADER_VERSION_ONE
               && header.vendorID == VendorId
               && header.deviceID == DeviceId
               && new Guid(new ReadOnlySpan<byte>(header.pipelineCacheUUID, 16), bigEndian: true) == PipelineCacheUuid;
    }
}
