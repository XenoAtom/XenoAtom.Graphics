// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// A view of a part of a <see cref="Texture"/> for the shaders, which can also read its texels in another format. See <see cref="TextureViewDescription"/>.
/// </summary>
/// <remarks>
/// It owns its native view, and keeps its texture alive.
/// </remarks>
public sealed unsafe class TextureView : GraphicsDeviceObject
{
    private readonly bool _hasTarget;

    internal readonly VkImageView VkImageView;

    // What the shaders can do with the view
    internal readonly VkImageUsageFlags VkUsage;

    internal TextureView(GraphicsDevice device, in TextureViewDescription description) : base(device)
    {
        Target = description.Target;
        BaseMipLevel = description.BaseMipLevel;
        MipLevels = description.MipLevels;
        BaseArrayLayer = description.BaseArrayLayer;
        ArrayLayers = description.ArrayLayers;
        Format = description.Format ?? Target.Format;
        Swizzle = description.Swizzle;
        try
        {
            Target.AddReference();
            _hasTarget = true;
            VkImageView = CreateNativeView(Target, description);
            VkUsage = GetUsage(Target, Format, Swizzle);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal TextureView(GraphicsDevice device, Texture target, int plane, uint arrayLayer) : base(device)
    {
        Target = target;
        BaseMipLevel = 0;
        MipLevels = 1;
        BaseArrayLayer = arrayLayer;
        ArrayLayers = 1;
        Format = FormatHelpers.GetPlaneFormat(target.Format, plane);
        Swizzle = default;
        try
        {
            Target.AddReference();
            _hasTarget = true;
            VkUsage = VK_IMAGE_USAGE_SAMPLED_BIT;
            VkImageView = CreateNativePlaneView(Target, plane, arrayLayer, Format);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static VkImageView CreateNativePlaneView(Texture texture, int plane, uint arrayLayer, PixelFormat planeFormat)
    {
        var usage = new VkImageViewUsageCreateInfo { usage = VK_IMAGE_USAGE_SAMPLED_BIT };
        var info = new VkImageViewCreateInfo
        {
            pNext = &usage,
            image = texture.VkImage,
            format = VkFormats.VdToVkPixelFormat(planeFormat),
            viewType = VK_IMAGE_VIEW_TYPE_2D,
            components = default,
            subresourceRange = new VkImageSubresourceRange
            {
                aspectMask = plane == 0 ? VK_IMAGE_ASPECT_PLANE_0_BIT : VK_IMAGE_ASPECT_PLANE_1_BIT,
                baseMipLevel = 0,
                levelCount = 1,
                baseArrayLayer = arrayLayer,
                layerCount = 1
            }
        };
        vkCreateImageView(texture.Device.VkDevice, info, null, out var view).VkCheck("Unable to create a plane view of a texture.");
        return view;
    }

    /// <summary>
    /// Gets the texture seen through this view.
    /// </summary>
    public Texture Target { get; }

    /// <summary>
    /// Gets the first visible mip level.
    /// </summary>
    public uint BaseMipLevel { get; }

    /// <summary>
    /// Gets the count of visible mip levels.
    /// </summary>
    public uint MipLevels { get; }

    /// <summary>
    /// Gets the first visible array layer.
    /// </summary>
    public uint BaseArrayLayer { get; }

    /// <summary>
    /// Gets the count of visible array layers.
    /// </summary>
    public uint ArrayLayers { get; }

    /// <summary>
    /// Gets the format in which the texels are read.
    /// </summary>
    public PixelFormat Format { get; }

    /// <summary>
    /// Gets what the shaders read for each component.
    /// </summary>
    public TextureSwizzle Swizzle { get; }

    internal SubresourceRange Range => GetRange(Target, BaseMipLevel, MipLevels, BaseArrayLayer, ArrayLayers);

    internal static VkImageView CreateNativeView(Texture texture, in TextureViewDescription description)
    {
        texture.Device.ThrowIfInvalid(description);
        var isDepth = (texture.Usage & TextureUsage.DepthStencil) != 0;
        var isArray = description.ArrayLayers > 1;
        var range = GetRange(texture, description.BaseMipLevel, description.MipLevels, description.BaseArrayLayer, description.ArrayLayers);
        var format = description.Format ?? texture.Format;
        var usage = new VkImageViewUsageCreateInfo { usage = GetUsage(texture, format, description.Swizzle) };
        if (usage.usage == 0) throw new GraphicsException($"The adapter cannot use the format {format} in the shaders.");
        var info = new VkImageViewCreateInfo
        {
            pNext = &usage,
            image = texture.VkImage,
            format = VkFormats.VdToVkPixelFormat(format, isDepth),
            viewType = (texture.Usage & TextureUsage.Cubemap) != 0 ? isArray ? VK_IMAGE_VIEW_TYPE_CUBE_ARRAY : VK_IMAGE_VIEW_TYPE_CUBE
                : texture.Kind == TextureKind.Texture1D ? isArray ? VK_IMAGE_VIEW_TYPE_1D_ARRAY : VK_IMAGE_VIEW_TYPE_1D
                : texture.Kind == TextureKind.Texture2D ? isArray ? VK_IMAGE_VIEW_TYPE_2D_ARRAY : VK_IMAGE_VIEW_TYPE_2D
                : VK_IMAGE_VIEW_TYPE_3D,
            components = description.Swizzle.ToVk(),
            subresourceRange = new VkImageSubresourceRange
            {
                aspectMask = isDepth ? VK_IMAGE_ASPECT_DEPTH_BIT : VK_IMAGE_ASPECT_COLOR_BIT,
                baseMipLevel = range.BaseMipLevel,
                levelCount = range.MipLevels,
                baseArrayLayer = range.BaseLayer,
                layerCount = range.Layers
            }
        };
        vkCreateImageView(texture.Device.VkDevice, info, null, out var view).VkCheck("Unable to create a view of a texture.");
        return view;
    }

    // The format of a view may support less than the one of its texture: many adapters cannot write an sRGB format with a shader. And Vulkan has no
    // storage image with a swizzle.
    private static VkImageUsageFlags GetUsage(Texture texture, PixelFormat format, TextureSwizzle swizzle)
    {
        var usage = texture.VkUsage & (swizzle.IsIdentity ? VK_IMAGE_USAGE_SAMPLED_BIT | VK_IMAGE_USAGE_STORAGE_BIT : VK_IMAGE_USAGE_SAMPLED_BIT);
        if (Texture.NeedsStorageView(format, texture.Usage)) usage &= ~VK_IMAGE_USAGE_STORAGE_BIT;
        if (format == texture.Format) return usage;

        // External textures were checked for their own tiling (by the caller for WrapTexture). Only a required storage view was checked for writes.
        if (texture.IsExternal) return Texture.NeedsStorageView(texture.Format, texture.Usage) ? usage : usage & VK_IMAGE_USAGE_SAMPLED_BIT;

        var features = texture.Device.GetFormatFeatures(VkFormats.VdToVkPixelFormat(format));
        if ((features & VK_FORMAT_FEATURE_SAMPLED_IMAGE_BIT) == 0) usage &= ~VK_IMAGE_USAGE_SAMPLED_BIT;
        if ((features & VK_FORMAT_FEATURE_STORAGE_IMAGE_BIT) == 0) usage &= ~VK_IMAGE_USAGE_STORAGE_BIT;
        return usage;
    }

    private protected override void SetNativeName(string name) => Device.SetNativeName(VK_OBJECT_TYPE_IMAGE_VIEW, VkImageView.Value.Handle, name);

    internal override void DestroyNative()
    {
        vkDestroyImageView(Device.VkDevice, VkImageView, null);
        if (_hasTarget) Target.ReleaseReference();
    }

    // The layers of a view count in elements for a cube map, and in faces for Vulkan
    private static SubresourceRange GetRange(Texture texture, uint baseMipLevel, uint mipLevels, uint baseArrayLayer, uint arrayLayers)
    {
        var facesPerLayer = (texture.Usage & TextureUsage.Cubemap) != 0 ? 6u : 1u;
        return new SubresourceRange(baseMipLevel, mipLevels, baseArrayLayer * facesPerLayer, arrayLayers * facesPerLayer);
    }
}
