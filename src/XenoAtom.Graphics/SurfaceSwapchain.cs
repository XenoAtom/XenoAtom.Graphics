// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// The swapchain of a window: see <see cref="GraphicsDevice.CreateSwapchain"/>.
/// </summary>
/// <remarks>
/// <para>Its images have <see cref="TextureUsage.TransferSource"/> and <see cref="TextureUsage.TransferDestination"/> when the window system allows it.</para>
/// <para>
/// Vulkan says when a presented image is not used any more only with <c>VK_EXT_swapchain_maintenance1</c>, which is enabled when it is supported. Without it, the native objects are
/// destroyed when the queue has executed all that it had, which is what the other libraries do but is not guaranteed by the specification.
/// </para>
/// <para>
/// The disposal waits for the last frames, so that the window can have another swapchain. It then waits, as <see cref="GraphicsDevice.WaitForIdle"/>, for the earlier submissions.
/// </para>
/// <para>
/// The images that a <see cref="Swapchain.Resize"/> replaces are destroyed later, without waiting, once no command buffer uses them.
/// </para>
/// </remarks>
public sealed unsafe class SurfaceSwapchain : Swapchain
{
    private readonly SwapchainFunctions _functions;
    private readonly PixelFormat? _depthFormat;
    private readonly bool _colorSrgb;
    private readonly bool _preferBgraOrder;
    private readonly Surface? _surface;

    // The semaphores signaled by the acquisitions. One is free again when the submission that waits for it is completed.
    private readonly List<GraphicsSemaphore> _acquireSemaphores = new();
    private NativeSwapchain? _swapchain;

    // The previous ones, which may not be destroyed yet
    private readonly List<NativeSwapchain> _retiredSwapchains = new();
    private uint _requestedWidth;
    private uint _requestedHeight;
    private bool _syncToVerticalBlank;
    private bool _mustRecreate;

    internal SurfaceSwapchain(GraphicsDevice device, in SwapchainDescription description) : base(device)
    {
        _functions = new SwapchainFunctions(device);
        _syncToVerticalBlank = description.SyncToVerticalBlank;
        _colorSrgb = description.ColorSrgb;
        _preferBgraOrder = description.PreferBgraOrder;
        _depthFormat = description.DepthFormat;
        try
        {
            _surface = new Surface(device, _functions, VkSurfaceUtil.CreateSurface(device.Adapter.Manager, description.Source));
            _functions.vkGetPhysicalDeviceSurfaceSupportKHR.Invoke(device.Adapter.VkPhysicalDevice, device.QueueFamilyIndex, _surface.Handle, out var canPresent)
                .VkCheck("Unable to query the support of the surface.");
            if (!canPresent) throw new GraphicsException("The device cannot present to this surface.");
            Resize(description.Width, description.Height);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether an image is shown only when the display begins a new one. A change applies to the next image acquired.
    /// </summary>
    public bool SyncToVerticalBlank
    {
        get => _syncToVerticalBlank;
        set
        {
            _mustRecreate |= _syncToVerticalBlank != value;
            _syncToVerticalBlank = value;
        }
    }

    /// <inheritdoc />
    protected override SwapchainStatus AcquireCore(TimeSpan timeout, out SwapchainAcquisition acquisition)
    {
        acquisition = default;
        if (_mustRecreate && !TryCreateSwapchain()) return SwapchainStatus.OutOfDate;

        var semaphore = GetFreeSemaphore();
        uint imageIndex;
        var result = _functions.vkAcquireNextImageKHR.Invoke(Device.VkDevice, _swapchain!.Handle, Util.ToNanoseconds(timeout), semaphore.VkSemaphore, default, &imageIndex);
        var status = GetStatus(result, "Unable to acquire the next image of a swapchain.");
        if (status is SwapchainStatus.Success or SwapchainStatus.Suboptimal)
        {
            semaphore.SetSignaled(true);
            acquisition = new SwapchainAcquisition((int)imageIndex, semaphore);
        }
        return status;
    }

    /// <inheritdoc />
    protected override SemaphoreOperation? GetPresentSemaphore(int imageIndex) => _swapchain!.PresentSemaphores[imageIndex];

    /// <inheritdoc />
    protected override SwapchainStatus PresentCore(int imageIndex, SubmissionToken submission)
    {
        var native = _swapchain!;
        var swapchain = native.Handle;
        var index = (uint)imageIndex;
        var presentSemaphore = native.PresentSemaphores[imageIndex];
        var semaphore = presentSemaphore.VkSemaphore;
        var info = new VkPresentInfoKHR { waitSemaphoreCount = 1, pWaitSemaphores = &semaphore, swapchainCount = 1, pSwapchains = &swapchain, pImageIndices = &index };

        var fence = native.GetFreePresentFence(imageIndex);
        var fenceInfo = new VkSwapchainPresentFenceInfoEXT { swapchainCount = 1, pFences = &fence };
        if (fence != default) info.pNext = &fenceInfo;

        lock (Device.QueueLock)
        {
            Device.ThrowIfLost();
            presentSemaphore.ThrowIfSignalIsBlocked();
            var result = Device.IsFailing(NativeCall.QueuePresent) ? VK_ERROR_OUT_OF_HOST_MEMORY : _functions.vkQueuePresentKHR.Invoke(Device.VkQueue, info);

            // With the other errors, nothing is enqueued: the present can be tried again. When the device is lost, the semaphore and the fence may be in use.
            if (result is VK_SUCCESS or VK_SUBOPTIMAL_KHR or VK_ERROR_OUT_OF_DATE_KHR or VK_ERROR_SURFACE_LOST_KHR or VK_ERROR_DEVICE_LOST)
            {
                presentSemaphore.SetSignaled(false);
                native.SetPresented(imageIndex);
            }
            return GetStatus(result, "Unable to present an image.");
        }
    }

    /// <inheritdoc />
    protected override void ResizeCore(uint width, uint height)
    {
        _requestedWidth = width;
        _requestedHeight = height;
        TryCreateSwapchain();
    }

    /// <inheritdoc />
    protected override void DisposeCore()
    {
        // The window can have another swapchain as soon as this one is destroyed
        try
        {
            RetireSwapchain();
            WaitForRetiredSwapchains();
        }
        catch (GraphicsException)
        {
            // The objects that may still be in use are destroyed later, or with the device
        }
        foreach (var semaphore in _acquireSemaphores)
        {
            // Only a wait would say that the window system has signaled it
            if (semaphore.IsConsumed) semaphore.Dispose();
            else Device.DisposeWithDevice(semaphore);
        }
        _surface?.Dispose();
    }

    private SwapchainStatus GetStatus(VkResult result, string message)
    {
        switch (result)
        {
            case VK_SUBOPTIMAL_KHR: return SwapchainStatus.Suboptimal;
            case VK_TIMEOUT or VK_NOT_READY: return SwapchainStatus.Timeout;
            case VK_ERROR_OUT_OF_DATE_KHR: return SwapchainStatus.OutOfDate;
            case VK_ERROR_SURFACE_LOST_KHR: return SwapchainStatus.SurfaceLost;
            default:
                Device.CheckDeviceResult(result, message);
                return SwapchainStatus.Success;
        }
    }

    private GraphicsSemaphore GetFreeSemaphore()
    {
        foreach (var semaphore in _acquireSemaphores)
        {
            if (semaphore.IsFree) return semaphore;
        }
        var created = new GraphicsSemaphore(Device, new SemaphoreDescription(SemaphoreKind.Binary));
        _acquireSemaphores.Add(created);
        return created;
    }

    // Returns false when the window has no size
    private bool TryCreateSwapchain()
    {
        _mustRecreate = true;
        var physicalDevice = Device.Adapter.VkPhysicalDevice;
        _functions.vkGetPhysicalDeviceSurfaceCapabilitiesKHR.Invoke(physicalDevice, _surface!.Handle, out var capabilities).VkCheck("Unable to get the capabilities of a surface.");
        if (capabilities.maxImageExtent.width == 0 || capabilities.maxImageExtent.height == 0) return false;

        var (format, pixelFormat) = ChooseFormat();
        var maxImageCount = capabilities.maxImageCount == 0 ? uint.MaxValue : capabilities.maxImageCount;
        var extent = new VkExtent2D(
            Math.Clamp(_requestedWidth, capabilities.minImageExtent.width, capabilities.maxImageExtent.width),
            Math.Clamp(_requestedHeight, capabilities.minImageExtent.height, capabilities.maxImageExtent.height));
        var usage = TextureUsage.RenderTarget;
        if ((capabilities.supportedUsageFlags & VK_IMAGE_USAGE_TRANSFER_SRC_BIT) != 0) usage |= TextureUsage.TransferSource;
        if ((capabilities.supportedUsageFlags & VK_IMAGE_USAGE_TRANSFER_DST_BIT) != 0) usage |= TextureUsage.TransferDestination;

        var info = new VkSwapchainCreateInfoKHR
        {
            surface = _surface.Handle,
            presentMode = ChoosePresentMode(),
            imageFormat = format.format,
            imageColorSpace = format.colorSpace,
            imageExtent = extent,
            minImageCount = Math.Min(maxImageCount, capabilities.minImageCount + 1),
            imageArrayLayers = 1,
            imageUsage = VkFormats.VdToVkTextureUsage(usage, isExternal: true),
            imageSharingMode = VK_SHARING_MODE_EXCLUSIVE,
            preTransform = (capabilities.supportedTransforms & VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR) != 0 ? VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR : capabilities.currentTransform,
            compositeAlpha = ChooseCompositeAlpha(capabilities.supportedCompositeAlpha),

            // The hidden part of an image that is clipped cannot be read
            clipped = (usage & TextureUsage.TransferSource) == 0
        };

        if (_swapchain is null)
        {
            // An earlier creation has failed. The window cannot have a new swapchain that does not follow the old one, until the old one is destroyed.
            WaitForRetiredSwapchains();
        }
        else
        {
            info.oldSwapchain = _swapchain.Handle;
        }

        // From here, the old swapchain is retired, even when the creation fails: it must not be used any more
        RetireSwapchain();
        NativeSwapchain? swapchain = null;
        var textures = Array.Empty<Texture>();
        try
        {
            var handle = default(VkSwapchainKHR);
            var result = Device.IsFailing(NativeCall.CreateSwapchain) ? VK_ERROR_OUT_OF_HOST_MEMORY : _functions.vkCreateSwapchainKHR.Invoke(Device.VkDevice, &info, null, &handle);
            Device.CheckDeviceResult(result, "Unable to create a swapchain. The command buffers that use the images of the previous one must be reset or disposed before the next try.");
            swapchain = new NativeSwapchain(Device, _functions, _surface, handle);

            _functions.vkGetSwapchainImagesKHR.Invoke(Device.VkDevice, handle, out var count).VkCheck("Unable to get the images of a swapchain.");
            var images = new VkImage[count];
            _functions.vkGetSwapchainImagesKHR.Invoke(Device.VkDevice, handle, images).VkCheck("Unable to get the images of a swapchain.");
            swapchain.CreatePresentObjects((int)count);

            var description = TextureDescription.Texture2D(extent.width, extent.height, 1, 1, pixelFormat, usage);
            textures = Array.ConvertAll(images, image => new Texture(Device, description, image.Value.Handle));
            var presentState = new ExternalTextureState(TextureLayout.PresentSource);
            SetImages(Array.ConvertAll(textures, texture => new SwapchainImage(texture, presentState)), _depthFormat, swapchain);
        }
        catch
        {
            foreach (var texture in textures) texture.Dispose();
            swapchain?.Dispose();
            RemoveImages();
            throw;
        }
        _swapchain = swapchain;
        _mustRecreate = false;
        return true;
    }

    // Nothing presents with the current swapchain any more
    private void RetireSwapchain()
    {
        _retiredSwapchains.RemoveAll(swapchain => swapchain.IsDestroyed);
        if (_swapchain is null) return;
        _swapchain.Retire();
        _retiredSwapchains.Add(_swapchain);
        _swapchain = null;
    }

    // Destroys the previous swapchains, except the ones whose images are used by a command buffer
    private void WaitForRetiredSwapchains()
    {
        LastSubmission.Wait();
        foreach (var swapchain in _retiredSwapchains) swapchain.WaitForPresents();
        Device.Refresh();
    }

    private (VkSurfaceFormatKHR, PixelFormat) ChooseFormat()
    {
        var physicalDevice = Device.Adapter.VkPhysicalDevice;
        _functions.vkGetPhysicalDeviceSurfaceFormatsKHR.Invoke(physicalDevice, _surface!.Handle, out var count).VkCheck("Unable to get the formats of a surface.");
        var formats = new VkSurfaceFormatKHR[count];
        _functions.vkGetPhysicalDeviceSurfaceFormatsKHR.Invoke(physicalDevice, _surface.Handle, formats).VkCheck("Unable to get the formats of a surface.");

        var rgba = _colorSrgb ? PixelFormat.R8_G8_B8_A8_UNorm_SRgb : PixelFormat.R8_G8_B8_A8_UNorm;
        var bgra = _colorSrgb ? PixelFormat.B8_G8_R8_A8_UNorm_SRgb : PixelFormat.B8_G8_R8_A8_UNorm;
        foreach (var wanted in (ReadOnlySpan<PixelFormat>)(_preferBgraOrder ? [bgra, rgba] : [rgba, bgra]))
        {
            foreach (var format in formats)
            {
                if (format.format == VkFormats.VdToVkPixelFormat(wanted) && format.colorSpace == VK_COLOR_SPACE_SRGB_NONLINEAR_KHR) return (format, wanted);
            }
        }
        throw new GraphicsException($"The surface has no {(_colorSrgb ? "sRGB" : "UNorm")} format of 32 bits.");
    }

    private static VkCompositeAlphaFlagsKHR ChooseCompositeAlpha(VkCompositeAlphaFlagsKHR supported)
    {
        foreach (var alpha in (ReadOnlySpan<VkCompositeAlphaFlagsKHR>)[VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR, VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR, VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR])
        {
            if ((supported & alpha) != 0) return alpha;
        }
        return VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR;
    }

    private VkPresentModeKHR ChoosePresentMode()
    {
        var physicalDevice = Device.Adapter.VkPhysicalDevice;
        _functions.vkGetPhysicalDeviceSurfacePresentModesKHR.Invoke(physicalDevice, _surface!.Handle, out var count).VkCheck("Unable to get the present modes of a surface.");
        var modes = new VkPresentModeKHR[count];
        _functions.vkGetPhysicalDeviceSurfacePresentModesKHR.Invoke(physicalDevice, _surface.Handle, modes).VkCheck("Unable to get the present modes of a surface.");

        // Always supported, and the only one that never shows a part of two images
        if (_syncToVerticalBlank) return VK_PRESENT_MODE_FIFO_KHR;
        ReadOnlySpan<VkPresentModeKHR> wantedModes = [VK_PRESENT_MODE_MAILBOX_KHR, VK_PRESENT_MODE_IMMEDIATE_KHR];
        foreach (var mode in wantedModes)
        {
            if (modes.Contains(mode)) return mode;
        }
        return VK_PRESENT_MODE_FIFO_KHR;
    }

    /// <summary>
    /// The surface, which must live longer than its native swapchains.
    /// </summary>
    private sealed class Surface(GraphicsDevice device, SwapchainFunctions functions, VkSurfaceKHR handle) : GraphicsObject
    {
        public readonly VkSurfaceKHR Handle = handle;

        internal override void Destroy() => functions.vkDestroySurfaceKHR.Invoke(device.Adapter.Manager.VkInstance, Handle, null);
    }

    /// <summary>
    /// A native swapchain, with the objects that its presents use. It is disposed when its images are destroyed.
    /// </summary>
    private sealed class NativeSwapchain : IDisposable, IDeferredDisposal
    {
        private readonly GraphicsDevice _device;
        private readonly SwapchainFunctions _functions;
        private readonly Surface _surface;

        // They tell when a present does not use its semaphore any more. Empty without VK_EXT_swapchain_maintenance1.
        private VkFence[] _presentFences = [];
        private bool[] _isPresented = [];

        // Without fences: what the queue must have executed
        private ulong _marker;

        // Taken by a wait, and by the destruction in another thread
        private readonly Lock _lock = new();

        public NativeSwapchain(GraphicsDevice device, SwapchainFunctions functions, Surface surface, VkSwapchainKHR handle)
        {
            _device = device;
            _functions = functions;
            _surface = surface;
            Handle = handle;
            surface.AddReference();
        }

        public readonly VkSwapchainKHR Handle;
        public GraphicsSemaphore[] PresentSemaphores = [];

        public bool IsDestroyed { get; private set; }

        public void CreatePresentObjects(int count)
        {
            PresentSemaphores = new GraphicsSemaphore[count];
            for (var i = 0; i < count; i++) PresentSemaphores[i] = new GraphicsSemaphore(_device, new SemaphoreDescription(SemaphoreKind.Binary));
            _isPresented = new bool[count];
            if (!_device.UsesPresentFences) return;

            _presentFences = new VkFence[count];
            for (var i = 0; i < count; i++)
            {
                vkCreateFence(_device.VkDevice, new VkFenceCreateInfo(), null, out var fence).VkCheck("Unable to create a fence.");
                _presentFences[i] = fence;
            }
        }

        public VkFence GetFreePresentFence(int imageIndex)
        {
            if (_presentFences.Length == 0) return default;
            var fence = _presentFences[imageIndex];
            if (_isPresented[imageIndex])
            {
                // The image was acquired again since its last present, which is over or about to be
                _device.CheckDeviceResult(vkWaitForFences(_device.VkDevice, 1, &fence, true, ulong.MaxValue), "Unable to wait for the last present of an image.");
                vkResetFences(_device.VkDevice, 1, &fence).VkCheck("Unable to reset a fence.");
                _isPresented[imageIndex] = false;
            }
            return fence;
        }

        public void SetPresented(int imageIndex) => _isPresented[imageIndex] = true;

        /// <summary>
        /// Must be called after the last present. The end of the submissions that follow does not matter.
        /// </summary>
        public void Retire()
        {
            if (_presentFences.Length == 0 && _marker == 0 && IsPresented) _marker = _device.TrySubmitMarker();
        }

        /// <summary>
        /// Waits for the presents of a retired swapchain. If it fails, the objects are destroyed later.
        /// </summary>
        public void WaitForPresents()
        {
            lock (_lock)
            {
                if (IsDestroyed || !IsPresented) return;
                if (_marker != 0) _device.Wait(_marker, ulong.MaxValue);
                for (var i = 0; i < _presentFences.Length; i++)
                {
                    var fence = _presentFences[i];
                    if (_isPresented[i]) _device.IsSuccess(vkWaitForFences(_device.VkDevice, 1, &fence, true, ulong.MaxValue));
                }
            }
        }

        public void Dispose()
        {
            if (!TryDispose()) _device.DisposeLater(this);
        }

        public bool TryDispose()
        {
            // A thread that waits tries again after its wait
            if (!_lock.TryEnter()) return false;
            try
            {
                if (!AreCompleted()) return false;

                // An element is null when the creation has failed
                foreach (var fence in _presentFences) vkDestroyFence(_device.VkDevice, fence, null);
                foreach (var semaphore in PresentSemaphores) semaphore?.Dispose();
                _functions.vkDestroySwapchainKHR.Invoke(_device.VkDevice, Handle, null);
                _surface.ReleaseReference();
                IsDestroyed = true;
                return true;
            }
            finally
            {
                _lock.Exit();
            }
        }

        private bool IsPresented => Array.IndexOf(_isPresented, true) >= 0;

        private bool AreCompleted()
        {
            if (_device.IsIdleForDispose || !IsPresented) return true;
            if (_device.IsFailing(NativeCall.WaitForPresents)) return false;
            if (_presentFences.Length == 0) return _marker != 0 && _device.IsMarkerCompleted(_marker);
            for (var i = 0; i < _presentFences.Length; i++)
            {
                if (_isPresented[i] && !_device.IsSuccess(vkGetFenceStatus(_device.VkDevice, _presentFences[i]))) return false;
            }
            return true;
        }
    }

    private sealed class SwapchainFunctions
    {
        public readonly PFN_vkGetPhysicalDeviceSurfaceSupportKHR vkGetPhysicalDeviceSurfaceSupportKHR;
        public readonly PFN_vkGetPhysicalDeviceSurfaceCapabilitiesKHR vkGetPhysicalDeviceSurfaceCapabilitiesKHR;
        public readonly PFN_vkGetPhysicalDeviceSurfaceFormatsKHR vkGetPhysicalDeviceSurfaceFormatsKHR;
        public readonly PFN_vkGetPhysicalDeviceSurfacePresentModesKHR vkGetPhysicalDeviceSurfacePresentModesKHR;
        public readonly PFN_vkDestroySurfaceKHR vkDestroySurfaceKHR;
        public readonly PFN_vkCreateSwapchainKHR vkCreateSwapchainKHR;
        public readonly PFN_vkDestroySwapchainKHR vkDestroySwapchainKHR;
        public readonly PFN_vkGetSwapchainImagesKHR vkGetSwapchainImagesKHR;
        public readonly PFN_vkAcquireNextImageKHR vkAcquireNextImageKHR;
        public readonly PFN_vkQueuePresentKHR vkQueuePresentKHR;

        public SwapchainFunctions(GraphicsDevice device)
        {
            var instance = device.Adapter.Manager.VkInstance;
            vkGetPhysicalDeviceSurfaceSupportKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceSupportKHR>(instance);
            vkGetPhysicalDeviceSurfaceCapabilitiesKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceCapabilitiesKHR>(instance);
            vkGetPhysicalDeviceSurfaceFormatsKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceFormatsKHR>(instance);
            vkGetPhysicalDeviceSurfacePresentModesKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfacePresentModesKHR>(instance);
            vkDestroySurfaceKHR = vkGetInstanceProcAddr<PFN_vkDestroySurfaceKHR>(instance);
            vkCreateSwapchainKHR = vkGetDeviceProcAddr<PFN_vkCreateSwapchainKHR>(device.VkDevice);
            vkDestroySwapchainKHR = vkGetDeviceProcAddr<PFN_vkDestroySwapchainKHR>(device.VkDevice);
            vkGetSwapchainImagesKHR = vkGetDeviceProcAddr<PFN_vkGetSwapchainImagesKHR>(device.VkDevice);
            vkAcquireNextImageKHR = vkGetDeviceProcAddr<PFN_vkAcquireNextImageKHR>(device.VkDevice);
            vkQueuePresentKHR = vkGetDeviceProcAddr<PFN_vkQueuePresentKHR>(device.VkDevice);
        }
    }
}
