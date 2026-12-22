// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Numerics;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

// The creation of the resources
public sealed unsafe partial class GraphicsDevice
{
    /// <summary>
    /// Creates a command buffer.
    /// </summary>
    /// <returns>A new command buffer, to be disposed by the caller.</returns>
    public CommandBuffer CreateCommandBuffer() => OnCreated(new CommandBuffer(this));

    /// <summary>
    /// Creates a pipeline for the draws.
    /// </summary>
    /// <param name="description">The description of the pipeline.</param>
    /// <returns>A new pipeline, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The description is not valid or needs a feature that is not enabled, a shader or a layout belongs to another device, or the driver failed.</exception>
    /// <exception cref="ObjectDisposedException">A shader or a layout is disposed.</exception>
    public Pipeline CreateGraphicsPipeline(in GraphicsPipelineDescription description)
    {
        ThrowIfDisposed();
        if (!description.RasterizerState.DepthClipEnabled && (Features & GraphicsFeatures.DepthClamp) == 0)
        {
            throw new GraphicsException(
                "RasterizerState.DepthClipEnabled must be true when GraphicsFeatures.DepthClamp is not enabled.");
        }
        if (description.RasterizerState.FillMode == PolygonFillMode.Wireframe && (Features & GraphicsFeatures.FillModeNonSolid) == 0)
        {
            throw new GraphicsException(
                "PolygonFillMode.Wireframe requires GraphicsFeatures.FillModeNonSolid.");
        }
        if (description.RasterizerState.DepthBiasClamp != 0 && (Features & GraphicsFeatures.DepthBiasClamp) == 0)
        {
            throw new GraphicsException(
                "RasterizerState.DepthBiasClamp requires GraphicsFeatures.DepthBiasClamp.");
        }
        // Without color targets, the pipeline has no blend attachment, whatever the description has
        if (description.Outputs.ColorAttachments.Length != 0 && description.BlendState.AttachmentStates.Length != description.Outputs.ColorAttachments.Length)
        {
            throw new GraphicsException(
                $"BlendState.AttachmentStates must have one element for each color target: it has {description.BlendState.AttachmentStates.Length} of them for {description.Outputs.ColorAttachments.Length} color targets.");
        }
        if ((Features & GraphicsFeatures.IndependentBlend) == 0)
        {
            if (description.BlendState.AttachmentStates.Length > 0)
            {
                BlendAttachmentDescription attachmentState = description.BlendState.AttachmentStates[0];
                for (int i = 1; i < description.BlendState.AttachmentStates.Length; i++)
                {
                    if (!attachmentState.Equals(description.BlendState.AttachmentStates[i]))
                    {
                        throw new GraphicsException(
                            "All members of BlendState.AttachmentStates must be equal when GraphicsFeatures.IndependentBlend is not enabled.");
                    }
                }
            }
        }
        foreach (var shader in description.ShaderSet.Shaders) ThrowIfCannotUse(shader);
        foreach (var layout in description.ResourceLayouts) ThrowIfCannotUse(layout);
        foreach (VertexLayoutDescription layoutDesc in description.ShaderSet.VertexLayouts)
        {
            if (layoutDesc.InstanceStepRate > 1)
            {
                if ((Features & GraphicsFeatures.VertexAttributeDivisor) == 0)
                {
                    throw new GraphicsException($"{nameof(VertexLayoutDescription.InstanceStepRate)} above 1 requires {nameof(GraphicsFeatures)}.{nameof(GraphicsFeatures.VertexAttributeDivisor)}.");
                }
                if (layoutDesc.InstanceStepRate > Adapter.MaxVertexAttributeDivisor)
                {
                    throw new GraphicsException($"{nameof(VertexLayoutDescription.InstanceStepRate)} ({layoutDesc.InstanceStepRate}) is above the maximum of the adapter ({Adapter.MaxVertexAttributeDivisor}).");
                }
            }

            var hasExplicitOffset = false;
            var end = 0u;
            foreach (ref readonly var element in layoutDesc.Elements.AsSpan())
            {
                if (hasExplicitOffset && element.Offset == 0) throw new GraphicsException("If a vertex element has an explicit offset, all the next ones must have one.");
                if (element.Offset != 0 && element.Offset < end) throw new GraphicsException($"The vertex element \"{element.Name}\" has an explicit offset that overlaps the previous element.");
                hasExplicitOffset |= element.Offset != 0;
                VertexLayoutDescription.GetOffset(element, ref end);
            }
            if (end > layoutDesc.Stride) throw new GraphicsException($"The stride of a vertex layout ({layoutDesc.Stride}) is less than the size of its vertex ({end}).");
        }

        return OnCreated(new Pipeline(this, description));
    }

    /// <summary>
    /// Creates a pipeline for the dispatches.
    /// </summary>
    /// <param name="description">The description of the pipeline.</param>
    /// <returns>A new pipeline, to be disposed by the caller.</returns>
    /// <exception cref="ArgumentException">
    /// The requested size of the subgroups is not a power of two between <see cref="GraphicsAdapter.MinSubgroupSize"/> and <see cref="GraphicsAdapter.MaxSubgroupSize"/>.
    /// </exception>
    /// <exception cref="GraphicsException">The shader or a layout belongs to another device, the adapter cannot choose the size of the subgroups, or the driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The shader or a layout is disposed.</exception>
    public Pipeline CreateComputePipeline(in ComputePipelineDescription description)
    {
        ThrowIfDisposed();
        ThrowIfCannotUse(description.ComputeShader);
        foreach (var layout in description.ResourceLayouts) ThrowIfCannotUse(layout);
        if (description.RequestedSubgroupSize is not 0 and var subgroupSize)
        {
            if (!uint.IsPow2(subgroupSize) || subgroupSize < Adapter.MinSubgroupSize || subgroupSize > Adapter.MaxSubgroupSize)
            {
                throw new ArgumentException($"Invalid subgroup size {subgroupSize}. The subgroup size must be a power of 2 between {Adapter.MinSubgroupSize} and {Adapter.MaxSubgroupSize}.", nameof(description));
            }
            if (!Adapter.SupportsComputeSubgroupSize) throw new GraphicsException("The adapter cannot choose the subgroup size of a compute shader.");
        }

        return OnCreated(new Pipeline(this, description));
    }

    /// <summary>
    /// Creates a framebuffer.
    /// </summary>
    /// <param name="description">The description of the framebuffer.</param>
    /// <returns>A new framebuffer, to be disposed by the caller.</returns>
    /// <exception cref="ArgumentException">The description has no target.</exception>
    /// <exception cref="GraphicsException">
    /// A texture is not a target or belongs to another device, a target is smaller than the first one or has another count of samples, or the driver failed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">A texture is disposed.</exception>
    public Framebuffer CreateFramebuffer(in FramebufferDescription description)
    {
        ThrowIfDisposed();
        if (description.DepthTarget is null && (description.ColorTargets is null || description.ColorTargets.Length == 0))
        {
            throw new ArgumentException("A framebuffer must have at least one color or depth target.", nameof(description));
        }
        if (description.DepthTarget is { } depthTarget) ThrowIfCannotUse(depthTarget.Target);
        if (description.DepthTarget is { } depth && (depth.Target.Usage & TextureUsage.DepthStencil) == 0)
        {
            throw new GraphicsException($"The depth target of a framebuffer must have {nameof(TextureUsage)}.{nameof(TextureUsage.DepthStencil)}.");
        }
        foreach (var color in description.ColorTargets ?? [])
        {
            ThrowIfCannotUse(color.Target);
            if ((color.Target.Usage & TextureUsage.RenderTarget) == 0)
            {
                throw new GraphicsException($"A color target of a framebuffer must have {nameof(TextureUsage)}.{nameof(TextureUsage.RenderTarget)}.");
            }
        }

        return OnCreated(new Framebuffer(this, description));
    }

    /// <summary>
    /// Creates a texture. A target is cleared to zero, the content of the other ones is undefined.
    /// </summary>
    /// <param name="description">The description of the texture.</param>
    /// <returns>A new texture, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The description is not valid, or the driver failed.</exception>
    public Texture CreateTexture(in TextureDescription description)
    {
        ThrowIfInvalid(description);
        return OnCreated(new Texture(this, description));
    }

    /// <summary>
    /// Checks what all the textures must respect, the external ones included.
    /// </summary>
    internal void ThrowIfInvalid(in TextureDescription description)
    {
        ThrowIfDisposed();
        if (description.Width == 0 || description.Height == 0 || description.Depth == 0 || description.MipLevels == 0 || description.ArrayLayers == 0)
        {
            throw new GraphicsException("The size, the mip levels and the array layers of a texture cannot be 0.");
        }
        if (GetUsageError(description.Format, description.Kind, description.Usage) is { } error) throw new GraphicsException(error);

        var isCubemap = (description.Usage & TextureUsage.Cubemap) != 0;
        var isStaging = (description.Usage & TextureUsage.Staging) != 0;
        var isShapeValid = description.Kind switch
        {
            TextureKind.Texture1D => description.Height == 1 && description.Depth == 1,
            TextureKind.Texture2D => description.Depth == 1 && (!isCubemap || description.Width == description.Height),
            _ => description.ArrayLayers == 1
        };
        if (!isShapeValid) throw new GraphicsException("A 1D texture has only a width, a 2D one has no depth, a 3D one has a single array layer, and the faces of a cubemap are squares.");

        ref readonly var limits = ref Adapter.Limits;
        var maxSize = description.Kind switch
        {
            TextureKind.Texture1D => limits.maxImageDimension1D,
            TextureKind.Texture2D => isCubemap ? limits.maxImageDimensionCube : limits.maxImageDimension2D,
            _ => limits.maxImageDimension3D
        };
        var size = Math.Max(description.Width, Math.Max(description.Height, description.Depth));
        if (!isStaging && size > maxSize) throw new GraphicsException($"The size of this texture cannot be above {maxSize}.");
        var maxMipLevels = 32 - BitOperations.LeadingZeroCount(size);
        if (description.MipLevels > maxMipLevels) throw new GraphicsException($"A texture of this size cannot have more than {maxMipLevels} mip levels.");
        if (description.SampleCount != TextureSampleCount.Count1
            && (description.Kind != TextureKind.Texture2D || description.MipLevels != 1 || (description.Usage & (TextureUsage.Cubemap | TextureUsage.Storage | TextureUsage.Staging)) != 0))
        {
            throw new GraphicsException("A texture with several samples must be a 2D one with a single mip level, and cannot be a cubemap, a storage texture or a staging one.");
        }
        if ((description.Usage & (TextureUsage.RenderTarget | TextureUsage.DepthStencil)) != 0 && (description.Width > limits.maxFramebufferWidth || description.Height > limits.maxFramebufferHeight))
        {
            throw new GraphicsException($"A target cannot be larger than {limits.maxFramebufferWidth}x{limits.maxFramebufferHeight}.");
        }
        var layers = (ulong)description.ArrayLayers * (isCubemap ? 6u : 1u);
        if (!isStaging && layers > limits.maxImageArrayLayers) throw new GraphicsException($"A texture cannot have more than {limits.maxImageArrayLayers} array layers.");
    }

    // Gets why a texture cannot have this format, kind and usage together, whatever its size is. Null when it can, if the adapter supports it.
    private static string? GetUsageError(PixelFormat format, TextureKind kind, TextureUsage usage)
    {
        const TextureUsage Targets = TextureUsage.RenderTarget | TextureUsage.DepthStencil;
        const TextureUsage NotDepth = TextureUsage.RenderTarget | TextureUsage.Storage | TextureUsage.GenerateMipmaps;
        var isDepth = (usage & TextureUsage.DepthStencil) != 0;
        if ((usage & TextureUsage.Staging) != 0 && usage != TextureUsage.Staging) return $"{nameof(TextureUsage)}.{nameof(TextureUsage.Staging)} cannot be combined with any other usage.";
        if (FormatHelpers.IsStencilFormat(format) && !isDepth) return $"The format {format} requires {nameof(TextureUsage)}.{nameof(TextureUsage.DepthStencil)}.";
        if (isDepth && !FormatHelpers.IsDepthStencilFormat(format)) return $"The format {format} cannot be used with {nameof(TextureUsage)}.{nameof(TextureUsage.DepthStencil)}.";
        if (isDepth && (usage & NotDepth) != 0) return $"{nameof(TextureUsage)}.{nameof(TextureUsage.DepthStencil)} cannot be combined with {nameof(TextureUsage)}.{usage & NotDepth}.";
        if ((usage & Targets) != 0 && kind != TextureKind.Texture2D) return "Only a 2D texture can be a target: the shaders can write to the other ones with TextureUsage.Storage.";
        if ((usage & TextureUsage.Cubemap) != 0 && kind != TextureKind.Texture2D) return "A cubemap must be a 2D texture.";
        return null;
    }

    /// <summary>
    /// Creates a texture whose memory can be exported: see <see cref="Texture.ExportMemory"/>.
    /// </summary>
    /// <param name="description">The description of the texture: a 2D one. A dma-buf has a single mip level, array layer and sample.</param>
    /// <param name="export">How the memory can be exported.</param>
    /// <returns>A new external texture, to be disposed by the caller. It must be acquired before it is used: see <see cref="Texture.IsExternal"/>.</returns>
    /// <exception cref="GraphicsException">The device does not support this kind of texture, a feature is not enabled, the description is not valid, or the driver failed.</exception>
    public Texture CreateExportableTexture(in TextureDescription description, in TextureExportDescription export) => OnCreated(new Texture(this, description, export));

    /// <summary>
    /// Creates a texture with the memory of a texture created elsewhere.
    /// </summary>
    /// <param name="description">The description of the texture, the same as the one of the texture that was exported.</param>
    /// <param name="import">The memory. The handle still belongs to the caller, who can close it after this call.</param>
    /// <returns>A new external texture, to be disposed by the caller. It must be acquired before it is used: see <see cref="Texture.IsExternal"/>.</returns>
    /// <exception cref="GraphicsException">
    /// The device does not support this kind of texture, a feature is not enabled, the memory does not match the description, or the driver failed.
    /// </exception>
    public Texture ImportTexture(in TextureDescription description, in TextureImportDescription import) => OnCreated(new Texture(this, description, import));

    /// <summary>
    /// Creates a texture for a native image that was created by other code with the same <c>VkDevice</c>.
    /// </summary>
    /// <param name="description">The description of the image. Its usage must not say more than the usage of the image.</param>
    /// <param name="vkImage">The native <c>VkImage</c>. It still belongs to the caller, who destroys it after the texture is disposed and the GPU has completed the submissions that use it.</param>
    /// <returns>A new external texture, to be disposed by the caller. It must be acquired before it is used: see <see cref="Texture.IsExternal"/>.</returns>
    /// <exception cref="ArgumentException">The image is null.</exception>
    /// <exception cref="GraphicsException">The description is not valid.</exception>
    public Texture WrapTexture(in TextureDescription description, nint vkImage)
    {
        if (vkImage == 0) throw new ArgumentException("The image is null.", nameof(vkImage));
        return OnCreated(new Texture(this, description, vkImage));
    }

    /// <summary>
    /// Creates a semaphore, to order the submissions of this device with the outside.
    /// </summary>
    /// <param name="description">The description of the semaphore.</param>
    /// <returns>A new semaphore, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The device cannot export this kind of semaphore, a feature is not enabled, or the driver failed.</exception>
    public GraphicsSemaphore CreateSemaphore(in SemaphoreDescription description) => OnCreated(new GraphicsSemaphore(this, description));

    /// <summary>
    /// Creates a view of a whole texture.
    /// </summary>
    /// <param name="target">The texture.</param>
    /// <returns>A new view, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The texture is not visible by the shaders or belongs to another device, or the driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The texture is disposed.</exception>
    public TextureView CreateTextureView(Texture target) => CreateTextureView(new TextureViewDescription(target));

    /// <summary>
    /// Creates a view of a part of a texture, possibly with another format.
    /// </summary>
    /// <param name="description">The description of the view.</param>
    /// <returns>A new view, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The description is not valid, the texture belongs to another device, or the driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The texture is disposed.</exception>
    public TextureView CreateTextureView(in TextureViewDescription description)
    {
        ThrowIfCannotUse(description.Target);
        return OnCreated(new TextureView(this, description));
    }

    /// <summary>
    /// Checks a view, the one of a whole texture included.
    /// </summary>
    internal void ThrowIfInvalid(in TextureViewDescription description)
    {
        var target = description.Target;
        if (description.MipLevels == 0 || description.ArrayLayers == 0
            || (ulong)description.BaseMipLevel + description.MipLevels > target.MipLevels
            || (ulong)description.BaseArrayLayer + description.ArrayLayers > target.ArrayLayers)
        {
            throw new GraphicsException("The mip levels and the array layers of a view must be in its texture.");
        }
        if ((target.Usage & (TextureUsage.Sampled | TextureUsage.Storage)) == 0)
        {
            throw new GraphicsException($"The texture of a view must have {nameof(TextureUsage)}.{nameof(TextureUsage.Sampled)} or {nameof(TextureUsage)}.{nameof(TextureUsage.Storage)}.");
        }
        if ((target.Usage & TextureUsage.Cubemap) != 0 && description.ArrayLayers > 1 && (Features & GraphicsFeatures.ImageCubeArray) == 0)
        {
            throw new GraphicsException($"A view of several cubemaps requires {nameof(GraphicsFeatures)}.{nameof(GraphicsFeatures.ImageCubeArray)}.");
        }
        if (description.Format is not { } format || format == target.Format) return;

        if ((target.Usage & TextureUsage.DepthStencil) != 0) throw new GraphicsException("The view of a depth texture must have the format of the texture.");
        if (!FormatHelpers.IsFormatViewCompatible(format, target.Format))
        {
            throw new GraphicsException($"The format {format} of a view is not compatible with the format {target.Format} of the texture: it must have the same size and count of components, or be its sRGB counterpart.");
        }
        if ((target.Usage & TextureUsage.MutableFormat) == 0)
        {
            throw new GraphicsException($"A view with another format than its texture requires a texture with {nameof(TextureUsage)}.{nameof(TextureUsage.MutableFormat)}.");
        }
    }

    /// <summary>
    /// Creates a buffer. Its content is undefined.
    /// </summary>
    /// <param name="description">The description of the buffer.</param>
    /// <returns>A new buffer, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The description is not valid, or the driver failed.</exception>
    public DeviceBuffer CreateBuffer(in BufferDescription description)
    {
        ThrowIfDisposed();
        BufferUsage usage = description.Usage;
        if ((usage & BufferUsage.StructuredBufferReadWrite) != 0 && (usage & BufferUsage.Dynamic) != 0)
        {
            throw new GraphicsException(
                $"{nameof(BufferUsage)}.{nameof(BufferUsage.StructuredBufferReadWrite)} cannot be combined with {nameof(BufferUsage)}.{nameof(BufferUsage.Dynamic)}.");
        }
        if ((usage & BufferUsage.Staging) != 0 && usage != BufferUsage.Staging)
        {
            throw new GraphicsException("Buffers with Staging Usage must not specify any other Usage flags.");
        }
        if ((usage & BufferUsage.UniformBuffer) != 0 && (description.SizeInBytes % 16) != 0)
        {
            throw new GraphicsException($"Uniform buffer size must be a multiple of 16 bytes.");
        }

        return OnCreated(new DeviceBuffer(this, description));
    }

    /// <summary>
    /// Creates a sampler.
    /// </summary>
    /// <param name="description">The description of the sampler.</param>
    /// <returns>A new sampler, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The description needs a feature that is not enabled, or the driver failed.</exception>
    public Sampler CreateSampler(in SamplerDescription description)
    {
        ThrowIfDisposed();
        if ((Features & GraphicsFeatures.SamplerAnisotropy) == 0 && description.Filter == SamplerFilter.Anisotropic)
        {
            throw new GraphicsException(
                "SamplerFilter.Anisotropic requires GraphicsFeatures.SamplerAnisotropy.");
        }

        return OnCreated(new Sampler(this, description));
    }

    /// <summary>
    /// Creates a shader.
    /// </summary>
    /// <param name="description">The description of the shader.</param>
    /// <returns>A new shader, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The stage needs a feature that is not enabled, or the driver failed.</exception>
    public Shader CreateShader(in ShaderDescription description)
    {
        ThrowIfDisposed();
        if ((Features & GraphicsFeatures.GeometryShader) == 0 && description.Stage == ShaderStages.Geometry)
        {
            throw new GraphicsException("Geometry shaders require GraphicsFeatures.GeometryShader.");
        }

        return OnCreated(new Shader(this, description));
    }

    /// <summary>
    /// Creates the layout of some resource sets.
    /// </summary>
    /// <param name="description">The description of the layout.</param>
    /// <returns>A new layout, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">An element has no stage that is enabled, an element that is not a buffer has <see cref="ResourceLayoutElementOptions.DynamicBinding"/>, or the driver failed.</exception>
    public ResourceLayout CreateResourceLayout(in ResourceLayoutDescription description)
    {
        ThrowIfDisposed();
        foreach (var element in description.Elements)
        {
            if (VkFormats.VdToVkPipelineStages(element.Stages, Features) == 0)
            {
                throw new GraphicsException($"The element \"{element.Name}\" must be visible by a shader stage that is enabled on the device: it has {nameof(ShaderStages)}.{element.Stages}.");
            }
            if ((element.Options & ResourceLayoutElementOptions.DynamicBinding) != 0 && !ValidationHelpers.IsBuffer(element.Kind))
            {
                throw new GraphicsException($"The element \"{element.Name}\" is a {element.Kind}: only the buffers can have {nameof(ResourceLayoutElementOptions)}.{nameof(ResourceLayoutElementOptions.DynamicBinding)}.");
            }
        }
        return OnCreated(new ResourceLayout(this, description));
    }

    /// <summary>
    /// Creates a resource set.
    /// </summary>
    /// <param name="description">The description of the set.</param>
    /// <returns>A new set, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The resources do not match the layout or belong to another device, a range is not in its buffer or is too large, or the driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The layout or a resource is disposed.</exception>
    public ResourceSet CreateResourceSet(in ResourceSetDescription description)
    {
        ThrowIfCannotUse(description.Layout);
        ValidationHelpers.ValidateResources(this, description.Layout, description.BoundResources, 0);
        return OnCreated(new ResourceSet(this, description));
    }

    /// <summary>
    /// Creates a pool of timestamp queries.
    /// </summary>
    /// <param name="queryCount">The count of queries.</param>
    /// <returns>A new pool, to be disposed by the caller.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The count is zero.</exception>
    /// <exception cref="GraphicsException">The adapter has no timestamp, or the driver failed.</exception>
    public TimestampQueryPool CreateTimestampQueryPool(uint queryCount)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfZero(queryCount);
        if (!Adapter.SupportsTimestamps) throw new GraphicsException("The adapter does not support the timestamps.");
        return OnCreated(new TimestampQueryPool(this, queryCount));
    }

    /// <summary>
    /// Creates a swapchain for a window.
    /// </summary>
    /// <param name="description">The description of the swapchain.</param>
    /// <returns>A new swapchain, to be disposed by the caller, before the window is destroyed.</returns>
    /// <exception cref="GraphicsException"><see cref="GraphicsFeatures.Presentation"/> is not enabled, the device cannot present to the surface, or the driver failed.</exception>
    public SurfaceSwapchain CreateSwapchain(in SwapchainDescription description)
    {
        ThrowIfDisposed();
        if ((Features & GraphicsFeatures.Presentation) == 0) throw new GraphicsException($"{nameof(CreateSwapchain)} requires {nameof(GraphicsFeatures)}.{nameof(GraphicsFeatures.Presentation)}.");
        return OnCreated(new SurfaceSwapchain(this, description));
    }

    private T OnCreated<T>(T resource) where T : GraphicsObject
    {
        try
        {
            _onResourceCreated?.Invoke(resource);
            return resource;
        }
        catch
        {
            // The caller will never have it
            resource.Dispose();
            throw;
        }
    }
}
