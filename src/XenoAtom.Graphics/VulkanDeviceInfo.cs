// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// The native Vulkan handles of a <see cref="GraphicsDevice"/>, for other Vulkan code. The device owns them.
/// </summary>
public sealed unsafe class VulkanDeviceInfo
{
    private readonly GraphicsDevice _device;

    internal VulkanDeviceInfo(GraphicsDevice device)
    {
        _device = device;
        GetInstanceProcAddr = (nint)vkGetInstanceProcAddr<PFN_vkGetInstanceProcAddr>(device.Adapter.Manager.VkInstance).Pointer;
        GetDeviceProcAddr = (nint)vkGetDeviceProcAddr<PFN_vkGetDeviceProcAddr>(device.VkDevice).Pointer;
    }

    /// <summary>
    /// Gets the <c>VkInstance</c>.
    /// </summary>
    public nint Instance => _device.Adapter.Manager.VkInstance.Value.Handle;

    /// <summary>
    /// Gets the <c>VkPhysicalDevice</c>.
    /// </summary>
    public nint PhysicalDevice => _device.Adapter.VkPhysicalDevice.Value.Handle;

    /// <summary>
    /// Gets the <c>VkDevice</c>.
    /// </summary>
    public nint Device => _device.VkDevice.Value.Handle;

    /// <summary>
    /// Gets the <c>VkQueue</c> to which the device submits all its commands, for graphics, compute and transfers. Vulkan does not allow two threads to use it at the same time.
    /// </summary>
    public nint GraphicsQueue => _device.VkQueue.Value.Handle;

    /// <summary>
    /// Gets the index of the family of the <see cref="GraphicsQueue"/>.
    /// </summary>
    public uint MainQueueFamilyIndex => _device.QueueFamilyIndex;

    /// <summary>
    /// Gets the address of <c>vkGetInstanceProcAddr</c>.
    /// </summary>
    public nint GetInstanceProcAddr { get; }

    /// <summary>
    /// Gets the address of <c>vkGetDeviceProcAddr</c>.
    /// </summary>
    public nint GetDeviceProcAddr { get; }

    /// <summary>
    /// Gets the version of Vulkan used by the library, as encoded by Vulkan. The device can support a newer one: see <see cref="GraphicsAdapter.ApiVersion"/>.
    /// </summary>
    public uint ApiVersion => GraphicsManager.VkApiVersion;

    /// <summary>
    /// Gets the layout, a <c>VkImageLayout</c>, that an image has between the command buffers. Other Vulkan code finds the image in this layout, and must give it back in the same one.
    /// </summary>
    /// <param name="texture">The texture.</param>
    /// <returns>The layout.</returns>
    /// <exception cref="ArgumentException">The texture is a staging one, which has no image.</exception>
    public uint GetVkImageLayout(Texture texture) => (uint)GetTracking(texture).RestingLayout;

    /// <summary>
    /// Gets how an image was created.
    /// </summary>
    /// <param name="texture">The texture.</param>
    /// <param name="vkFormat">The <c>VkFormat</c> of the image.</param>
    /// <param name="vkImageUsageFlags">The <c>VkImageUsageFlags</c> of the image.</param>
    /// <param name="vkImageTiling">The <c>VkImageTiling</c> of the image.</param>
    /// <exception cref="ArgumentException">The texture is a staging one, which has no image.</exception>
    public void GetVkImageCharacteristics(Texture texture, out uint vkFormat, out uint vkImageUsageFlags, out uint vkImageTiling)
    {
        GetTracking(texture);
        vkFormat = (uint)texture.VkFormat;
        vkImageUsageFlags = (uint)VkFormats.VdToVkTextureUsage(texture.Usage);
        vkImageTiling = (uint)VK_IMAGE_TILING_OPTIMAL;
    }

    private static TrackedImage GetTracking(Texture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        return texture.Tracking ?? throw new ArgumentException("A staging texture has no image.", nameof(texture));
    }
}
