// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// The textures that a command buffer renders to. See <see cref="FramebufferDescription"/>.
/// </summary>
/// <remarks>
/// It owns native views, and keeps its textures alive.
/// </remarks>
public sealed unsafe class Framebuffer : GraphicsDeviceObject
{
    private readonly FramebufferAttachment[] _colorTargets;
    private readonly VkImageView[] _views;

    // The targets with a reference: less than all of them only when the constructor fails
    private readonly int _targetCount;

    internal Framebuffer(GraphicsDevice device, in FramebufferDescription description) : base(device)
    {
        var colorTargets = description.ColorTargets ?? [];
        _colorTargets = new FramebufferAttachment[colorTargets.Length];
        for (var i = 0; i < colorTargets.Length; i++)
        {
            ref readonly var color = ref colorTargets[i];
            _colorTargets[i] = new FramebufferAttachment(color.Target, color.ArrayLayer, color.MipLevel) { Format = color.Format ?? color.Target.Format };
        }
        if (description.DepthTarget is { } depth)
        {
            DepthTarget = new FramebufferAttachment(depth.Target, depth.ArrayLayer, depth.MipLevel);
        }

        _views = new VkImageView[AttachmentCount];
        try
        {
            for (; _targetCount < _views.Length; _targetCount++) GetAttachment(_targetCount).Target.AddReference();

            var first = GetAttachment(0);
            Util.GetMipDimensions(first.Target, first.MipLevel, out var width, out var height, out _);
            Width = width;
            Height = height;
            for (var i = 1; i < _views.Length; i++) ThrowIfDoesNotContain(GetAttachment(i), first);
            OutputDescription = OutputDescription.CreateFromFramebuffer(this);
            for (var i = 0; i < _views.Length; i++) _views[i] = CreateView(GetAttachment(i));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the depth target, or null when there is none.
    /// </summary>
    public FramebufferAttachment? DepthTarget { get; }

    /// <summary>
    /// Gets the color targets. May be empty.
    /// </summary>
    public ReadOnlySpan<FramebufferAttachment> ColorTargets => _colorTargets;

    /// <summary>
    /// Gets the count and the formats of the targets, for the creation of a <see cref="Pipeline"/>.
    /// </summary>
    public OutputDescription OutputDescription { get; }

    /// <summary>
    /// Gets the width of the first target, in texels. The other ones can be larger.
    /// </summary>
    public uint Width { get; }

    /// <summary>
    /// Gets the height of the first target, in texels. The other ones can be larger.
    /// </summary>
    public uint Height { get; }

    // The color targets, then the depth target
    internal int AttachmentCount => _colorTargets.Length + (DepthTarget is null ? 0 : 1);

    internal FramebufferAttachment GetAttachment(int index) => index < _colorTargets.Length ? _colorTargets[index] : DepthTarget!.Value;

    internal VkImageView GetView(int index) => _views[index];

    internal bool Contains(Texture texture)
    {
        for (var i = 0; i < AttachmentCount; i++)
        {
            if (GetAttachment(i).Target == texture) return true;
        }
        return false;
    }

    private protected override void SetNativeName(string name)
    {
        for (var i = 0; i < _views.Length; i++)
        {
            Device.SetNativeName(VK_OBJECT_TYPE_IMAGE_VIEW, _views[i].Value.Handle, $"{name} ({(i < _colorTargets.Length ? $"color {i}" : "depth")})");
        }
    }

    internal override void DestroyNative()
    {
        foreach (var view in _views) vkDestroyImageView(Device.VkDevice, view, null);
        for (var i = 0; i < _targetCount; i++) GetAttachment(i).Target.ReleaseReference();
    }

    // The draws have the size of the first target
    private static void ThrowIfDoesNotContain(in FramebufferAttachment attachment, in FramebufferAttachment first)
    {
        Util.GetMipDimensions(first.Target, first.MipLevel, out var width, out var height, out _);
        Util.GetMipDimensions(attachment.Target, attachment.MipLevel, out var otherWidth, out var otherHeight, out _);
        if (otherWidth < width || otherHeight < height)
        {
            throw new GraphicsException($"A target of {otherWidth}x{otherHeight} texels is smaller than the first target of the framebuffer, which has {width}x{height} texels.");
        }
        if (attachment.Target.SampleCount != first.Target.SampleCount)
        {
            throw new GraphicsException($"All the targets of a framebuffer must have the same count of samples: one has {attachment.Target.SampleCount}, the first one has {first.Target.SampleCount}.");
        }
    }

    private VkImageView CreateView(in FramebufferAttachment attachment)
    {
        // The format of the view may not support the other usages of the texture
        var isDepth = (attachment.Target.Usage & TextureUsage.DepthStencil) != 0;
        var usage = new VkImageViewUsageCreateInfo { usage = isDepth ? VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT : VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT };
        var info = new VkImageViewCreateInfo
        {
            pNext = &usage,
            image = attachment.Target.VkImage,
            format = VkFormats.VdToVkPixelFormat(attachment.Format, isDepth),
            viewType = VK_IMAGE_VIEW_TYPE_2D,
            subresourceRange = new VkImageSubresourceRange
            {
                aspectMask = attachment.Target.Tracking!.Aspect,
                baseMipLevel = attachment.MipLevel,
                levelCount = 1,
                baseArrayLayer = attachment.ArrayLayer,
                layerCount = 1
            }
        };
        vkCreateImageView(Device.VkDevice, info, null, out var view).VkCheck("Unable to create a view of a framebuffer.");
        return view;
    }
}
