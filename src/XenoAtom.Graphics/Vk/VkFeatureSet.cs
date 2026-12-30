// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Numerics;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// The feature structures of Vulkan and their mapping to <see cref="GraphicsFeatures"/>, used both to query an adapter and to create a device.
/// </summary>
internal unsafe struct VkFeatureSet
{
    public const string VertexAttributeDivisorExtensionName = "VK_KHR_vertex_attribute_divisor";

    private VkPhysicalDeviceFeatures2 _core;
    private VkPhysicalDeviceVulkan11Features _vulkan11;
    private VkPhysicalDeviceVulkan12Features _vulkan12;
    private VkPhysicalDeviceVulkan13Features _vulkan13;
    private VkPhysicalDeviceVertexAttributeDivisorFeatures _attributeDivisor;
    private VkPhysicalDeviceShaderSubgroupRotateFeaturesKHR _subgroupRotate;
    private VkPhysicalDeviceWorkgroupMemoryExplicitLayoutFeaturesKHR _workgroupLayout;

    public VkFeatureSet()
    {
        _core = new();
        _vulkan11 = new();
        _vulkan12 = new();
        _vulkan13 = new();
        _attributeDivisor = new();
        _subgroupRotate = new();
        _workgroupLayout = new();
    }

    /// <summary>
    /// Queries the features of a device of Vulkan 1.3. <paramref name="supportsExtension"/> says if the device has an extension.
    /// </summary>
    public static GraphicsFeatures GetSupported(VkPhysicalDevice physicalDevice, Func<string, bool> supportsExtension, out bool hasBaseline)
    {
        var candidates = GraphicsFeatures.None;
        for (var bits = (ulong)(GraphicsFeatures.Default | GraphicsFeatures.RobustBufferAccess | GraphicsFeatures.RobustImageAccess); bits != 0; bits &= bits - 1)
        {
            var feature = (GraphicsFeatures)(1UL << BitOperations.TrailingZeroCount(bits));
            if (AreSupported(GetRequiredExtensions(feature), supportsExtension))
            {
                candidates |= feature;
            }
        }

        var set = new VkFeatureSet();
        vkGetPhysicalDeviceFeatures2(physicalDevice, Chain(&set, candidates));

        hasBaseline = set.AccessBaseline(enable: false);
        var supported = GraphicsFeatures.None;
        for (var bits = (ulong)candidates; bits != 0; bits &= bits - 1)
        {
            var feature = (GraphicsFeatures)(1UL << BitOperations.TrailingZeroCount(bits));
            if (set.Access(feature, enable: false))
            {
                supported |= feature;
            }
        }

        return supported;
    }

    /// <summary>
    /// Sets the bits of the baseline and of the given features.
    /// </summary>
    public void Enable(GraphicsFeatures features)
    {
        AccessBaseline(enable: true);
        for (var bits = (ulong)features; bits != 0; bits &= bits - 1)
        {
            Access((GraphicsFeatures)(1UL << BitOperations.TrailingZeroCount(bits)), enable: true);
        }
    }

    /// <summary>
    /// Sets the bits of the extensions that are a part of Vulkan 1.3: it does not allow to enable one of them without its features.
    /// </summary>
    public void EnablePromoted(HashSet<string> extensions)
    {
        if (extensions.Contains("VK_KHR_draw_indirect_count")) _vulkan12.drawIndirectCount = true;
        if (extensions.Contains("VK_KHR_sampler_mirror_clamp_to_edge")) _vulkan12.samplerMirrorClampToEdge = true;
        if (extensions.Contains("VK_EXT_descriptor_indexing")) _vulkan12.descriptorIndexing = true;
        if (extensions.Contains("VK_EXT_sampler_filter_minmax")) _vulkan12.samplerFilterMinmax = true;
        if (extensions.Contains("VK_EXT_shader_viewport_index_layer")) _vulkan12.shaderOutputViewportIndex = _vulkan12.shaderOutputLayer = true;
    }

    /// <summary>
    /// Gets the features whose extensions are all enabled.
    /// </summary>
    public static GraphicsFeatures GetFeatures(HashSet<string> extensions)
    {
        var features = extensions.Contains("VK_KHR_shader_draw_parameters") ? GraphicsFeatures.ShaderDrawParameters : GraphicsFeatures.None;
        for (var bits = (ulong)GraphicsFeatures.Default; bits != 0; bits &= bits - 1)
        {
            var feature = (GraphicsFeatures)(1UL << BitOperations.TrailingZeroCount(bits));
            var required = GetRequiredExtensions(feature);
            if (required.Length > 0 && Array.TrueForAll(required, extensions.Contains)) features |= feature;
        }
        return features;
    }

    /// <summary>
    /// Links the structures needed by the given features. The set must not move while the result is used.
    /// </summary>
    public static VkPhysicalDeviceFeatures2* Chain(VkFeatureSet* set, GraphicsFeatures features)
    {
        void* next = null;
        if ((features & GraphicsFeatures.ShaderSubgroupRotate) != 0)
        {
            set->_subgroupRotate.pNext = next;
            next = &set->_subgroupRotate;
        }
        if ((features & GraphicsFeatures.WorkgroupMemoryExplicitLayout) != 0)
        {
            set->_workgroupLayout.pNext = next;
            next = &set->_workgroupLayout;
        }
        if ((features & GraphicsFeatures.VertexAttributeDivisor) != 0)
        {
            set->_attributeDivisor.pNext = next;
            next = &set->_attributeDivisor;
        }
        set->_vulkan13.pNext = next;
        set->_vulkan12.pNext = &set->_vulkan13;
        set->_vulkan11.pNext = &set->_vulkan12;
        set->_core.pNext = &set->_vulkan11;
        return &set->_core;
    }

    /// <summary>
    /// Gets the device extensions that a feature needs. May be empty.
    /// </summary>
    public static string[] GetRequiredExtensions(GraphicsFeatures feature) => feature switch
    {
        GraphicsFeatures.ShaderSubgroupRotate => ["VK_KHR_shader_subgroup_rotate"],
        GraphicsFeatures.WorkgroupMemoryExplicitLayout => ["VK_KHR_workgroup_memory_explicit_layout"],
        GraphicsFeatures.Presentation => ["VK_KHR_swapchain"],
        GraphicsFeatures.ExternalMemoryFd => ["VK_KHR_external_memory_fd"],
        GraphicsFeatures.ExternalMemoryDmaBuf => ["VK_KHR_external_memory_fd", "VK_EXT_external_memory_dma_buf"],
        GraphicsFeatures.ExternalMemoryWin32 => ["VK_KHR_external_memory_win32"],
        GraphicsFeatures.MetalObjects => ["VK_EXT_metal_objects"],
        GraphicsFeatures.Win32KeyedMutex => ["VK_KHR_external_memory_win32", "VK_KHR_win32_keyed_mutex"],
        GraphicsFeatures.DrmFormatModifier => ["VK_EXT_image_drm_format_modifier"],
        GraphicsFeatures.ExternalSemaphoreFd => ["VK_KHR_external_semaphore_fd"],
        GraphicsFeatures.ExternalSemaphoreWin32 => ["VK_KHR_external_semaphore_win32"],
        GraphicsFeatures.ForeignQueueFamily => ["VK_EXT_queue_family_foreign"],
        GraphicsFeatures.VertexAttributeDivisor => [VertexAttributeDivisorExtensionName],
        _ => []
    };

    private static bool AreSupported(ReadOnlySpan<string> extensions, Func<string, bool> supportsExtension)
    {
        foreach (var extension in extensions)
        {
            if (!supportsExtension(extension)) return false;
        }
        return true;
    }

    // Features that Vulkan 1.3 requires of every device.
    private bool AccessBaseline(bool enable)
        => Bit(ref _vulkan13.dynamicRendering, enable)
           & Bit(ref _vulkan13.synchronization2, enable)
           & Bit(ref _vulkan13.maintenance4, enable)
           & Bit(ref _vulkan13.subgroupSizeControl, enable)
           & Bit(ref _vulkan13.computeFullSubgroups, enable)
           & Bit(ref _vulkan13.shaderDemoteToHelperInvocation, enable)
           & Bit(ref _vulkan13.shaderTerminateInvocation, enable)
           & Bit(ref _vulkan13.shaderZeroInitializeWorkgroupMemory, enable)
           & Bit(ref _vulkan13.shaderIntegerDotProduct, enable)
           & Bit(ref _vulkan12.timelineSemaphore, enable)
           & Bit(ref _vulkan12.hostQueryReset, enable)
           & Bit(ref _vulkan12.vulkanMemoryModel, enable)
           & Bit(ref _vulkan12.vulkanMemoryModelDeviceScope, enable)
           & Bit(ref _vulkan12.uniformBufferStandardLayout, enable)
           & Bit(ref _vulkan12.shaderSubgroupExtendedTypes, enable);

    // The one table between the features of the library and the ones of Vulkan: it enables the bits of a feature, or says if they are all set.
    private bool Access(GraphicsFeatures feature, bool enable)
    {
        ref var core = ref _core.features;
        return feature switch
        {
            GraphicsFeatures.GeometryShader => Bit(ref core.geometryShader, enable),
            GraphicsFeatures.MultipleViewports => Bit(ref core.multiViewport, enable),
            GraphicsFeatures.IndependentBlend => Bit(ref core.independentBlend, enable),
            GraphicsFeatures.DualSourceBlend => Bit(ref core.dualSrcBlend, enable),
            GraphicsFeatures.SampleRateShading => Bit(ref core.sampleRateShading, enable),
            GraphicsFeatures.FillModeNonSolid => Bit(ref core.fillModeNonSolid, enable),
            GraphicsFeatures.DepthClamp => Bit(ref core.depthClamp, enable),
            GraphicsFeatures.DepthBiasClamp => Bit(ref core.depthBiasClamp, enable),
            GraphicsFeatures.SamplerAnisotropy => Bit(ref core.samplerAnisotropy, enable),
            GraphicsFeatures.TextureCompressionBC => Bit(ref core.textureCompressionBC, enable),
            GraphicsFeatures.TextureCompressionETC2 => Bit(ref core.textureCompressionETC2, enable),
            GraphicsFeatures.ImageCubeArray => Bit(ref core.imageCubeArray, enable),
            GraphicsFeatures.MultiDrawIndirect => Bit(ref core.multiDrawIndirect, enable),
            GraphicsFeatures.DrawIndirectFirstInstance => Bit(ref core.drawIndirectFirstInstance, enable),
            GraphicsFeatures.FullDrawIndexUInt32 => Bit(ref core.fullDrawIndexUint32, enable),
            GraphicsFeatures.VertexPipelineStoresAndAtomics => Bit(ref core.vertexPipelineStoresAndAtomics, enable),
            GraphicsFeatures.FragmentStoresAndAtomics => Bit(ref core.fragmentStoresAndAtomics, enable),
            GraphicsFeatures.StorageImageExtendedFormats => Bit(ref core.shaderStorageImageExtendedFormats, enable),
            GraphicsFeatures.StorageImageReadWithoutFormat => Bit(ref core.shaderStorageImageReadWithoutFormat, enable),
            GraphicsFeatures.StorageImageWriteWithoutFormat => Bit(ref core.shaderStorageImageWriteWithoutFormat, enable),
            GraphicsFeatures.ShaderClipCullDistance => Bit(ref core.shaderClipDistance, enable) & Bit(ref core.shaderCullDistance, enable),
            GraphicsFeatures.ShaderFloat64 => Bit(ref core.shaderFloat64, enable),
            GraphicsFeatures.ShaderInt64 => Bit(ref core.shaderInt64, enable),
            GraphicsFeatures.ShaderInt16 => Bit(ref core.shaderInt16, enable),
            GraphicsFeatures.ShaderFloat16 => Bit(ref _vulkan12.shaderFloat16, enable),
            GraphicsFeatures.ShaderInt8 => Bit(ref _vulkan12.shaderInt8, enable),
            GraphicsFeatures.Storage16Bit => Bit(ref _vulkan11.storageBuffer16BitAccess, enable) & Bit(ref _vulkan11.uniformAndStorageBuffer16BitAccess, enable),
            GraphicsFeatures.Storage8Bit => Bit(ref _vulkan12.storageBuffer8BitAccess, enable) & Bit(ref _vulkan12.uniformAndStorageBuffer8BitAccess, enable),
            GraphicsFeatures.ScalarBlockLayout => Bit(ref _vulkan12.scalarBlockLayout, enable),
            GraphicsFeatures.ShaderDrawParameters => Bit(ref _vulkan11.shaderDrawParameters, enable),
            GraphicsFeatures.ShaderSubgroupRotate => Bit(ref _subgroupRotate.shaderSubgroupRotate, enable),
            GraphicsFeatures.WorkgroupMemoryExplicitLayout => Bit(ref _workgroupLayout.workgroupMemoryExplicitLayout, enable)
                                                              & Bit(ref _workgroupLayout.workgroupMemoryExplicitLayoutScalarBlockLayout, enable)
                                                              & Bit(ref _workgroupLayout.workgroupMemoryExplicitLayout8BitAccess, enable)
                                                              & Bit(ref _workgroupLayout.workgroupMemoryExplicitLayout16BitAccess, enable),
            GraphicsFeatures.RobustBufferAccess => Bit(ref core.robustBufferAccess, enable),
            GraphicsFeatures.RobustImageAccess => Bit(ref _vulkan13.robustImageAccess, enable),
            GraphicsFeatures.VertexAttributeDivisor => Bit(ref _attributeDivisor.vertexAttributeInstanceRateDivisor, enable),
            GraphicsFeatures.SampledImageArrayDynamicIndexing => Bit(ref core.shaderSampledImageArrayDynamicIndexing, enable),
            GraphicsFeatures.SampledImageArrayNonUniformIndexing => Bit(ref _vulkan12.shaderSampledImageArrayNonUniformIndexing, enable),
            GraphicsFeatures.PartiallyBoundArrays => Bit(ref _vulkan12.descriptorBindingPartiallyBound, enable),
            GraphicsFeatures.RuntimeSizedArrays => Bit(ref _vulkan12.runtimeDescriptorArray, enable),
            // The extensions are enough
            GraphicsFeatures.Presentation
                or GraphicsFeatures.ExternalMemoryFd or GraphicsFeatures.ExternalMemoryDmaBuf or GraphicsFeatures.ExternalMemoryWin32 or GraphicsFeatures.Win32KeyedMutex or GraphicsFeatures.DrmFormatModifier
                or GraphicsFeatures.ExternalSemaphoreFd or GraphicsFeatures.ExternalSemaphoreWin32 or GraphicsFeatures.ForeignQueueFamily => true,
            GraphicsFeatures.MetalObjects => OperatingSystem.IsMacOS(),
            _ => throw new ArgumentOutOfRangeException(nameof(feature), feature, "Unknown feature")
        };
    }

    private static bool Bit(ref VkBool32 field, bool enable)
    {
        if (enable) field = VK_TRUE;
        return field != VK_FALSE;
    }
}
