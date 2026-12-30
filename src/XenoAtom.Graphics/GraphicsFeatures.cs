// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;

namespace XenoAtom.Graphics;

/// <summary>
/// The optional features of a <see cref="GraphicsDevice"/>. <see cref="GraphicsAdapter.SupportedFeatures"/> gives the ones an adapter supports,
/// <see cref="GraphicsDeviceOptions.RequiredFeatures"/> and <see cref="GraphicsDeviceOptions.OptionalFeatures"/> the ones to enable, and
/// <see cref="GraphicsDevice.Features"/> the ones that are enabled.
/// </summary>
/// <remarks>
/// What Vulkan 1.3 guarantees has no value here and is always enabled: dynamic rendering, synchronization2, timeline semaphores, the Vulkan memory model,
/// the control of the subgroup size, the zero initialization of workgroup memory, integer dot products, demote and terminate in fragment shaders.
/// </remarks>
[Flags]
public enum GraphicsFeatures : ulong
{
    /// <summary>No optional feature.</summary>
    None = 0,

    /// <summary>Geometry shaders.</summary>
    GeometryShader = 1UL << 0,

    /// <summary>Several viewports and scissors at the same time. Without it, only the index 0 can be set.</summary>
    MultipleViewports = 1UL << 1,

    /// <summary>A different <see cref="BlendAttachmentDescription"/> for each color target of a pipeline.</summary>
    IndependentBlend = 1UL << 2,

    /// <summary>Fragment shaders that run once per sample.</summary>
    SampleRateShading = 1UL << 3,

    /// <summary><see cref="PolygonFillMode.Wireframe"/>.</summary>
    FillModeNonSolid = 1UL << 4,

    /// <summary>Depth clamping, needed when <see cref="RasterizerStateDescription.DepthClipEnabled"/> is <c>false</c>.</summary>
    DepthClamp = 1UL << 5,

    /// <summary>A clamp of the depth bias.</summary>
    DepthBiasClamp = 1UL << 6,

    /// <summary><see cref="SamplerFilter.Anisotropic"/>.</summary>
    SamplerAnisotropy = 1UL << 7,

    /// <summary>All the BC compressed formats.</summary>
    TextureCompressionBC = 1UL << 8,

    /// <summary>All the ETC2 compressed formats.</summary>
    TextureCompressionETC2 = 1UL << 9,

    /// <summary>Views of several cubemaps.</summary>
    ImageCubeArray = 1UL << 10,

    /// <summary>Indirect draws with a draw count above 1.</summary>
    MultiDrawIndirect = 1UL << 11,

    /// <summary>Indirect draws with a first instance other than 0.</summary>
    DrawIndirectFirstInstance = 1UL << 12,

    /// <summary>Index values above 2^24 - 1.</summary>
    FullDrawIndexUInt32 = 1UL << 13,

    /// <summary>Storage writes and atomics in the vertex and geometry shaders.</summary>
    VertexPipelineStoresAndAtomics = 1UL << 14,

    /// <summary>Storage writes and atomics in fragment shaders.</summary>
    FragmentStoresAndAtomics = 1UL << 15,

    /// <summary>The extended set of formats for storage images.</summary>
    StorageImageExtendedFormats = 1UL << 16,

    /// <summary>Reads of storage images whose format is not declared in the shader.</summary>
    StorageImageReadWithoutFormat = 1UL << 17,

    /// <summary>Writes to storage images whose format is not declared in the shader.</summary>
    StorageImageWriteWithoutFormat = 1UL << 18,

    /// <summary>Clip and cull distances in shaders.</summary>
    ShaderClipCullDistance = 1UL << 19,

    /// <summary>64-bit floating point numbers in shaders.</summary>
    ShaderFloat64 = 1UL << 20,

    /// <summary>64-bit integers in shaders.</summary>
    ShaderInt64 = 1UL << 21,

    /// <summary>16-bit integers in shaders.</summary>
    ShaderInt16 = 1UL << 22,

    /// <summary>16-bit floating point numbers in shaders.</summary>
    ShaderFloat16 = 1UL << 23,

    /// <summary>8-bit integers in shaders.</summary>
    ShaderInt8 = 1UL << 24,

    /// <summary>16-bit values in uniform and storage buffers.</summary>
    Storage16Bit = 1UL << 25,

    /// <summary>8-bit values in uniform and storage buffers.</summary>
    Storage8Bit = 1UL << 26,

    /// <summary>Buffers laid out in shaders with the scalar alignment.</summary>
    ScalarBlockLayout = 1UL << 27,

    /// <summary>The base vertex, base instance and draw index in vertex shaders.</summary>
    ShaderDrawParameters = 1UL << 28,

    /// <summary>The rotate operations of subgroups in shaders (<c>VK_KHR_shader_subgroup_rotate</c>).</summary>
    ShaderSubgroupRotate = 1UL << 29,

    /// <summary>Explicit layouts of the workgroup memory of compute shaders (<c>VK_KHR_workgroup_memory_explicit_layout</c>).</summary>
    WorkgroupMemoryExplicitLayout = 1UL << 30,

    /// <summary>
    /// The swapchains of the window system (<c>VK_KHR_swapchain</c>), created with <see cref="GraphicsDevice.CreateSwapchain"/>. A device without
    /// it can still render, and present through another implementation of a swapchain.
    /// </summary>
    Presentation = 1UL << 31,

    /// <summary>
    /// Out of bounds accesses to buffers in shaders have a defined result. It has a cost: it is not part of <see cref="Default"/>.
    /// </summary>
    RobustBufferAccess = 1UL << 32,

    /// <summary>
    /// Out of bounds accesses to images in shaders have a defined result. It has a cost: it is not part of <see cref="Default"/>.
    /// </summary>
    RobustImageAccess = 1UL << 33,

    /// <summary>Import and export of the memory of textures as opaque file descriptors (<c>VK_KHR_external_memory_fd</c>).</summary>
    ExternalMemoryFd = 1UL << 34,

    /// <summary>Import and export of the memory of textures as Linux dma-bufs (<c>VK_EXT_external_memory_dma_buf</c>).</summary>
    ExternalMemoryDmaBuf = 1UL << 35,

    /// <summary>Import and export of the memory of textures as opaque Windows handles or Direct3D 11 NT handles (<c>VK_KHR_external_memory_win32</c>).</summary>
    ExternalMemoryWin32 = 1UL << 36,

    /// <summary>Textures whose memory has the layout of a DRM format modifier (<c>VK_EXT_image_drm_format_modifier</c>).</summary>
    DrmFormatModifier = 1UL << 37,

    /// <summary>Import and export of semaphores as opaque file descriptors and sync files (<c>VK_KHR_external_semaphore_fd</c>).</summary>
    ExternalSemaphoreFd = 1UL << 38,

    /// <summary>Import and export of semaphores as opaque Windows handles or Direct3D 11/12 fence handles (<c>VK_KHR_external_semaphore_win32</c>).</summary>
    ExternalSemaphoreWin32 = 1UL << 39,

    /// <summary><see cref="ExternalTextureOwner.Foreign"/>: textures shared with something else than Vulkan (<c>VK_EXT_queue_family_foreign</c>).</summary>
    ForeignQueueFamily = 1UL << 40,

    /// <summary><see cref="VertexLayoutDescription.InstanceStepRate"/> above 1 (<c>VK_KHR_vertex_attribute_divisor</c>).</summary>
    VertexAttributeDivisor = 1UL << 41,

    /// <summary>Blending with a second color of the fragment shader: <see cref="BlendFactor.Source1Color"/> and the three other factors like it.</summary>
    DualSourceBlend = 1UL << 42,

    /// <summary>
    /// Arrays of textures or of samplers in a shader (<see cref="ResourceLayoutElementDescription.Count"/>), with an index that is not a constant but is the same for all the vertices, fragments
    /// or groups of a draw or of a dispatch. Without it, the index is a constant of the shader.
    /// </summary>
    SampledImageArrayDynamicIndexing = 1UL << 43,

    /// <summary>
    /// Arrays of textures in a shader (<see cref="ResourceLayoutElementDescription.Count"/>), with another index for each vertex or fragment of a draw: <c>nonuniformEXT</c> in GLSL,
    /// <c>NonUniformResourceIndex</c> in HLSL.
    /// </summary>
    SampledImageArrayNonUniformIndexing = 1UL << 44,

    /// <summary>
    /// Arrays of textures or of samplers with places that have no resource, as long as no shader uses them: see <see cref="ResourceSetDescription.BoundResources"/>.
    /// </summary>
    PartiallyBoundArrays = 1UL << 45,

    /// <summary>Arrays of textures or of samplers whose size is not in the shader: <c>uniform texture2D Textures[]</c> in GLSL.</summary>
    RuntimeSizedArrays = 1UL << 46,

    /// <summary>Keyed mutex synchronization for imported Direct3D 11 textures (<c>VK_KHR_win32_keyed_mutex</c>).</summary>
    Win32KeyedMutex = 1UL << 47,

    /// <summary>Share IOSurface textures and MTLSharedEvent timeline semaphores on macOS (<c>VK_EXT_metal_objects</c>).</summary>
    MetalObjects = 1UL << 48,

    /// <summary>
    /// The features enabled by default when the adapter supports them: all the ones that cost nothing when they are not used, that is, all but
    /// <see cref="RobustBufferAccess"/> and <see cref="RobustImageAccess"/>.
    /// </summary>
    Default = ((1UL << 49) - 1) & ~(RobustBufferAccess | RobustImageAccess)
}
