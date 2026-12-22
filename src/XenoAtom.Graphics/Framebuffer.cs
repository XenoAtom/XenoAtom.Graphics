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

    internal Framebuffer(GraphicsDevice device, in FramebufferDescription description) : base(device)
    {
        var colorTargets = description.ColorTargets ?? [];
        if (colorTargets.Length == 0 && description.DepthTarget is null)
        {
            throw new ArgumentException("At least one color target or depth target must be specified.", nameof(description));
        }

        _colorTargets = new FramebufferAttachment[colorTargets.Length];
        for (var i = 0; i < colorTargets.Length; i++)
        {
            _colorTargets[i] = new FramebufferAttachment(colorTargets[i].Target, colorTargets[i].ArrayLayer, colorTargets[i].MipLevel);
        }
        if (description.DepthTarget is { } depth)
        {
            DepthTarget = new FramebufferAttachment(depth.Target, depth.ArrayLayer, depth.MipLevel);
        }

        var first = colorTargets.Length > 0 ? _colorTargets[0] : DepthTarget!.Value;
        Util.GetMipDimensions(first.Target, first.MipLevel, out var width, out var height, out _);
        Width = width;
        Height = height;
        OutputDescription = OutputDescription.CreateFromFramebuffer(this);

        _views = new VkImageView[AttachmentCount];
        var count = 0;
        try
        {
            for (; count < _views.Length; count++)
            {
                var attachment = GetAttachment(count);
                _views[count] = CreateView(attachment);
                attachment.Target.AddReference();
            }
        }
        catch
        {
            if (count < _views.Length && _views[count] != default) vkDestroyImageView(device.VkDevice, _views[count], null);
            DestroyViews(count);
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
    /// Gets the width of the targets, in texels.
    /// </summary>
    public uint Width { get; }

    /// <summary>
    /// Gets the height of the targets, in texels.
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

    internal override void DestroyNative() => DestroyViews(_views.Length);

    private void DestroyViews(int count)
    {
        for (var i = 0; i < count; i++)
        {
            vkDestroyImageView(Device.VkDevice, _views[i], null);
            GetAttachment(i).Target.ReleaseReference();
        }
    }

    private VkImageView CreateView(in FramebufferAttachment attachment)
    {
        var info = new VkImageViewCreateInfo
        {
            image = attachment.Target.VkImage,
            format = attachment.Target.VkFormat,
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
