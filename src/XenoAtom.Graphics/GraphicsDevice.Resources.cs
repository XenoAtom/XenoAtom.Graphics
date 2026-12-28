// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

// The creation of the resources
public sealed unsafe partial class GraphicsDevice
{
    private const TextureUsage Targets = TextureUsage.RenderTarget | TextureUsage.DepthStencil;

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
    /// <exception cref="ArgumentException">The array of the shaders or of the vertex layouts is null.</exception>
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
        if (description.ShaderSet.VertexLayouts is null || description.ShaderSet.Shaders is null) throw new ArgumentException("The shaders and the vertex layouts cannot be null.", nameof(description));

        if (description.Outputs.DepthAttachment is { } depthAttachment && FormatHelpers.IsPlanarFormat(depthAttachment.Format))
        {
            throw new GraphicsException($"A graphics pipeline depth attachment cannot have the multi-planar format {depthAttachment.Format}.");
        }
        foreach (var colorAttachment in description.Outputs.ColorAttachments)
        {
            if (FormatHelpers.IsPlanarFormat(colorAttachment.Format))
            {
                throw new GraphicsException($"A graphics pipeline color attachment cannot have the multi-planar format {colorAttachment.Format}.");
            }
        }

        // Without color targets, the pipeline has no blend attachment, whatever the description has
        var blendAttachments = description.BlendState.AttachmentStates ?? [];
        if (description.Outputs.ColorAttachments.Length != 0 && blendAttachments.Length != description.Outputs.ColorAttachments.Length)
        {
            throw new GraphicsException(
                $"BlendState.AttachmentStates must have one element for each color target: it has {blendAttachments.Length} of them for {description.Outputs.ColorAttachments.Length} color targets.");
        }
        if ((Features & GraphicsFeatures.IndependentBlend) == 0)
        {
            for (int i = 1; i < blendAttachments.Length; i++)
            {
                if (!blendAttachments[0].Equals(blendAttachments[i]))
                {
                    throw new GraphicsException(
                        "All members of BlendState.AttachmentStates must be equal when GraphicsFeatures.IndependentBlend is not enabled.");
                }
            }
        }

        // The attachments that the pipeline does not have are ignored
        if (description.Outputs.ColorAttachments.Length != 0 && Array.Exists(blendAttachments, attachment => attachment.UsesSecondSource))
        {
            if ((Features & GraphicsFeatures.DualSourceBlend) == 0)
            {
                throw new GraphicsException($"{nameof(BlendFactor)}.{nameof(BlendFactor.Source1Color)} and the other factors of the second color require {nameof(GraphicsFeatures)}.{nameof(GraphicsFeatures.DualSourceBlend)}.");
            }
            if (blendAttachments.Length != 1) throw new GraphicsException($"A pipeline that blends with the second color of the fragment shader must have one color target, not {blendAttachments.Length}.");
        }

        var stages = ShaderStages.None;
        foreach (var shader in description.ShaderSet.Shaders)
        {
            ThrowIfCannotUse(shader);
            if (shader.Stage == ShaderStages.Compute || (stages & shader.Stage) != 0) throw new GraphicsException($"A graphics pipeline cannot have a compute shader, nor two shaders of the same stage: {shader.Stage}.");
            stages |= shader.Stage;
        }
        if ((stages & ShaderStages.Vertex) == 0) throw new GraphicsException("A graphics pipeline must have a vertex shader.");
        ThrowIfInvalidLayout(description.ResourceLayouts, description.PushConstantRanges, description.Outputs.ColorAttachments.Length, stages);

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
    /// <exception cref="GraphicsException">The shader is not a compute one, a range of push constants is not valid, the shader or a layout belongs to another device, the adapter cannot choose the size of the subgroups, or the driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The shader or a layout is disposed.</exception>
    public Pipeline CreateComputePipeline(in ComputePipelineDescription description)
    {
        ThrowIfDisposed();
        ThrowIfCannotUse(description.ComputeShader);
        if (description.ComputeShader.Stage != ShaderStages.Compute) throw new GraphicsException($"The shader of a compute pipeline cannot be a {description.ComputeShader.Stage} one.");
        ThrowIfInvalidLayout(description.ResourceLayouts, description.PushConstantRanges, 0, ShaderStages.Compute);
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

    // Checks what the draws and the dispatches give to the shaders
    private void ThrowIfInvalidLayout(ResourceLayout[]? resourceLayouts, PushConstantRangeDescription[]? pushConstantRanges, int colorTargetCount, ShaderStages activeStages)
    {
        var elements = new List<ResourceLayoutElementDescription>();
        foreach (var layout in resourceLayouts ?? [])
        {
            ThrowIfCannotUse(layout);
            elements.AddRange(layout.Elements);
        }
        ThrowIfTooManyResources(CollectionsMarshal.AsSpan(elements), colorTargetCount, activeStages);

        var isCompute = activeStages == ShaderStages.Compute;
        var maxSize = Adapter.VkLimits.maxPushConstantsSize;
        var stages = ShaderStages.None;
        foreach (var range in pushConstantRanges ?? [])
        {
            if (range.Size == 0 || range.Size % 4 != 0 || range.Offset % 4 != 0 || (ulong)range.Offset + range.Size > maxSize)
            {
                throw new GraphicsException($"The push constants at the offset {range.Offset} with a size of {range.Size} bytes must be aligned to 4 bytes, not be empty, and end before {maxSize} bytes.");
            }
            if (VkFormats.VdToVkPipelineStages(range.ShaderStage, Features) == 0) throw new GraphicsException($"The push constants must be visible by a shader stage that is enabled on the device: they have {nameof(ShaderStages)}.{range.ShaderStage}.");
            if (isCompute ? range.ShaderStage != ShaderStages.Compute : (range.ShaderStage & ShaderStages.Compute) != 0)
            {
                throw new GraphicsException($"The push constants of a {(isCompute ? "compute" : "graphics")} pipeline cannot be visible by {nameof(ShaderStages)}.{range.ShaderStage}.");
            }
            if ((stages & range.ShaderStage) != 0) throw new GraphicsException($"A shader stage can have a single range of push constants: {stages & range.ShaderStage} has several of them.");
            stages |= range.ShaderStage;
        }
    }

    // Checks the elements of a layout, or of all the ones of a pipeline
    private void ThrowIfTooManyResources(ReadOnlySpan<ResourceLayoutElementDescription> elements, int colorTargetCount, ShaderStages activeStages)
    {
        var limits = Adapter.Limits;
        const ShaderStages AllStages = ShaderStages.Vertex | ShaderStages.Geometry | ShaderStages.Fragment | ShaderStages.Compute;
        foreach (var stages in (ReadOnlySpan<ShaderStages>)[ShaderStages.Vertex, ShaderStages.Geometry, ShaderStages.Fragment, ShaderStages.Compute, AllStages])
        {
            var textureCount = 0UL;
            var samplerCount = 0UL;
            var resourceCount = stages == ShaderStages.Fragment ? (ulong)colorTargetCount : 0;
            foreach (ref readonly var element in elements)
            {
                if ((element.Stages & stages) == 0) continue;
                if (element.Kind == ResourceKind.TextureReadOnly) textureCount += element.Count;
                if (element.Kind == ResourceKind.Sampler) samplerCount += element.Count;
                else resourceCount += element.Count;
            }

            if (stages == AllStages)
            {
                ThrowIfOver(textureCount, limits.MaxTexturesPerPipeline, nameof(GraphicsLimits.MaxTexturesPerPipeline), stages);
                ThrowIfOver(samplerCount, limits.MaxSamplersPerPipeline, nameof(GraphicsLimits.MaxSamplersPerPipeline), stages);
            }
            else
            {
                ThrowIfOver(textureCount, limits.MaxTexturesPerStage, nameof(GraphicsLimits.MaxTexturesPerStage), stages);
                ThrowIfOver(samplerCount, limits.MaxSamplersPerStage, nameof(GraphicsLimits.MaxSamplersPerStage), stages);

                // The limits above are the ones of a layout, for all its stages. This one is the limit of a pipeline, for the stages that it runs.
                if ((activeStages & stages) != 0) ThrowIfOver(resourceCount, limits.MaxResourcesPerStage, nameof(GraphicsLimits.MaxResourcesPerStage), stages);
            }
        }

        static void ThrowIfOver(ulong count, uint limit, string name, ShaderStages stages)
        {
            if (count > limit) throw new GraphicsException($"The layouts have {count} resources for {nameof(ShaderStages)}.{stages}, over the limit of the adapter: {nameof(GraphicsLimits)}.{name} is {limit}.");
        }
    }

    /// <summary>
    /// Creates a framebuffer.
    /// </summary>
    /// <param name="description">The description of the framebuffer.</param>
    /// <returns>A new framebuffer, to be disposed by the caller.</returns>
    /// <exception cref="ArgumentException">The description has no target.</exception>
    /// <exception cref="GraphicsException">
    /// A texture is not a target or belongs to another device, a target is smaller than the first one or has another count of samples, a texture cannot be rendered in the format of its target,
    /// or the driver failed.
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
        if (description.DepthTarget is { Format: { } depthFormat } target) ThrowIfCannotView(target.Target, depthFormat);
        foreach (var color in description.ColorTargets ?? [])
        {
            ThrowIfCannotUse(color.Target);
            if ((color.Target.Usage & TextureUsage.RenderTarget) == 0)
            {
                throw new GraphicsException($"A color target of a framebuffer must have {nameof(TextureUsage)}.{nameof(TextureUsage.RenderTarget)}.");
            }
            if (color.Format is { } format) ThrowIfCannotRender(color.Target, format);
        }

        return OnCreated(new Framebuffer(this, description));
    }

    /// <summary>
    /// Creates a texture. A target is cleared to zero, the content of the other ones is undefined.
    /// </summary>
    /// <param name="description">The description of the texture.</param>
    /// <returns>A new texture, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">The description is not valid, the adapter does not support it, or the driver failed: see <see cref="GetPixelFormatSupport(PixelFormat, TextureKind, TextureUsage, out PixelFormatProperties)"/>.</exception>
    public Texture CreateTexture(in TextureDescription description)
    {
        ThrowIfInvalid(description, isExternal: false);
        return OnCreated(new Texture(this, description));
    }

    /// <summary>
    /// Checks what all the textures must respect. The memory of an external one can have more limits, which its caller checks.
    /// </summary>
    internal void ThrowIfInvalid(in TextureDescription description, bool isExternal)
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

        var size = Math.Max(description.Width, Math.Max(description.Height, description.Depth));
        var maxMipLevels = 32 - BitOperations.LeadingZeroCount(size);
        if (description.MipLevels > maxMipLevels) throw new GraphicsException($"A texture of this size cannot have more than {maxMipLevels} mip levels.");
        if (description.SampleCount != TextureSampleCount.Count1
            && (description.Kind != TextureKind.Texture2D || description.MipLevels != 1 || (description.Usage & (TextureUsage.Cubemap | TextureUsage.Storage | TextureUsage.Staging)) != 0))
        {
            throw new GraphicsException("A texture with several samples must be a 2D one with a single mip level, and cannot be a cubemap, a storage texture or a staging one.");
        }
        if (FormatHelpers.IsPlanarFormat(description.Format))
        {
            if (description.MipLevels != 1) throw new GraphicsException($"The planar format {description.Format} must have a single mip level.");
            if (description.SampleCount != TextureSampleCount.Count1) throw new GraphicsException($"The planar format {description.Format} must have a single sample.");
            if ((description.Width & 1) != 0 || (description.Height & 1) != 0)
            {
                throw new GraphicsException($"The planar format {description.Format} requires an even width and height, not {description.Width}x{description.Height}.");
            }
        }
        if (isStaging) return;

        ref readonly var limits = ref Adapter.VkLimits;
        if ((description.Usage & Targets) != 0 && (description.Width > limits.maxFramebufferWidth || description.Height > limits.maxFramebufferHeight))
        {
            throw new GraphicsException($"A target cannot be larger than {limits.maxFramebufferWidth}x{limits.maxFramebufferHeight}.");
        }

        // All the formats of the adapter have at least these limits. Above them, for several samples, and for planar formats, it depends on the format and the usage.
        var maxSize = description.Kind switch
        {
            TextureKind.Texture1D => limits.maxImageDimension1D,
            TextureKind.Texture2D => isCubemap ? limits.maxImageDimensionCube : limits.maxImageDimension2D,
            _ => limits.maxImageDimension3D
        };
        var layers = (ulong)description.ArrayLayers * (isCubemap ? 6u : 1u);
        if (size <= maxSize && layers <= limits.maxImageArrayLayers && description.SampleCount == TextureSampleCount.Count1
            && (isExternal || !Texture.NeedsFormatList(description.Format, description.Usage))) return;

        if (!TryGetTextureLimits(description.Format, description.Kind, description.Usage, isExternal, out var formatLimits))
        {
            throw new GraphicsException($"The adapter does not support the format {description.Format} for a {description.Kind} with {nameof(TextureUsage)}.{description.Usage}.");
        }
        if (!GraphicsAdapter.IsInLimits(description, formatLimits))
        {
            var extent = formatLimits.maxExtent;
            throw new GraphicsException(
                $"A {description.Kind} of the format {description.Format} with {nameof(TextureUsage)}.{description.Usage} is limited to {extent.width}x{extent.height}x{extent.depth} texels, {formatLimits.maxMipLevels} mip levels, {formatLimits.maxArrayLayers} array layers and the counts of samples {formatLimits.sampleCounts}.");
        }
    }

    // Gets the limits of a texture that is not a staging one, or false when the adapter does not support it. The usage must be valid: see GetUsageError.
    private bool TryGetTextureLimits(PixelFormat format, TextureKind kind, TextureUsage usage, bool isExternal, out VkImageFormatProperties properties)
    {
        // As the constructor of Texture creates the image
        var vkFormat = VkFormats.VdToVkPixelFormat(format, (usage & TextureUsage.DepthStencil) != 0);
        var vkType = VkFormats.VdToVkTextureType(kind);
        var vkUsage = VkFormats.VdToVkTextureUsage(usage, isExternal);
        var flags = Texture.GetCreateFlags(format, usage);

        VkResult result;
        if (FormatHelpers.IsPlanarFormat(format))
        {
            var plane0 = VkFormats.VdToVkPixelFormat(FormatHelpers.GetPlaneFormat(format, 0));
            var plane1 = VkFormats.VdToVkPixelFormat(FormatHelpers.GetPlaneFormat(format, 1));
            if ((GetFormatFeatures(plane0) & VK_FORMAT_FEATURE_SAMPLED_IMAGE_BIT) == 0
                || (GetFormatFeatures(plane1) & VK_FORMAT_FEATURE_SAMPLED_IMAGE_BIT) == 0)
            {
                properties = default;
                return false;
            }
        }
        if (Texture.NeedsStorageView(format, usage) && FormatHelpers.GetSrgbCounterpart(format) is { } storageFormat)
        {
            // Extended usage is for storage only. The texture's own format must support the other uses of its views.
            var required = usage & (TextureUsage.Sampled | TextureUsage.RenderTarget);
            if ((GraphicsAdapter.ToUsage(GetFormatFeatures(vkFormat)) & required) != required
                || (GetFormatFeatures(VkFormats.VdToVkPixelFormat(storageFormat)) & VK_FORMAT_FEATURE_STORAGE_IMAGE_BIT) == 0)
            {
                properties = default;
                return false;
            }
        }
        if (Texture.NeedsFormatList(format, usage))
        {
            var viewFormats = stackalloc VkFormat[2];
            var formatList = VkFormats.GetViewFormatList(format, viewFormats);
            var info = new VkPhysicalDeviceImageFormatInfo2
            {
                pNext = &formatList,
                format = vkFormat,
                type = vkType,
                tiling = VK_IMAGE_TILING_OPTIMAL,
                usage = vkUsage,
                flags = flags
            };
            var props2 = new VkImageFormatProperties2();
            result = vkGetPhysicalDeviceImageFormatProperties2(Adapter.VkPhysicalDevice, &info, &props2);
            properties = props2.imageFormatProperties;
        }
        else
        {
            result = vkGetPhysicalDeviceImageFormatProperties(Adapter.VkPhysicalDevice, vkFormat, vkType, VK_IMAGE_TILING_OPTIMAL, vkUsage, flags, out properties);
        }

        if (result == VK_ERROR_FORMAT_NOT_SUPPORTED) return false;
        result.VkCheck("Unable to get the properties of a pixel format.");

        // What ThrowIfInvalid refuses for all the formats. The array layers are the cubes of a cubemap, not their faces.
        if ((usage & Targets) != 0)
        {
            properties.maxExtent.width = Math.Min(properties.maxExtent.width, Adapter.VkLimits.maxFramebufferWidth);
            properties.maxExtent.height = Math.Min(properties.maxExtent.height, Adapter.VkLimits.maxFramebufferHeight);
        }
        if ((usage & TextureUsage.Cubemap) != 0) properties.maxArrayLayers /= 6;
        if ((usage & TextureUsage.Storage) != 0) properties.sampleCounts = VK_SAMPLE_COUNT_1_BIT;
        if (FormatHelpers.IsPlanarFormat(format))
        {
            properties.maxMipLevels = 1;
            properties.sampleCounts = VK_SAMPLE_COUNT_1_BIT;
        }
        return true;
    }

    // Gets why a texture cannot have this format, kind and usage together, whatever its size is. Null when it can, if the adapter supports it.
    internal static string? GetUsageError(PixelFormat format, TextureKind kind, TextureUsage usage)
    {
        if ((usage & TextureUsage.MutableSrgb) != 0)
        {
            if ((usage & TextureUsage.MutableFormat) != 0) return $"{nameof(TextureUsage.MutableSrgb)} cannot be combined with {nameof(TextureUsage.MutableFormat)}.";
            if (FormatHelpers.GetSrgbCounterpart(format) is null) return $"{nameof(TextureUsage.MutableSrgb)} needs a format with and without sRGB, not {format}.";
            if ((usage & TextureUsage.Storage) != 0 && FormatHelpers.IsCompressedFormat(format)) return $"The compressed format {format} cannot be used with {nameof(TextureUsage.Storage)}.";
        }
        if (FormatHelpers.IsPlanarFormat(format))
        {
            const TextureUsage AllowedPlanar = TextureUsage.Sampled | TextureUsage.MutableFormat | TextureUsage.TransferSource | TextureUsage.TransferDestination;
            if (kind != TextureKind.Texture2D) return $"The planar format {format} requires {nameof(TextureKind)}.{nameof(TextureKind.Texture2D)}.";
            if ((usage & ~AllowedPlanar) != 0)
            {
                return $"The planar format {format} cannot be used with {nameof(TextureUsage)}.{usage & ~AllowedPlanar}.";
            }
            if ((usage & TextureUsage.Sampled) == 0)
            {
                return $"The planar format {format} requires {nameof(TextureUsage)}.{nameof(TextureUsage.Sampled)}.";
            }
            return null;
        }

        const TextureUsage NotDepth = TextureUsage.RenderTarget | TextureUsage.Storage | TextureUsage.GenerateMipmaps;

        // It is a buffer: it can have all the formats, the ones with a stencil included
        if ((usage & TextureUsage.Staging) != 0) return usage == TextureUsage.Staging ? null : $"{nameof(TextureUsage)}.{nameof(TextureUsage.Staging)} cannot be combined with any other usage.";

        var isDepth = (usage & TextureUsage.DepthStencil) != 0;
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
    /// <param name="description">
    /// The caller must ensure that the native image allows every requested usage and view for its actual tiling.
    /// With <see cref="TextureUsage.MutableSrgb"/>, both formats must be allowed. Both must support sampling or rendering when requested,
    /// and the format without sRGB must support storage when requested. The library cannot query these properties from a <c>VkImage</c> handle.
    /// </param>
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
    /// Creates a view of a part of a texture, possibly with another format or a swizzle.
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
    /// Creates a read-only view of one plane of the first array layer of a multi-planar texture (<see cref="PixelFormat.NV12"/> or <see cref="PixelFormat.P010"/>).
    /// </summary>
    /// <param name="target">The multi-planar texture.</param>
    /// <param name="plane">The plane index: 0 for luma (Y), 1 for interleaved chroma (UV).</param>
    /// <returns>A new view, to be disposed by the caller. It owns its native <c>VkImageView</c> and keeps <paramref name="target"/> alive.</returns>
    /// <inheritdoc cref="CreatePlaneView(Texture, int, uint)" path="/remarks" />
    /// <inheritdoc cref="CreatePlaneView(Texture, int, uint)" path="/exception" />
    public TextureView CreatePlaneView(Texture target, int plane) => CreatePlaneView(target, plane, 0);

    /// <summary>
    /// Creates a read-only view of one plane and array layer of a multi-planar texture (<see cref="PixelFormat.NV12"/> or <see cref="PixelFormat.P010"/>).
    /// </summary>
    /// <param name="target">The multi-planar texture.</param>
    /// <param name="plane">The plane index: 0 for luma (Y), 1 for interleaved chroma (UV).</param>
    /// <param name="arrayLayer">The array layer (slice) to view.</param>
    /// <returns>A new view, to be disposed by the caller. It owns its native <c>VkImageView</c> and keeps <paramref name="target"/> alive.</returns>
    /// <remarks>
    /// <para>Can be called from any thread.</para>
    /// <para>For <see cref="PixelFormat.NV12"/>, plane 0 has format <see cref="PixelFormat.R8_UNorm"/> and plane 1 has format <see cref="PixelFormat.R8_G8_UNorm"/> at half width and height.
    /// For <see cref="PixelFormat.P010"/>, plane 0 has format <see cref="PixelFormat.R16_UNorm"/> and plane 1 has format <see cref="PixelFormat.R16_G16_UNorm"/> at half width and height,
    /// keeping the 10-bit values in the most significant bits intact.</para>
    /// <para>A wrapped native image (<see cref="WrapTexture"/>) must have been created with <c>VK_IMAGE_CREATE_MUTABLE_FORMAT_BIT</c>, and if it also specified a non-empty
    /// <c>VkImageFormatListCreateInfo</c>, that list must include the plane view formats (<c>VK_FORMAT_R8_UNORM</c> and <c>VK_FORMAT_R8G8_UNORM</c> for <see cref="PixelFormat.NV12"/>;
    /// <c>VK_FORMAT_R16_UNORM</c> and <c>VK_FORMAT_R16G16_UNORM</c> for <see cref="PixelFormat.P010"/>).</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="plane"/> or <paramref name="arrayLayer"/> is out of range.</exception>
    /// <exception cref="GraphicsException">The texture is not multi-planar, is not sampled, belongs to another device, or the driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The device or <paramref name="target"/> is disposed.</exception>
    public TextureView CreatePlaneView(Texture target, int plane, uint arrayLayer)
    {
        ThrowIfCannotUse(target);
        if (!FormatHelpers.IsPlanarFormat(target.Format))
        {
            throw new GraphicsException($"The texture format {target.Format} is not a multi-planar format.");
        }
        if ((target.Usage & TextureUsage.Sampled) == 0)
        {
            throw new GraphicsException($"A plane view requires a texture with {nameof(TextureUsage)}.{nameof(TextureUsage.Sampled)}.");
        }
        ArgumentOutOfRangeException.ThrowIfNegative(plane);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(plane, FormatHelpers.GetPlaneCount(target.Format));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(arrayLayer, target.ArrayLayers);
        return OnCreated(new TextureView(this, target, plane, arrayLayer));
    }

    /// <summary>
    /// Checks a view, the one of a whole texture included.
    /// </summary>
    internal void ThrowIfInvalid(in TextureViewDescription description)
    {
        var target = description.Target;
        if (FormatHelpers.IsPlanarFormat(target.Format))
        {
            throw new GraphicsException($"The planar format {target.Format} cannot be viewed as a whole: use {nameof(CreatePlaneView)}.");
        }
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
        if (!description.Swizzle.IsValid) throw new GraphicsException($"The swizzle of the view is not valid: {description.Swizzle}.");
        if (!description.Swizzle.IsIdentity && (target.Usage & TextureUsage.Sampled) == 0)
        {
            throw new GraphicsException($"A view with a swizzle can only be read: its texture must have {nameof(TextureUsage)}.{nameof(TextureUsage.Sampled)}.");
        }
        if (description.Format is { } format) ThrowIfCannotView(target, format);
    }

    /// <summary>
    /// Checks the format of a color target of a framebuffer.
    /// </summary>
    internal void ThrowIfCannotRender(Texture target, PixelFormat format)
    {
        if (format == target.Format) return;
        ThrowIfCannotView(target, format);

        // The creation of an external texture has checked it for its own tiling
        if (!target.IsExternal && (GetFormatFeatures(VkFormats.VdToVkPixelFormat(format)) & VK_FORMAT_FEATURE_COLOR_ATTACHMENT_BIT) == 0)
        {
            throw new GraphicsException($"The adapter cannot render to the format {format}.");
        }
    }

    /// <summary>
    /// Checks the format of a view of a texture, or of a target of a framebuffer.
    /// </summary>
    internal static void ThrowIfCannotView(Texture target, PixelFormat format)
    {
        if (format == target.Format) return;
        if ((target.Usage & TextureUsage.DepthStencil) != 0) throw new GraphicsException("The view of a depth texture must have the format of the texture.");
        if (!FormatHelpers.IsFormatViewCompatible(format, target.Format))
        {
            throw new GraphicsException($"The format {format} of a view is not compatible with the format {target.Format} of the texture: it must have the same size and count of components, or be its sRGB counterpart.");
        }
        if ((target.Usage & Texture.Mutable) == 0)
        {
            throw new GraphicsException($"A view with another format than its texture requires {nameof(TextureUsage.MutableFormat)} or {nameof(TextureUsage.MutableSrgb)}.");
        }
        if ((target.IsExternal || (target.Usage & TextureUsage.MutableSrgb) != 0) && format != FormatHelpers.GetSrgbCounterpart(target.Format))
        {
            throw new GraphicsException($"This texture can only have views with or without sRGB: {format} is not possible for {target.Format}.");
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
        if (description.SizeInBytes == 0) throw new GraphicsException("The size of a buffer cannot be 0.");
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
    /// <exception cref="GraphicsException">The description needs a feature that is not enabled or is out of the limits of the adapter, or the driver failed.</exception>
    public Sampler CreateSampler(in SamplerDescription description)
    {
        ThrowIfDisposed();
        if ((Features & GraphicsFeatures.SamplerAnisotropy) == 0 && description.Filter == SamplerFilter.Anisotropic)
        {
            throw new GraphicsException(
                "SamplerFilter.Anisotropic requires GraphicsFeatures.SamplerAnisotropy.");
        }
        ref readonly var limits = ref Adapter.VkLimits;
        if (description.Filter == SamplerFilter.Anisotropic && (description.MaximumAnisotropy < 1 || description.MaximumAnisotropy > limits.maxSamplerAnisotropy))
        {
            throw new GraphicsException($"The maximum anisotropy of a sampler must be between 1 and {limits.maxSamplerAnisotropy}: it is {description.MaximumAnisotropy}.");
        }
        if (description.MinimumLod > description.MaximumLod) throw new GraphicsException($"The minimum level of detail of a sampler ({description.MinimumLod}) cannot be above the maximum one ({description.MaximumLod}).");
        if (Math.Abs((double)description.LodBias) > limits.maxSamplerLodBias) throw new GraphicsException($"The bias of a sampler must be between -{limits.maxSamplerLodBias} and {limits.maxSamplerLodBias}: it is {description.LodBias}.");

        return OnCreated(new Sampler(this, description));
    }

    /// <summary>
    /// Creates a shader.
    /// </summary>
    /// <param name="description">The description of the shader.</param>
    /// <returns>A new shader, to be disposed by the caller.</returns>
    /// <exception cref="ArgumentException">There is not a single stage, the code is not SPIR-V, or the name of the entry point is empty.</exception>
    /// <exception cref="GraphicsException">The stage needs a feature that is not enabled, or the driver failed.</exception>
    public Shader CreateShader(in ShaderDescription description)
    {
        ThrowIfDisposed();
        if ((Features & GraphicsFeatures.GeometryShader) == 0 && description.Stage == ShaderStages.Geometry)
        {
            throw new GraphicsException("Geometry shaders require GraphicsFeatures.GeometryShader.");
        }
        if (description.Stage is not (ShaderStages.Vertex or ShaderStages.Geometry or ShaderStages.Fragment or ShaderStages.Compute))
        {
            throw new ArgumentException($"A shader must have a single stage: it has {nameof(ShaderStages)}.{description.Stage}.", nameof(description));
        }
        const uint SpirvMagic = 0x07230203;
        if (description.ShaderBytes.Length % 4 != 0 || !BinaryPrimitives.TryReadUInt32LittleEndian(description.ShaderBytes, out var magic) || magic != SpirvMagic)
        {
            throw new ArgumentException("The code of a shader must be SPIR-V.", nameof(description));
        }
        var entryPoint = description.EntryPoint.Bytes;
        if (entryPoint.IsEmpty || entryPoint.Contains((byte)0)) throw new ArgumentException("The name of the entry point of a shader cannot be empty, nor contain a zero.", nameof(description));

        return OnCreated(new Shader(this, description));
    }

    /// <summary>
    /// Creates the layout of some resource sets.
    /// </summary>
    /// <param name="description">The description of the layout.</param>
    /// <returns>A new layout, to be disposed by the caller.</returns>
    /// <exception cref="GraphicsException">
    /// An element has no stage that is enabled, an element that is not a buffer has <see cref="ResourceLayoutElementOptions.DynamicBinding"/>, an element that is not a texture to read or a sampler
    /// is an array, there are more resources than <see cref="GraphicsAdapter.Limits"/> allows, or the driver failed.
    /// </exception>
    public ResourceLayout CreateResourceLayout(in ResourceLayoutDescription description)
    {
        ThrowIfDisposed();
        var resourceCount = 0UL;
        foreach (var element in description.Elements)
        {
            resourceCount += element.Count;
            if (VkFormats.VdToVkPipelineStages(element.Stages, Features) == 0)
            {
                throw new GraphicsException($"The element \"{element.Name}\" must be visible by a shader stage that is enabled on the device: it has {nameof(ShaderStages)}.{element.Stages}.");
            }
            if ((element.Options & ResourceLayoutElementOptions.DynamicBinding) != 0 && !ValidationHelpers.IsBuffer(element.Kind))
            {
                throw new GraphicsException($"The element \"{element.Name}\" is a {element.Kind}: only the buffers can have {nameof(ResourceLayoutElementOptions)}.{nameof(ResourceLayoutElementOptions.DynamicBinding)}.");
            }
            if (element.Count > 1 && element.Kind is not (ResourceKind.TextureReadOnly or ResourceKind.Sampler))
            {
                throw new GraphicsException($"The element \"{element.Name}\" is a {element.Kind}: only a {nameof(ResourceKind.TextureReadOnly)} or a {nameof(ResourceKind.Sampler)} can be an array.");
            }
        }
        ThrowIfTooManyResources(description.Elements, 0, ShaderStages.None);

        // The limits of some adapters are the largest integer
        if (resourceCount > (ulong)Array.MaxLength) throw new GraphicsException($"The layout has more resources than a set can have: {resourceCount}.");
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
