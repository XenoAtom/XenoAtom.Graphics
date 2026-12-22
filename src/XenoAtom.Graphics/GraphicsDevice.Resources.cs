// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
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
    /// <exception cref="GraphicsException">The description is not valid or needs a feature that is not enabled, or the driver failed.</exception>
    public Pipeline CreateGraphicsPipeline(in GraphicsPipelineDescription description)
    {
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
        foreach (VertexLayoutDescription layoutDesc in description.ShaderSet.VertexLayouts)
        {
            bool hasExplicitLayout = false;
            uint minOffset = 0;
            foreach (VertexElementDescription elementDesc in layoutDesc.Elements)
            {
                if (hasExplicitLayout && elementDesc.Offset == 0)
                {
                    throw new GraphicsException(
                        $"If any vertex element has an explicit offset, then all elements must have an explicit offset.");
                }

                if (elementDesc.Offset != 0 && elementDesc.Offset < minOffset)
                {
                    throw new GraphicsException(
                        $"Vertex element \"{elementDesc.Name}\" has an explicit offset which overlaps with the previous element.");
                }

                minOffset = elementDesc.Offset + FormatSizeHelpers.GetSizeInBytes(elementDesc.Format);
                hasExplicitLayout |= elementDesc.Offset != 0;
            }

            if (minOffset > layoutDesc.Stride)
            {
                throw new GraphicsException(
                    $"The vertex layout's stride ({layoutDesc.Stride}) is less than the full size of the vertex ({minOffset})");
            }
        }

        return OnCreated(new Pipeline(this, description));
    }

    /// <summary>
    /// Creates a pipeline for the dispatches.
    /// </summary>
    /// <param name="description">The description of the pipeline.</param>
    /// <returns>A new pipeline, to be disposed by the caller.</returns>
    /// <exception cref="ArgumentException">The requested size of the subgroups is not a power of two.</exception>
    /// <exception cref="GraphicsException">The driver failed.</exception>
    public Pipeline CreateComputePipeline(in ComputePipelineDescription description)
    {
        if (description.RequestedSubgroupSize != 0 && !uint.IsPow2(description.RequestedSubgroupSize))
        {
            throw new ArgumentException($"Invalid subgroup size {description.RequestedSubgroupSize}. The subgroup size must be a power of 2.", nameof(description));
        }

        return OnCreated(new Pipeline(this, description));
    }

    /// <summary>
    /// Creates a framebuffer.
    /// </summary>
    /// <param name="description">The description of the framebuffer.</param>
    /// <returns>A new framebuffer, to be disposed by the caller.</returns>
    /// <exception cref="ArgumentException">The description has no target.</exception>
    /// <exception cref="GraphicsException">A texture is not a target, or the driver failed.</exception>
    public Framebuffer CreateFramebuffer(in FramebufferDescription description)
    {
        if (description.DepthTarget is { } depth && (depth.Target.Usage & TextureUsage.DepthStencil) == 0)
        {
            throw new GraphicsException($"The depth target of a framebuffer must have {nameof(TextureUsage)}.{nameof(TextureUsage.DepthStencil)}.");
        }
        foreach (var color in description.ColorTargets ?? [])
        {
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
        if (description.Width == 0 || description.Height == 0 || description.Depth == 0)
        {
            throw new GraphicsException("Width, Height, and Depth must be non-zero.");
        }
        if ((description.Format == PixelFormat.D24_UNorm_S8_UInt || description.Format == PixelFormat.D32_Float_S8_UInt)
            && (description.Usage & TextureUsage.DepthStencil) == 0)
        {
            throw new GraphicsException("The givel PixelFormat can only be used in a Texture with DepthStencil usage.");
        }
        if ((description.Kind == TextureKind.Texture1D || description.Kind == TextureKind.Texture3D)
            && description.SampleCount != TextureSampleCount.Count1)
        {
            throw new GraphicsException(
                $"1D and 3D Textures must use {nameof(TextureSampleCount)}.{nameof(TextureSampleCount.Count1)}.");
        }
        if ((description.Usage & TextureUsage.Staging) != 0 && description.Usage != TextureUsage.Staging)
        {
            throw new GraphicsException($"{nameof(TextureUsage)}.{nameof(TextureUsage.Staging)} cannot be combined with any other flags.");
        }
        if ((description.Usage & TextureUsage.DepthStencil) != 0 && (description.Usage & TextureUsage.GenerateMipmaps) != 0)
        {
            throw new GraphicsException(
                $"{nameof(TextureUsage)}.{nameof(TextureUsage.DepthStencil)} and {nameof(TextureUsage)}.{nameof(TextureUsage.GenerateMipmaps)} cannot be combined.");
        }

        return OnCreated(new Texture(this, description));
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
    public Texture WrapTexture(in TextureDescription description, nint vkImage) => OnCreated(new Texture(this, description, vkImage));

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
    /// <exception cref="GraphicsException">The texture is not visible by the shaders, or the driver failed.</exception>
    public TextureView CreateTextureView(Texture target) => CreateTextureView(new TextureViewDescription(target));

    /// <summary>
    /// Creates a view of a part of a texture, possibly with another format.
    /// </summary>
    /// <param name="description">The description of the view.</param>
    /// <returns>A new view, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The description is not valid, or the driver failed.</exception>
    public TextureView CreateTextureView(in TextureViewDescription description)
    {
        if (description.MipLevels == 0 || description.ArrayLayers == 0
            || (description.BaseMipLevel + description.MipLevels) > description.Target.MipLevels
            || (description.BaseArrayLayer + description.ArrayLayers) > description.Target.ArrayLayers)
        {
            throw new GraphicsException(
                "TextureView mip level and array layer range must be contained in the target Texture.");
        }
        if ((description.Target.Usage & TextureUsage.Sampled) == 0
            && (description.Target.Usage & TextureUsage.Storage) == 0)
        {
            throw new GraphicsException(
                "To create a TextureView, the target texture must have either Sampled or Storage usage flags.");
        }
        if (description.Format != null && description.Format != description.Target.Format)
        {
            if (!FormatHelpers.IsFormatViewCompatible(description.Format.Value, description.Target.Format))
            {
                throw new GraphicsException(
                    $"Cannot create a TextureView with format {description.Format.Value} targeting a Texture with format " +
                    $"{description.Target.Format}. A TextureView's format must have the same size and number of " +
                    $"components as the underlying Texture's format, or the same format.");
            }
        }
        if (description.Format != null && description.Format != description.Target.Format && (description.Target.Usage & TextureUsage.MutableFormat) == 0)
        {
            throw new GraphicsException(
                $"A {nameof(TextureView)} with another format than its texture requires a texture with {nameof(TextureUsage)}.{nameof(TextureUsage.MutableFormat)}.");
        }

        return OnCreated(new TextureView(this, description));
    }

    /// <summary>
    /// Creates a buffer. Its content is undefined.
    /// </summary>
    /// <param name="description">The description of the buffer.</param>
    /// <returns>A new buffer, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The description is not valid, or the driver failed.</exception>
    public DeviceBuffer CreateBuffer(in BufferDescription description)
    {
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
        if ((Features & GraphicsFeatures.GeometryShader) == 0 && description.Stage == ShaderStages.Geometry)
        {
            throw new GraphicsException("Geometry shaders require GraphicsFeatures.GeometryShader.");
        }
        if ((Features & GraphicsFeatures.TessellationShader) == 0
            && (description.Stage == ShaderStages.TessellationControl
                || description.Stage == ShaderStages.TessellationEvaluation))
        {
            throw new GraphicsException("Tessellation shaders require GraphicsFeatures.TessellationShader.");
        }

        return OnCreated(new Shader(this, description));
    }

    /// <summary>
    /// Creates the layout of some resource sets.
    /// </summary>
    /// <param name="description">The description of the layout.</param>
    /// <returns>A new layout, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The driver failed.</exception>
    public ResourceLayout CreateResourceLayout(in ResourceLayoutDescription description) => OnCreated(new ResourceLayout(this, description));

    /// <summary>
    /// Creates a resource set.
    /// </summary>
    /// <param name="description">The description of the set.</param>
    /// <returns>A new set, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The resources do not match the layout, or the driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The layout or a resource is disposed.</exception>
    public ResourceSet CreateResourceSet(in ResourceSetDescription description)
    {
        ValidationHelpers.ValidateResources(this, description.Layout, description.BoundResources, 0);
        return OnCreated(new ResourceSet(this, description));
    }

    /// <summary>
    /// Creates a pool of timestamp queries.
    /// </summary>
    /// <param name="queryCount">The count of queries.</param>
    /// <returns>A new pool, to be disposed by the caller.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The count is zero.</exception>
    /// <exception cref="GraphicsException">The driver failed.</exception>
    public TimestampQueryPool CreateTimestampQueryPool(uint queryCount) => OnCreated(new TimestampQueryPool(this, queryCount));

    /// <summary>
    /// Creates a swapchain for a window.
    /// </summary>
    /// <param name="description">The description of the swapchain.</param>
    /// <returns>A new swapchain, to be disposed by the caller, before the window is destroyed.</returns>
    /// <exception cref="GraphicsException"><see cref="GraphicsFeatures.Presentation"/> is not enabled, the device cannot present to the surface, or the driver failed.</exception>
    public SurfaceSwapchain CreateSwapchain(in SwapchainDescription description)
    {
        if ((Features & GraphicsFeatures.Presentation) == 0) throw new GraphicsException($"{nameof(CreateSwapchain)} requires {nameof(GraphicsFeatures)}.{nameof(GraphicsFeatures.Presentation)}.");
        return OnCreated(new SurfaceSwapchain(this, description));
    }

    private T OnCreated<T>(T resource) where T : GraphicsObject
    {
        _onResourceCreated?.Invoke(resource);
        return resource;
    }
}
