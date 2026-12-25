// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using XenoAtom.Interop;

namespace XenoAtom.Graphics;

/// <summary>
/// The maximum sizes and counts of a <see cref="GraphicsAdapter"/>. The methods of the <see cref="GraphicsDevice"/> check them.
/// </summary>
/// <remarks>
/// <see cref="GraphicsDevice.GetPixelFormatSupport(PixelFormat, TextureKind, TextureUsage, out PixelFormatProperties)"/> has the ones of a texture for a given format and use, which can be lower.
/// </remarks>
public sealed record GraphicsLimits
{
    internal GraphicsLimits(in vulkan.VkPhysicalDeviceLimits limits)
    {
        MaxTextureSize = limits.maxImageDimension2D;
        MaxRenderTargetSize = Math.Min(limits.maxImageDimension2D, Math.Min(limits.maxFramebufferWidth, limits.maxFramebufferHeight));
        MaxTextureArrayLayers = limits.maxImageArrayLayers;
        MaxUniformBufferRange = limits.maxUniformBufferRange;
        MaxStructuredBufferRange = limits.maxStorageBufferRange;
        MaxPushConstantsSize = limits.maxPushConstantsSize;
        MaxTexturesPerStage = limits.maxPerStageDescriptorSampledImages;
        MaxTexturesPerPipeline = limits.maxDescriptorSetSampledImages;
        MaxSamplersPerStage = limits.maxPerStageDescriptorSamplers;
        MaxSamplersPerPipeline = limits.maxDescriptorSetSamplers;
        MaxResourcesPerStage = limits.maxPerStageResources;
    }

    /// <summary>
    /// The width and the height of a 2D texture, in texels.
    /// </summary>
    public uint MaxTextureSize { get; internal init; }

    /// <summary>
    /// The width and the height of a target of a <see cref="Framebuffer"/>, in texels.
    /// </summary>
    public uint MaxRenderTargetSize { get; internal init; }

    /// <summary>
    /// The layers of a texture.
    /// </summary>
    public uint MaxTextureArrayLayers { get; internal init; }

    /// <summary>
    /// The bytes that a <see cref="ResourceKind.UniformBuffer"/> gives to a shader.
    /// </summary>
    public uint MaxUniformBufferRange { get; internal init; }

    /// <summary>
    /// The bytes that a <see cref="ResourceKind.StructuredBufferReadOnly"/> or a <see cref="ResourceKind.StructuredBufferReadWrite"/> gives to a shader.
    /// </summary>
    public uint MaxStructuredBufferRange { get; internal init; }

    /// <summary>
    /// The bytes of the push constants of a pipeline.
    /// </summary>
    public uint MaxPushConstantsSize { get; internal init; }

    /// <summary>
    /// The <see cref="ResourceKind.TextureReadOnly"/> that one shader stage can have in all the layouts of a pipeline, with the places of the arrays.
    /// </summary>
    public uint MaxTexturesPerStage { get; internal init; }

    /// <summary>
    /// The <see cref="ResourceKind.TextureReadOnly"/> in all the layouts of a pipeline, with the places of the arrays.
    /// </summary>
    public uint MaxTexturesPerPipeline { get; internal init; }

    /// <summary>
    /// The <see cref="ResourceKind.Sampler"/> that one shader stage can have in all the layouts of a pipeline, with the places of the arrays.
    /// </summary>
    public uint MaxSamplersPerStage { get; internal init; }

    /// <summary>
    /// The <see cref="ResourceKind.Sampler"/> in all the layouts of a pipeline, with the places of the arrays.
    /// </summary>
    public uint MaxSamplersPerPipeline { get; internal init; }

    /// <summary>
    /// The resources of all the kinds but <see cref="ResourceKind.Sampler"/> that one shader stage can have in all the layouts of a pipeline, with the places of the arrays. The color targets count as
    /// resources of the fragment shader.
    /// </summary>
    public uint MaxResourcesPerStage { get; internal init; }
}
