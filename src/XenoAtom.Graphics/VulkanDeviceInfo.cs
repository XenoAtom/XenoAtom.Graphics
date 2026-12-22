// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Threading;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// The native Vulkan handles of a <see cref="GraphicsDevice"/>, for other Vulkan code. The device owns them.
/// </summary>
/// <remarks>All the members throw an <see cref="ObjectDisposedException"/> when the device is disposed, and can be used from any thread.</remarks>
public sealed unsafe class VulkanDeviceInfo
{
    private readonly GraphicsDevice _device;
    private readonly nint _getInstanceProcAddr;
    private readonly nint _getDeviceProcAddr;

    internal VulkanDeviceInfo(GraphicsDevice device)
    {
        _device = device;
        _getInstanceProcAddr = (nint)vkGetInstanceProcAddr<PFN_vkGetInstanceProcAddr>(device.Adapter.Manager.VkInstance).Pointer;
        _getDeviceProcAddr = (nint)vkGetDeviceProcAddr<PFN_vkGetDeviceProcAddr>(device.VkDevice).Pointer;
    }

    private GraphicsDevice AliveDevice
    {
        get
        {
            _device.ThrowIfDisposed();
            return _device;
        }
    }

    /// <summary>
    /// Gets the <c>VkInstance</c>.
    /// </summary>
    public nint Instance => AliveDevice.Adapter.Manager.VkInstance.Value.Handle;

    /// <summary>
    /// Gets the <c>VkPhysicalDevice</c>.
    /// </summary>
    public nint PhysicalDevice => AliveDevice.Adapter.VkPhysicalDevice.Value.Handle;

    /// <summary>
    /// Gets the <c>VkDevice</c>.
    /// </summary>
    public nint Device => AliveDevice.VkDevice.Value.Handle;

    /// <summary>
    /// Gets the <c>VkQueue</c> to which the device submits all its commands, for graphics, compute and transfers. Vulkan does not allow two threads to use it at the same time: use it only
    /// inside of <see cref="LockGraphicsQueue"/>.
    /// </summary>
    public nint GraphicsQueue => AliveDevice.VkQueue.Value.Handle;

    /// <summary>
    /// Keeps the device, in all the threads, from using the <see cref="GraphicsQueue"/>, so that other Vulkan code can call its functions.
    /// </summary>
    /// <returns>The scope of the lock, to be disposed by the same thread just after the native calls.</returns>
    /// <remarks>
    /// <para>Do not use the device nor its objects inside of the scope: another thread can have a lock that they need, and wait for this one. Do not wait for the GPU either.</para>
    /// <para>
    /// The device knows nothing of what is submitted here: <see cref="GraphicsDevice.WaitForIdle"/> and the disposal of the device wait for it, but not the tokens of the earlier submissions. The
    /// commands must respect <see cref="GetRestingImageLayout"/>, and their own memory barriers.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// using (device.VulkanInfo.LockGraphicsQueue())
    /// {
    ///     vkQueueSubmit2(queue, 1, &amp;submit, fence);
    /// }
    /// </code>
    /// </example>
    public Lock.Scope LockGraphicsQueue() => AliveDevice.QueueLock.EnterScope();

    /// <summary>
    /// Gets the index of the family of the <see cref="GraphicsQueue"/>.
    /// </summary>
    public uint MainQueueFamilyIndex => AliveDevice.QueueFamilyIndex;

    /// <summary>
    /// Gets the address of <c>vkGetInstanceProcAddr</c>.
    /// </summary>
    public nint GetInstanceProcAddr
    {
        get
        {
            _device.ThrowIfDisposed();
            return _getInstanceProcAddr;
        }
    }

    /// <summary>
    /// Gets the address of <c>vkGetDeviceProcAddr</c>.
    /// </summary>
    public nint GetDeviceProcAddr
    {
        get
        {
            _device.ThrowIfDisposed();
            return _getDeviceProcAddr;
        }
    }

    /// <summary>
    /// Gets the version of Vulkan used by the library, as encoded by Vulkan. The device can support a newer one: see <see cref="GraphicsAdapter.ApiVersion"/>.
    /// </summary>
    public uint ApiVersion
    {
        get
        {
            _device.ThrowIfDisposed();
            return GraphicsManager.VkApiVersion;
        }
    }

    /// <summary>
    /// Gets the layout, a <c>VkImageLayout</c>, that an image has between the submissions of the library. Other Vulkan code finds the image in this layout, and must give it back in the same one.
    /// </summary>
    /// <param name="texture">The texture.</param>
    /// <returns>The layout.</returns>
    /// <remarks>
    /// <para>A new image has no layout until the next submission after its creation: call <see cref="GraphicsDevice.Flush"/> before the native commands that use it.</para>
    /// <para>
    /// For an external texture and for an image of a swapchain, this is true only while the device has it, between the submission that acquires it and the one that releases it or its present.
    /// Outside, its layout is the one of its <see cref="ExternalTextureState"/>.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">The texture is a staging one, which has no image.</exception>
    /// <exception cref="GraphicsException">The texture belongs to another device.</exception>
    /// <exception cref="ObjectDisposedException">The texture or the device is disposed.</exception>
    public uint GetRestingImageLayout(Texture texture)
    {
        _device.ThrowIfCannotUse(texture);
        return (uint)(texture.Tracking ?? throw new ArgumentException("A staging texture has no image.", nameof(texture))).RestingLayout;
    }
}
