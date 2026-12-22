// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Linq;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// The swapchain of a window, with <c>VK_KHR_swapchain</c>.
/// </summary>
internal sealed unsafe class VkSwapchain : Swapchain
{
    private readonly PFN_vkGetPhysicalDeviceSurfaceCapabilitiesKHR _vkGetPhysicalDeviceSurfaceCapabilitiesKHR;
    private readonly PFN_vkGetPhysicalDeviceSurfaceFormatsKHR _vkGetPhysicalDeviceSurfaceFormatsKHR;
    private readonly PFN_vkGetPhysicalDeviceSurfacePresentModesKHR _vkGetPhysicalDeviceSurfacePresentModesKHR;
    private readonly PFN_vkDestroySurfaceKHR _vkDestroySurfaceKHR;
    private readonly PFN_vkCreateSwapchainKHR _vkCreateSwapchainKHR;
    private readonly PFN_vkDestroySwapchainKHR _vkDestroySwapchainKHR;
    private readonly PFN_vkGetSwapchainImagesKHR _vkGetSwapchainImagesKHR;
    private readonly PFN_vkAcquireNextImageKHR _vkAcquireNextImageKHR;
    private readonly PFN_vkQueuePresentKHR _vkQueuePresentKHR;

    private readonly VkSurfaceKHR _surface;
    private readonly VkFence _imageAvailable;
    private readonly PixelFormat? _depthFormat;
    private readonly bool _colorSrgb;
    private readonly bool _preferBgraOrder;

    private VkSwapchainKHR _swapchain;
    private Texture[] _images = [];
    private Framebuffer[] _framebuffers = [];
    private bool[] _isInitialized = [];
    private Texture? _depth;
    private uint _imageIndex;
    private uint _width;
    private uint _height;
    private bool _syncToVerticalBlank;
    private bool _isOutdated;

    public VkSwapchain(GraphicsDevice device, in SwapchainDescription description) : base(device)
    {
        if ((device.Features & GraphicsFeatures.Presentation) == 0) throw new GraphicsException("A swapchain requires GraphicsFeatures.Presentation.");

        _syncToVerticalBlank = description.SyncToVerticalBlank;
        _colorSrgb = description.ColorSrgb;
        _preferBgraOrder = description.PreferBgraOrder;
        _depthFormat = description.DepthFormat;
        _width = description.Width;
        _height = description.Height;

        var instance = device.Adapter.Manager.VkInstance;
        var vkGetPhysicalDeviceSurfaceSupportKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceSupportKHR>(instance);
        _vkGetPhysicalDeviceSurfaceCapabilitiesKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceCapabilitiesKHR>(instance);
        _vkGetPhysicalDeviceSurfaceFormatsKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceFormatsKHR>(instance);
        _vkGetPhysicalDeviceSurfacePresentModesKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfacePresentModesKHR>(instance);
        _vkDestroySurfaceKHR = vkGetInstanceProcAddr<PFN_vkDestroySurfaceKHR>(instance);
        _vkCreateSwapchainKHR = vkGetDeviceProcAddr<PFN_vkCreateSwapchainKHR>(device.VkDevice);
        _vkDestroySwapchainKHR = vkGetDeviceProcAddr<PFN_vkDestroySwapchainKHR>(device.VkDevice);
        _vkGetSwapchainImagesKHR = vkGetDeviceProcAddr<PFN_vkGetSwapchainImagesKHR>(device.VkDevice);
        _vkAcquireNextImageKHR = vkGetDeviceProcAddr<PFN_vkAcquireNextImageKHR>(device.VkDevice);
        _vkQueuePresentKHR = vkGetDeviceProcAddr<PFN_vkQueuePresentKHR>(device.VkDevice);

        _surface = VkSurfaceUtil.CreateSurface(device.Adapter.Manager, description.Source);
        try
        {
            vkGetPhysicalDeviceSurfaceSupportKHR.Invoke(device.Adapter.VkPhysicalDevice, device.QueueFamilyIndex, _surface, out var canPresent)
                .VkCheck("Unable to query the support of the surface.");
            if (!canPresent) throw new GraphicsException("The device cannot present to this surface.");

            vkCreateFence(device.VkDevice, new VkFenceCreateInfo(), null, out _imageAvailable).VkCheck("Unable to create a fence.");
            CreateSwapchain();
            AcquireNextImage();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public override Framebuffer Framebuffer => _framebuffers[_imageIndex];

    public override bool SyncToVerticalBlank
    {
        get => _syncToVerticalBlank;
        set
        {
            _isOutdated |= _syncToVerticalBlank != value;
            _syncToVerticalBlank = value;
        }
    }

    public override void Resize(uint width, uint height)
    {
        ThrowIfDisposed();
        _width = width;
        _height = height;
        if (CreateSwapchain()) AcquireNextImage();
    }

    public override void SwapBuffers()
    {
        ThrowIfDisposed();
        Device.Flush();

        var swapchain = _swapchain;
        var imageIndex = _imageIndex;
        var info = new VkPresentInfoKHR { swapchainCount = 1, pSwapchains = &swapchain, pImageIndices = &imageIndex };
        VkResult result;
        lock (Device.QueueLock)
        {
            result = _vkQueuePresentKHR.Invoke(Device.VkQueue, info);
        }
        if (result != VK_ERROR_OUT_OF_DATE_KHR && result != VK_SUBOPTIMAL_KHR) Device.CheckDeviceResult(result, "Unable to present an image.");

        if (_isOutdated) CreateSwapchain();
        AcquireNextImage();
    }

    private protected override void SetNativeName(string name) => Device.SetNativeName(VK_OBJECT_TYPE_SWAPCHAIN_KHR, _swapchain.Value.Handle, name);

    internal override void DestroyNative()
    {
        DestroyImages();
        if (_swapchain != default) _vkDestroySwapchainKHR.Invoke(Device.VkDevice, _swapchain, null);
        if (_imageAvailable != default) vkDestroyFence(Device.VkDevice, _imageAvailable, null);
        _vkDestroySurfaceKHR.Invoke(Device.Adapter.Manager.VkInstance, _surface, null);
    }

    private void AcquireNextImage()
    {
        while (true)
        {
            uint imageIndex;
            var result = _vkAcquireNextImageKHR.Invoke(Device.VkDevice, _swapchain, ulong.MaxValue, default, _imageAvailable, &imageIndex);
            if (result == VK_ERROR_OUT_OF_DATE_KHR)
            {
                // The window has no size: there is nothing to present to until the next resize
                if (!CreateSwapchain()) return;
                continue;
            }
            if (result != VK_SUBOPTIMAL_KHR) Device.CheckDeviceResult(result, "Unable to acquire the next image of a swapchain.");

            _isOutdated |= result == VK_SUBOPTIMAL_KHR;
            var fence = _imageAvailable;
            Device.CheckDeviceResult(vkWaitForFences(Device.VkDevice, 1, &fence, true, ulong.MaxValue), "Unable to wait for the next image of a swapchain.");
            vkResetFences(Device.VkDevice, 1, &fence).VkCheck("Unable to reset a fence.");

            _imageIndex = imageIndex;
            if (!_isInitialized[imageIndex])
            {
                Device.InitializeTexture(_images[imageIndex]);
                _isInitialized[imageIndex] = true;
            }
            return;
        }
    }

    // Returns false when the window has no size
    private bool CreateSwapchain()
    {
        var physicalDevice = Device.Adapter.VkPhysicalDevice;
        _vkGetPhysicalDeviceSurfaceCapabilitiesKHR.Invoke(physicalDevice, _surface, out var capabilities).VkCheck("Unable to get the capabilities of a surface.");
        if (capabilities.maxImageExtent.width == 0 || capabilities.maxImageExtent.height == 0) return false;

        var format = ChooseFormat();
        var maxImageCount = capabilities.maxImageCount == 0 ? uint.MaxValue : capabilities.maxImageCount;
        var extent = new VkExtent2D(
            Math.Clamp(_width, capabilities.minImageExtent.width, capabilities.maxImageExtent.width),
            Math.Clamp(_height, capabilities.minImageExtent.height, capabilities.maxImageExtent.height));

        if (_swapchain != default)
        {
            Device.WaitForIdle();
            lock (Device.QueueLock) vkQueueWaitIdle(Device.VkQueue);
        }

        var info = new VkSwapchainCreateInfoKHR
        {
            surface = _surface,
            presentMode = ChoosePresentMode(),
            imageFormat = format.format,
            imageColorSpace = format.colorSpace,
            imageExtent = extent,
            minImageCount = Math.Min(maxImageCount, capabilities.minImageCount + 1),
            imageArrayLayers = 1,
            imageUsage = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_TRANSFER_DST_BIT,
            imageSharingMode = VK_SHARING_MODE_EXCLUSIVE,
            preTransform = VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR,
            compositeAlpha = VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR,
            clipped = true,
            oldSwapchain = _swapchain
        };
        VkSwapchainKHR swapchain;
        _vkCreateSwapchainKHR.Invoke(Device.VkDevice, &info, null, &swapchain).VkCheck("Unable to create a swapchain.");

        DestroyImages();
        if (_swapchain != default) _vkDestroySwapchainKHR.Invoke(Device.VkDevice, _swapchain, null);
        _swapchain = swapchain;
        _isOutdated = false;
        CreateImages(format.format, extent);
        return true;
    }

    private void CreateImages(VkFormat format, VkExtent2D extent)
    {
        _vkGetSwapchainImagesKHR.Invoke(Device.VkDevice, _swapchain, out var count).VkCheck("Unable to get the images of a swapchain.");
        var images = new VkImage[count];
        _vkGetSwapchainImagesKHR.Invoke(Device.VkDevice, _swapchain, images).VkCheck("Unable to get the images of a swapchain.");

        if (_depthFormat is { } depthFormat)
        {
            _depth = new Texture(Device, TextureDescription.Texture2D(extent.width, extent.height, 1, 1, depthFormat, TextureUsage.DepthStencil));
        }
        _images = Array.ConvertAll(images, image => new Texture(Device, image, format, extent.width, extent.height, VK_IMAGE_LAYOUT_PRESENT_SRC_KHR));
        _framebuffers = Array.ConvertAll(_images, image => new Framebuffer(Device, new FramebufferDescription(_depth, image)));
        _isInitialized = new bool[count];
        _imageIndex = 0;
    }

    private void DestroyImages()
    {
        foreach (var framebuffer in _framebuffers) framebuffer.Dispose();
        foreach (var image in _images) image.Dispose();
        _depth?.Dispose();
        _framebuffers = [];
        _images = [];
        _depth = null;
    }

    private VkSurfaceFormatKHR ChooseFormat()
    {
        var physicalDevice = Device.Adapter.VkPhysicalDevice;
        _vkGetPhysicalDeviceSurfaceFormatsKHR.Invoke(physicalDevice, _surface, out var count).VkCheck("Unable to get the formats of a surface.");
        var formats = new VkSurfaceFormatKHR[count];
        _vkGetPhysicalDeviceSurfaceFormatsKHR.Invoke(physicalDevice, _surface, formats).VkCheck("Unable to get the formats of a surface.");

        var desired = _colorSrgb
            ? _preferBgraOrder ? VK_FORMAT_B8G8R8A8_SRGB : VK_FORMAT_R8G8B8A8_SRGB
            : _preferBgraOrder ? VK_FORMAT_B8G8R8A8_UNORM : VK_FORMAT_R8G8B8A8_UNORM;
        var other = _colorSrgb
            ? _preferBgraOrder ? VK_FORMAT_R8G8B8A8_SRGB : VK_FORMAT_B8G8R8A8_SRGB
            : _preferBgraOrder ? VK_FORMAT_R8G8B8A8_UNORM : VK_FORMAT_B8G8R8A8_UNORM;
        foreach (var wanted in (ReadOnlySpan<VkFormat>)[desired, other])
        {
            foreach (var format in formats)
            {
                if (format.format == wanted && format.colorSpace == VK_COLOR_SPACE_SRGB_NONLINEAR_KHR) return format;
            }
        }
        throw new GraphicsException($"The surface has no {(_colorSrgb ? "sRGB" : "UNorm")} format of 32 bits.");
    }

    private VkPresentModeKHR ChoosePresentMode()
    {
        var physicalDevice = Device.Adapter.VkPhysicalDevice;
        _vkGetPhysicalDeviceSurfacePresentModesKHR.Invoke(physicalDevice, _surface, out var count).VkCheck("Unable to get the present modes of a surface.");
        var modes = new VkPresentModeKHR[count];
        _vkGetPhysicalDeviceSurfacePresentModesKHR.Invoke(physicalDevice, _surface, modes).VkCheck("Unable to get the present modes of a surface.");

        ReadOnlySpan<VkPresentModeKHR> wantedModes = _syncToVerticalBlank ? [VK_PRESENT_MODE_FIFO_RELAXED_KHR] : [VK_PRESENT_MODE_MAILBOX_KHR, VK_PRESENT_MODE_IMMEDIATE_KHR];
        foreach (var mode in wantedModes)
        {
            if (modes.Contains(mode)) return mode;
        }
        return VK_PRESENT_MODE_FIFO_KHR;
    }
}
