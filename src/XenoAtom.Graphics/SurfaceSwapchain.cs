// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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
/// Vulkan says when a presented image is not used any more only with <c>VK_EXT_swapchain_maintenance1</c> or <c>VK_KHR_swapchain_maintenance1</c>, which is enabled when it is supported. Without it, the native objects are
/// destroyed when the queue has executed all that it had, which is what the other libraries do but is not guaranteed by the specification.
/// </para>
/// <para>
/// The disposal waits for the last frames, and for the submissions before them: the window can then be destroyed, or have another swapchain. If the wait fails or if the device is lost, this is true
/// only after the disposal of the device: <see cref="IsWindowInUse"/> says it. The images that a <see cref="Swapchain.Resize"/> replaces are destroyed by a later call to this object, without waiting.
/// </para>
/// <para>
/// The command buffers do not keep the images when they are replaced or when this object is disposed. The ones that use them cannot be submitted any more, and the next command of a recording that uses
/// them throws an <see cref="ObjectDisposedException"/>. The images are replaced by a <see cref="Swapchain.Resize"/> to a size that is not empty, and by the <see cref="Swapchain.Acquire()"/> that
/// follows a change of <see cref="SyncToVerticalBlank"/> or <see cref="PreferredFormat"/>.
/// </para>
/// <para>
/// During a call that replaces the images and during the disposal, no other thread can use a command buffer whose current recording uses one of them, even for a command that has nothing to do with them.
/// </para>
/// <para>
/// On Windows, the driver can send messages to the window during the calls to this object: make them in the thread of the window, or be sure that this thread is not waiting for the one that makes them.
/// This is also true for the disposal of the device while <see cref="IsWindowInUse"/> is <c>true</c>.
/// </para>
/// </remarks>
public sealed unsafe class SurfaceSwapchain : Swapchain
{
    private readonly SwapchainFunctions _functions;
    private readonly PixelFormat? _depthFormat;
    private readonly bool _colorSrgb;
    private readonly bool _preferBgraOrder;
    private readonly Surface? _surface;
    private readonly MetalLayerSwapchainSource? _metalLayer;

    // The semaphores signaled by the acquisitions. One is free again when the submission that waits for it is completed.
    private readonly List<GraphicsSemaphore> _acquireSemaphores = new();
    private NativeSwapchain? _swapchain;

    // The previous ones, until the GPU and the window system have finished with them
    private readonly List<NativeSwapchain> _retiredSwapchains = new();
    private readonly PresentTimingRingBuffer? _timingHistory;
    private ulong _nextPresentId;
    private ulong _lastPresentId;
    private uint _requestedWidth;
    private uint _requestedHeight;
    private bool _syncToVerticalBlank;
    private bool _mustRecreate;
    private SwapchainFormat? _preferredFormat;
    private (SwapchainFormat Format, VkHdrMetadataEXT Value)? _hdrMetadata;

    internal SurfaceSwapchain(GraphicsDevice device, in SwapchainDescription description) : base(device)
    {
        _functions = new SwapchainFunctions(device);
        if (device.HasPresentTimingExt || device.HasGoogleDisplayTiming) _timingHistory = new PresentTimingRingBuffer(64);
        _syncToVerticalBlank = description.SyncToVerticalBlank;
        _colorSrgb = description.ColorSrgb;
        _preferredFormat = description.PreferredFormat;
        _preferBgraOrder = description.PreferBgraOrder;
        _depthFormat = description.DepthFormat;
        _metalLayer = description.Source as MetalLayerSwapchainSource;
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
    /// <remarks>After a change, the next <see cref="Swapchain.Acquire()"/> replaces the images, with the same rules for the other threads as a <see cref="Swapchain.Resize"/>.</remarks>
    public bool SyncToVerticalBlank
    {
        get => _syncToVerticalBlank;
        set
        {
            _mustRecreate |= _syncToVerticalBlank != value;
            _syncToVerticalBlank = value;
        }
    }

    /// <summary>
    /// Gets or sets the exact image and render format to try first. A change replaces the images on the next acquire or resize.
    /// </summary>
    /// <remarks>
    /// A null or unavailable pair selects the original sRGB path, including <see cref="SwapchainDescription.ColorSrgb"/>.
    /// Resize even at the same size to recheck the same preference after a screen change. Use the swapchain thread.
    /// </remarks>
    public SwapchainFormat? PreferredFormat
    {
        get => _preferredFormat;
        set
        {
            _mustRecreate |= _preferredFormat != value;
            _preferredFormat = value;
        }
    }

    /// <summary>
    /// Gets the native pair in use, or null without images. Read on the swapchain thread after acquiring a frame.
    /// Compare with a non-null <see cref="PreferredFormat"/> to detect fallback. The render view in <see cref="Swapchain.OutputDescription"/> may differ.
    /// </summary>
    public SwapchainFormat? ActiveFormat => _swapchain?.Format;

    /// <summary>Sets static HDR metadata on the swapchain thread. The same format keeps it across resizes.</summary>
    /// <remarks>
    /// On KosmicKrisp, set it before <see cref="Swapchain.Acquire()"/> for the frame. After changing <see cref="PreferredFormat"/>,
    /// call <see cref="Swapchain.Resize"/> first to apply the new pair. Metadata changes the scale of <see cref="SwapchainColorSpace.ScRgb"/>.
    /// </remarks>
    /// <param name="metadata">The mastering display and content light levels.</param>
    /// <returns>False without an active HDR pair or <c>VK_EXT_hdr_metadata</c>. True means the driver received it, not that the screen used it.</returns>
    /// <exception cref="ArgumentException">A chromaticity or luminance is invalid.</exception>
    /// <exception cref="ObjectDisposedException">The swapchain is disposed.</exception>
    public bool TrySetHdrMetadata(in HdrMetadata metadata)
    {
        ThrowIfDisposed();
        if (_functions.vkSetHdrMetadataEXT.IsNull || _swapchain is null ||
            _swapchain.Format.ColorSpace is not (SwapchainColorSpace.ScRgb or SwapchainColorSpace.Rec2020Pq or SwapchainColorSpace.Rec2020Hlg)) return false;

        var value = metadata.ToVulkan();
        _swapchain.SetHdrMetadata(value);
        _hdrMetadata = (_swapchain.Format, value);
        return true;
    }

    /// <summary>
    /// Gets the identifier assigned to the last successful <see cref="Swapchain.Present"/>, or <c>0</c> before any present.
    /// Read on the swapchain thread.
    /// </summary>
    /// <remarks>
    /// The identifier increases monotonically across resizes for the lifetime of this swapchain and matches <see cref="PresentTiming.PresentId"/>.
    /// </remarks>
    public ulong LastPresentId => _lastPresentId;

    /// <summary>
    /// Gets the display event reported by <see cref="ReadPresentTimings"/> for the active swapchain, or <see cref="PresentStage.None"/>
    /// when presentation timing is disabled or not supported by the device or surface. Read on the swapchain thread.
    /// </summary>
    public PresentStage TimingStage => _swapchain?.TimingStage ?? PresentStage.None;

    /// <summary>
    /// Copies completed presentation timings that have not been read yet into <paramref name="destination"/> without waiting,
    /// and returns the number of entries written. Call on the swapchain thread.
    /// </summary>
    /// <remarks>
    /// Timestamps are converted to the clock of <see cref="Stopwatch.GetTimestamp"/>; samples that cannot be converted or that have no
    /// display timestamp are omitted. Unread samples are kept in a bounded buffer that discards the oldest entries when full.
    /// </remarks>
    /// <param name="destination">The span to receive unread timing samples in ascending presentation order.</param>
    /// <returns>The number of entries written to <paramref name="destination"/>.</returns>
    /// <exception cref="ObjectDisposedException">The swapchain is disposed.</exception>
    public int ReadPresentTimings(Span<PresentTiming> destination)
    {
        ThrowIfDisposed();
        if (_timingHistory is null) return 0;
        DrainAllTimings();
        return _timingHistory.Drain(destination);
    }

    /// <summary>
    /// Gets a value indicating whether the window is still used by Vulkan: it cannot be destroyed, nor have another swapchain. After the disposal of this object, it is <c>true</c> only if
    /// something failed: dispose the device before the window. It can be read by any thread, also after the disposal.
    /// </summary>
    public bool IsWindowInUse => _surface is { IsDestroyed: false };

    /// <inheritdoc />
    protected override SwapchainStatus AcquireCore(TimeSpan timeout, out SwapchainAcquisition acquisition)
    {
        acquisition = default;
        DestroyRetiredSwapchains();
        if (_mustRecreate && !TryCreateSwapchain()) return SwapchainStatus.OutOfDate;

        var semaphore = GetFreeSemaphore();
        uint imageIndex;
        var result = _functions.vkAcquireNextImageKHR.Invoke(Device.VkDevice, _swapchain!.Handle, Util.ToNanoseconds(timeout), semaphore.VkSemaphore, default, &imageIndex);
        var status = GetStatus(result, "Unable to acquire the next image of a swapchain.");
        if (status is SwapchainStatus.Success or SwapchainStatus.Suboptimal)
        {
            semaphore.SetSignaled(true);
            acquisition = new SwapchainAcquisition((int)imageIndex, semaphore) { IsContentKept = true };
        }
        return status;
    }

    /// <inheritdoc />
    protected override SemaphoreOperation? GetPresentSemaphore(int imageIndex) => _swapchain!.PresentSemaphores[imageIndex];

    /// <inheritdoc />
    protected override SwapchainStatus PresentCore(int imageIndex, SubmissionToken submission)
    {
        var native = _swapchain!;
        DrainAllTimings();

        var swapchain = native.Handle;
        var index = (uint)imageIndex;
        var presentSemaphore = native.PresentSemaphores[imageIndex];
        var semaphore = presentSemaphore.VkSemaphore;
        var info = new VkPresentInfoKHR { waitSemaphoreCount = 1, pWaitSemaphores = &semaphore, swapchainCount = 1, pSwapchains = &swapchain, pImageIndices = &index };

        var fence = native.GetFreePresentFence(imageIndex);
        var fenceInfo = new VkSwapchainPresentFenceInfoEXT { swapchainCount = 1, pFences = &fence };
        void* baseNext = fence != default ? &fenceInfo : null;

        var nextPresentId = _nextPresentId + 1;
        var presentId2Info = new VkPresentId2KHR { swapchainCount = 1, pPresentIds = &nextPresentId };
        var timingInfo = new VkPresentTimingInfoEXT { timeDomainId = native.TimeDomainId, presentStageQueries = native.VkStage };
        var timingsInfo = new VkPresentTimingsInfoEXT { swapchainCount = 1, pTimingInfos = &timingInfo };
        var googleTime = new VkPresentTimeGOOGLE { presentID = (uint)nextPresentId, desiredPresentTime = 0 };
        var googleTimesInfo = new VkPresentTimesInfoGOOGLE { swapchainCount = 1, pTimes = &googleTime };

        var queryExtTiming = false;
        if (native.TimingBackend == PresentTimingBackend.Ext)
        {
            presentId2Info.pNext = baseNext;
            if (native.TryReserveTimingSlot())
            {
                queryExtTiming = true;
                timingsInfo.pNext = &presentId2Info;
                info.pNext = &timingsInfo;
            }
            else
            {
                // The swapchain's internal timing queue is full of uncompleted presents: present without querying timing
                // rather than risking VK_ERROR_PRESENT_TIMING_QUEUE_FULL_EXT (which releases the image and consumes the semaphore).
                info.pNext = &presentId2Info;
            }
        }
        else if (native.TimingBackend == PresentTimingBackend.Google)
        {
            googleTimesInfo.pNext = baseNext;
            info.pNext = &googleTimesInfo;
        }
        else
        {
            info.pNext = baseNext;
        }

        lock (Device.QueueLock)
        {
            Device.ThrowIfLost();
            presentSemaphore.ThrowIfSignalIsBlocked();
            VkResult result;
            if (Device.IsFailing(NativeCall.QueuePresent))
            {
                result = VK_ERROR_OUT_OF_HOST_MEMORY;
            }
            else
            {
                _nextPresentId = nextPresentId;
                result = _functions.vkQueuePresentKHR.Invoke(Device.VkQueue, info);
            }

            if (result is VK_SUCCESS or VK_SUBOPTIMAL_KHR)
            {
                _lastPresentId = nextPresentId;
                if (queryExtTiming) native.OnTimingQueryEnqueued();
            }

            // With the other errors, nothing is enqueued: the present can be tried again. When the device is lost or the
            // timing queue overflows, the semaphore wait and image release are already enqueued.
            if (result is VK_SUCCESS or VK_SUBOPTIMAL_KHR or VK_ERROR_OUT_OF_DATE_KHR or VK_ERROR_SURFACE_LOST_KHR or VK_ERROR_DEVICE_LOST or VK_ERROR_PRESENT_TIMING_QUEUE_FULL_EXT)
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
        RetireSwapchain();
        try
        {
            WaitForRetiredSwapchains();
        }
        catch (GraphicsException)
        {
            // Nothing says that the GPU or the window system has finished with these ones
        }
        foreach (var swapchain in _retiredSwapchains) Device.DisposeWithDevice(swapchain);
        _retiredSwapchains.Clear();
        foreach (var semaphore in _acquireSemaphores)
        {
            // Only a wait would say that the window system has signaled it
            if (semaphore.IsConsumed) semaphore.Dispose();
            else Device.DisposeWithDevice(semaphore);
        }
        ClearHdrMetadata();
        _surface?.Dispose();
    }

    // A Metal layer would keep it for the next swapchain
    private void ClearHdrMetadata()
    {
        if (_hdrMetadata is not null && OperatingSystem.IsMacOS()) _metalLayer?.ClearHdrMetadata();
        _hdrMetadata = null;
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
        // The driver can send window messages during creation. Apply changes made by a handler to the next frame.
        var preferredFormat = _preferredFormat;
        var syncToVerticalBlank = _syncToVerticalBlank;
        _mustRecreate = true;
        var physicalDevice = Device.Adapter.VkPhysicalDevice;
        _functions.vkGetPhysicalDeviceSurfaceCapabilitiesKHR.Invoke(physicalDevice, _surface!.Handle, out var capabilities).VkCheck("Unable to get the capabilities of a surface.");
        if (capabilities.maxImageExtent.width == 0 || capabilities.maxImageExtent.height == 0) return false;

        var (format, active, colorFormat) = ChooseFormat(preferredFormat);
        var pixelFormat = active.Format;
        var isMutable = colorFormat != pixelFormat;
        var viewFormats = stackalloc VkFormat[2];
        var formatList = VkFormats.GetViewFormatList(pixelFormat, viewFormats);
        var maxImageCount = capabilities.maxImageCount == 0 ? uint.MaxValue : capabilities.maxImageCount;
        var extent = new VkExtent2D(
            Math.Clamp(_requestedWidth, capabilities.minImageExtent.width, capabilities.maxImageExtent.width),
            Math.Clamp(_requestedHeight, capabilities.minImageExtent.height, capabilities.maxImageExtent.height));
        var usage = TextureUsage.RenderTarget;
        if ((capabilities.supportedUsageFlags & VK_IMAGE_USAGE_TRANSFER_SRC_BIT) != 0) usage |= TextureUsage.TransferSource;
        if ((capabilities.supportedUsageFlags & VK_IMAGE_USAGE_TRANSFER_DST_BIT) != 0) usage |= TextureUsage.TransferDestination;

        var extStage = PresentStage.None;
        VkPresentStageFlagsEXT extVkStage = default;
        if (Device.HasPresentTimingExt && !_functions.vkGetPhysicalDeviceSurfaceCapabilities2KHR.IsNull)
        {
            var presentTimingCaps = new VkPresentTimingSurfaceCapabilitiesEXT();
            var presentId2Caps = new VkSurfaceCapabilitiesPresentId2KHR { pNext = &presentTimingCaps };
            var surfaceCaps2 = new VkSurfaceCapabilities2KHR { pNext = &presentId2Caps };
            var surfaceInfo = new VkPhysicalDeviceSurfaceInfo2KHR { surface = _surface.Handle };
            if (_functions.vkGetPhysicalDeviceSurfaceCapabilities2KHR.Invoke(physicalDevice, &surfaceInfo, &surfaceCaps2) == VK_SUCCESS
                && presentId2Caps.presentId2Supported != VK_FALSE
                && presentTimingCaps.presentTimingSupported != VK_FALSE)
            {
                (extStage, extVkStage) = PresentTimingClock.SelectStage(presentTimingCaps.presentStageQueries);
            }
        }

        var createFlags = isMutable ? VK_SWAPCHAIN_CREATE_MUTABLE_FORMAT_BIT_KHR : default;
        if (extStage != PresentStage.None)
        {
            createFlags |= VK_SWAPCHAIN_CREATE_PRESENT_TIMING_BIT_EXT | VK_SWAPCHAIN_CREATE_PRESENT_ID_2_BIT_KHR;
        }

        var info = new VkSwapchainCreateInfoKHR
        {
            pNext = isMutable ? &formatList : null,
            flags = createFlags,
            surface = _surface.Handle,
            presentMode = ChoosePresentMode(syncToVerticalBlank),
            imageFormat = format.format,
            imageColorSpace = format.colorSpace,
            imageExtent = extent,
            minImageCount = Math.Min(maxImageCount, capabilities.minImageCount + 1),
            imageArrayLayers = 1,
            imageUsage = VkFormats.VdToVkTextureUsage(usage, isExternal: true),
            imageSharingMode = VK_SHARING_MODE_EXCLUSIVE,
            preTransform = (capabilities.supportedTransforms & VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR) != 0 ? VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR : capabilities.currentTransform,
            compositeAlpha = ChooseCompositeAlpha(capabilities.supportedCompositeAlpha),

            // An image that is clipped loses its hidden parts: it could not be read, nor completed by a next frame
            clipped = false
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
            Device.CheckDeviceResult(result, "Unable to create a swapchain.");
            swapchain = new NativeSwapchain(Device, _functions, _surface, handle, active);

            _functions.vkGetSwapchainImagesKHR.Invoke(Device.VkDevice, handle, out var count).VkCheck("Unable to get the images of a swapchain.");
            var images = new VkImage[count];
            _functions.vkGetSwapchainImagesKHR.Invoke(Device.VkDevice, handle, images).VkCheck("Unable to get the images of a swapchain.");
            swapchain.CreatePresentObjects((int)count);
            swapchain.InitializePresentTiming(extStage, extVkStage, count);

            var description = TextureDescription.Texture2D(extent.width, extent.height, 1, 1, pixelFormat, isMutable ? usage | TextureUsage.MutableFormat : usage);
            textures = Array.ConvertAll(images, image => new Texture(Device, description, image.Value.Handle));
            var presentState = new ExternalTextureState(TextureLayout.PresentSource);
            swapchain.Textures = textures;
            SetImages(Array.ConvertAll(textures, texture => new SwapchainImage(texture, presentState) { AcquireState = presentState }), colorFormat, _depthFormat, null);
        }
        catch
        {
            foreach (var texture in textures) texture.Dispose();
            swapchain?.Dispose();
            RemoveImages();
            throw;
        }
        // A failed creation has retired the old images. Keep the metadata until a different pair succeeds.
        if (_hdrMetadata is { } hdr)
        {
            if (hdr.Format == active) swapchain.SetHdrMetadata(hdr.Value);
            else ClearHdrMetadata();
        }
        _swapchain = swapchain;
        _mustRecreate = _preferredFormat != preferredFormat || _syncToVerticalBlank != syncToVerticalBlank;
        return true;
    }

    // Nothing presents with the current swapchain any more, and no submission can use its images any more
    private void RetireSwapchain()
    {
        DestroyRetiredSwapchains();
        if (_swapchain is null) return;
        _swapchain.Retire(LastSubmission.Value);
        _retiredSwapchains.Add(_swapchain);
        _swapchain = null;
    }

    private void DrainAllTimings()
    {
        if (_timingHistory is null) return;
        for (var i = 0; i < _retiredSwapchains.Count; i++)
        {
            _retiredSwapchains[i].DrainTimings(_timingHistory, _nextPresentId);
        }
        _swapchain?.DrainTimings(_timingHistory, _nextPresentId);
    }

    // Never waits
    private void DestroyRetiredSwapchains()
    {
        var writeIndex = 0;
        for (var i = 0; i < _retiredSwapchains.Count; i++)
        {
            var swapchain = _retiredSwapchains[i];
            if (swapchain.IsCompleted())
            {
                if (_timingHistory is not null) swapchain.DrainTimings(_timingHistory, _nextPresentId);
                swapchain.Dispose();
            }
            else
            {
                _retiredSwapchains[writeIndex++] = swapchain;
            }
        }

        if (writeIndex < _retiredSwapchains.Count)
        {
            _retiredSwapchains.RemoveRange(writeIndex, _retiredSwapchains.Count - writeIndex);
        }
    }

    private void WaitForRetiredSwapchains()
    {
        foreach (var swapchain in _retiredSwapchains) swapchain.Wait();
        DestroyRetiredSwapchains();
    }

    // Returns the format of the surface, the one of its images, and the one in which they are rendered
    private (VkSurfaceFormatKHR, SwapchainFormat, PixelFormat) ChooseFormat(SwapchainFormat? preferredFormat)
    {
        var formats = VkSurfaceUtil.GetFormats(Device.Adapter, _surface!.Handle);
        if (preferredFormat is { } preferred)
        {
            foreach (var native in formats)
            {
                if (VkSurfaceUtil.GetFormat(native, Device.Adapter.Manager.EnabledInstanceExtensions) == preferred) return (native, preferred, preferred.Format);
            }
        }

        var rgba = _colorSrgb ? PixelFormat.R8_G8_B8_A8_UNorm_SRgb : PixelFormat.R8_G8_B8_A8_UNorm;
        var bgra = _colorSrgb ? PixelFormat.B8_G8_R8_A8_UNorm_SRgb : PixelFormat.B8_G8_R8_A8_UNorm;
        ReadOnlySpan<PixelFormat> wantedFormats = _preferBgraOrder ? [bgra, rgba] : [rgba, bgra];
        foreach (var wanted in wantedFormats)
        {
            if (!Device.IgnoresWantedSurfaceFormats && TryFind(wanted, out var format)) return (format, new(wanted, SwapchainColorSpace.Srgb), wanted);
        }

        // Many surfaces have only one of the two kinds of formats: a view of the images gives the other one
        foreach (var wanted in Device.CanUseMutableSwapchains ? wantedFormats : [])
        {
            var counterpart = FormatHelpers.GetSrgbCounterpart(wanted)!.Value;
            if (TryFind(counterpart, out var format)) return (format, new(counterpart, SwapchainColorSpace.Srgb), wanted);
        }
        throw new GraphicsException($"The surface has no {(_colorSrgb ? "sRGB" : "UNorm")} format of 32 bits.");

        bool TryFind(PixelFormat wanted, out VkSurfaceFormatKHR found)
        {
            var vkFormat = VkFormats.VdToVkPixelFormat(wanted);
            found = Array.Find(formats, format => format.format == vkFormat && format.colorSpace == VK_COLOR_SPACE_SRGB_NONLINEAR_KHR);
            return found.format == vkFormat;
        }
    }

    private static VkCompositeAlphaFlagsKHR ChooseCompositeAlpha(VkCompositeAlphaFlagsKHR supported)
    {
        foreach (var alpha in (ReadOnlySpan<VkCompositeAlphaFlagsKHR>)[VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR, VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR, VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR])
        {
            if ((supported & alpha) != 0) return alpha;
        }
        return VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR;
    }

    private VkPresentModeKHR ChoosePresentMode(bool syncToVerticalBlank)
    {
        var physicalDevice = Device.Adapter.VkPhysicalDevice;
        _functions.vkGetPhysicalDeviceSurfacePresentModesKHR.Invoke(physicalDevice, _surface!.Handle, out var count).VkCheck("Unable to get the present modes of a surface.");
        var modes = new VkPresentModeKHR[count];
        _functions.vkGetPhysicalDeviceSurfacePresentModesKHR.Invoke(physicalDevice, _surface.Handle, modes).VkCheck("Unable to get the present modes of a surface.");

        // Always supported, and the only one that never shows a part of two images
        if (syncToVerticalBlank) return VK_PRESENT_MODE_FIFO_KHR;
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
        private volatile bool _isDestroyed;

        public bool IsDestroyed => _isDestroyed;

        internal override void Destroy()
        {
            functions.vkDestroySurfaceKHR.Invoke(device.Adapter.Manager.VkInstance, Handle, null);
            _isDestroyed = true;
        }
    }

    private enum PresentTimingBackend
    {
        None = 0,
        Ext = 1,
        Google = 2
    }

    /// <summary>
    /// A native swapchain, with the objects that its presents use.
    /// </summary>
    private sealed class NativeSwapchain : IDisposable
    {
        private const int TimingBatchSize = 32;
        private const int StagesPerEntry = 4;
        private const uint MaxTimingQueueSize = 256;

        private readonly GraphicsDevice _device;
        private readonly SwapchainFunctions _functions;
        private readonly Surface _surface;

        // They tell when a present does not use its semaphore any more. Empty without the extension swapchain_maintenance1.
        private VkFence[] _presentFences = [];
        private bool[] _isPresented = [];

        // What the queue must have executed, once retired. Without fences, it must come after the presents: 0 until this marker is submitted.
        private ulong _lastSubmission;

        // Present timing state and reusable scratch buffers for zero-allocation steady-state draining.
        private uint _timingQueueSize;
        private uint _outstandingTimingQueries;
        private ulong _timeDomainsCounter;
        private VkTimeDomainKHR _timeDomain;
        private int _domainCount;
        private VkTimeDomainKHR[] _domainScratch = [];
        private ulong[] _domainIdScratch = [];
        private VkPastPresentationTimingEXT[] _extTimingScratch = [];
        private VkPresentStageTimeEXT[] _extStageScratch = [];
        private VkPastPresentationTimingGOOGLE[] _googleTimingScratch = [];

        private bool _hasCalibration;
        private VkTimeDomainKHR _calibrationDomain;
        private ulong _calibrationDomainId;
        private VkPresentStageFlagsEXT _calibrationStage;
        private ulong _calibrationHostTicks;
        private ulong _calibrationDomainNs;
        private long _calibrationCapturedAt;

        public NativeSwapchain(GraphicsDevice device, SwapchainFunctions functions, Surface surface, VkSwapchainKHR handle, SwapchainFormat format)
        {
            _device = device;
            _functions = functions;
            _surface = surface;
            Handle = handle;
            Format = format;
            surface.AddReference();
        }

        public readonly VkSwapchainKHR Handle;
        public readonly SwapchainFormat Format;
        public PresentTimingBackend TimingBackend { get; private set; }
        public PresentStage TimingStage { get; private set; }
        public VkPresentStageFlagsEXT VkStage { get; private set; }
        public ulong TimeDomainId { get; private set; }

        public void InitializePresentTiming(PresentStage extStage, VkPresentStageFlagsEXT extVkStage, uint imageCount)
        {
            if (extStage != PresentStage.None
                && !_functions.vkSetSwapchainPresentTimingQueueSizeEXT.IsNull
                && !_functions.vkGetSwapchainTimeDomainPropertiesEXT.IsNull
                && !_functions.vkGetPastPresentationTimingEXT.IsNull)
            {
                var queueSize = Math.Max((uint)TimingBatchSize, imageCount * 4);
                if (_functions.vkSetSwapchainPresentTimingQueueSizeEXT.Invoke(_device.VkDevice, Handle, queueSize) == VK_SUCCESS)
                {
                    if (RefreshTimeDomains())
                    {
                        _timingQueueSize = queueSize;
                        _extTimingScratch = new VkPastPresentationTimingEXT[TimingBatchSize];
                        _extStageScratch = new VkPresentStageTimeEXT[TimingBatchSize * StagesPerEntry];
                        TimingBackend = PresentTimingBackend.Ext;
                        TimingStage = extStage;
                        VkStage = extVkStage;

                        // Prime calibration for domains that require calibrated timestamps so in-flight samples have a baseline immediately.
                        if (PresentTimingClock.CanCalibrateNanosecondDomain(PresentTimingClock.CurrentPlatform, _timeDomain, _device.CalibrateableTimeDomains))
                        {
                            var calibrationStage = _timeDomain == VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT ? extVkStage : default;
                            var now = Stopwatch.GetTimestamp();
                            if (TryCaptureCalibration(_timeDomain, TimeDomainId, calibrationStage, out var hostTicks, out var domainNs))
                            {
                                _hasCalibration = true;
                                _calibrationDomain = _timeDomain;
                                _calibrationDomainId = TimeDomainId;
                                _calibrationStage = calibrationStage;
                                _calibrationHostTicks = hostTicks;
                                _calibrationDomainNs = domainNs;
                                _calibrationCapturedAt = now;
                            }
                        }
                        return;
                    }

                    // Release the unused internal queue before falling back to VK_GOOGLE_display_timing.
                    _functions.vkSetSwapchainPresentTimingQueueSizeEXT.Invoke(_device.VkDevice, Handle, 0);
                }
            }

            if (_device.HasGoogleDisplayTiming
                && !_functions.vkGetPastPresentationTimingGOOGLE.IsNull
                && PresentTimingClock.SupportsGoogleDisplayTimingClock(PresentTimingClock.CurrentPlatform))
            {
                _googleTimingScratch = new VkPastPresentationTimingGOOGLE[TimingBatchSize];
                TimingBackend = PresentTimingBackend.Google;
                TimingStage = PresentStage.DriverReported;
            }
        }

        public bool TryReserveTimingSlot()
        {
            if (TimingBackend != PresentTimingBackend.Ext) return false;
            if (_outstandingTimingQueries < _timingQueueSize) return true;
            if (_timingQueueSize >= MaxTimingQueueSize) return false;
            var nextSize = Math.Min(MaxTimingQueueSize, _timingQueueSize * 2);
            if (_functions.vkSetSwapchainPresentTimingQueueSizeEXT.Invoke(_device.VkDevice, Handle, nextSize) != VK_SUCCESS) return false;
            _timingQueueSize = nextSize;
            return _outstandingTimingQueries < _timingQueueSize;
        }

        public void OnTimingQueryEnqueued() => _outstandingTimingQueries++;

        public void DrainTimings(PresentTimingRingBuffer history, ulong lastSubmittedPresentId)
        {
            if (TimingBackend == PresentTimingBackend.Ext)
            {
                DrainExtTimings(history);
            }
            else if (TimingBackend == PresentTimingBackend.Google)
            {
                DrainGoogleTimings(history, lastSubmittedPresentId);
            }
        }

        private bool RefreshTimeDomains()
        {
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var query = new VkSwapchainTimeDomainPropertiesEXT();
                if (_functions.vkGetSwapchainTimeDomainPropertiesEXT.Invoke(_device.VkDevice, Handle, &query, null) != VK_SUCCESS || query.timeDomainCount == 0)
                {
                    return false;
                }

                if (_domainScratch.Length < (int)query.timeDomainCount)
                {
                    _domainScratch = new VkTimeDomainKHR[query.timeDomainCount];
                    _domainIdScratch = new ulong[query.timeDomainCount];
                }

                ulong counter = 0;
                VkResult result;
                fixed (VkTimeDomainKHR* pDomains = _domainScratch)
                fixed (ulong* pDomainIds = _domainIdScratch)
                {
                    query.timeDomainCount = (uint)_domainScratch.Length;
                    query.pTimeDomains = pDomains;
                    query.pTimeDomainIds = pDomainIds;
                    result = _functions.vkGetSwapchainTimeDomainPropertiesEXT.Invoke(_device.VkDevice, Handle, &query, &counter);
                }

                if (result == VK_INCOMPLETE) continue;
                if (result != VK_SUCCESS) return false;

                var count = Math.Min((int)query.timeDomainCount, _domainScratch.Length);
                _domainCount = count;
                _timeDomainsCounter = counter;
                if (!PresentTimingClock.TrySelectTimeDomain(
                        PresentTimingClock.CurrentPlatform,
                        _domainScratch.AsSpan(0, count),
                        _domainIdScratch.AsSpan(0, count),
                        _device.CalibrateableTimeDomains,
                        out var domain,
                        out var domainId))
                {
                    return false;
                }

                _timeDomain = domain;
                TimeDomainId = domainId;
                return true;
            }
            return false;
        }

        private bool IsKnownSwapchainDomain(VkTimeDomainKHR domain, ulong domainId)
        {
            for (var i = 0; i < _domainCount; i++)
            {
                if (_domainScratch[i] == domain && _domainIdScratch[i] == domainId) return true;
            }
            return false;
        }

        private void DrainExtTimings(PresentTimingRingBuffer history)
        {
            var info = new VkPastPresentationTimingInfoEXT { swapchain = Handle };
            var refreshedDomains = false;
            var disableExtAfterDrain = false;

            fixed (VkPastPresentationTimingEXT* pEntries = _extTimingScratch)
            fixed (VkPresentStageTimeEXT* pStages = _extStageScratch)
            {
                while (true)
                {
                    for (var i = 0; i < _extTimingScratch.Length; i++)
                    {
                        pEntries[i] = new VkPastPresentationTimingEXT
                        {
                            presentStageCount = StagesPerEntry,
                            pPresentStages = pStages + i * StagesPerEntry
                        };
                    }

                    var properties = new VkPastPresentationTimingPropertiesEXT
                    {
                        presentationTimingCount = (uint)_extTimingScratch.Length,
                        pPresentationTimings = pEntries
                    };

                    var result = _functions.vkGetPastPresentationTimingEXT.Invoke(_device.VkDevice, &info, &properties);
                    if (result != VK_SUCCESS && result != VK_INCOMPLETE) break;

                    // Refresh the swapchain's time domains before calibrating any sample whose domain ID was newly introduced.
                    if (properties.timeDomainsCounter != _timeDomainsCounter && !refreshedDomains)
                    {
                        refreshedDomains = true;
                        if (!RefreshTimeDomains()) disableExtAfterDrain = true;
                    }

                    var count = Math.Min((int)properties.presentationTimingCount, _extTimingScratch.Length);
                    for (var i = 0; i < count; i++)
                    {
                        ref readonly var entry = ref pEntries[i];
                        if (entry.reportComplete == VK_FALSE) continue;
                        if (_outstandingTimingQueries > 0) _outstandingTimingQueries--;
                        if (entry.presentId == 0) continue;

                        var stageCount = Math.Min((int)entry.presentStageCount, StagesPerEntry);
                        for (var s = 0; s < stageCount; s++)
                        {
                            var stageTime = entry.pPresentStages[s];
                            var mappedStage = PresentTimingClock.MapDisplayStage(stageTime.stage);
                            if (mappedStage == PresentStage.None || stageTime.time == 0) continue;
                            if (TryConvertExtTimestamp(stageTime.time, entry.timeDomain, entry.timeDomainId, stageTime.stage, out var stopwatchTimestamp))
                            {
                                history.Push(new PresentTiming(entry.presentId, stopwatchTimestamp, mappedStage));
                            }
                            break;
                        }
                    }

                    if (result != VK_INCOMPLETE || count == 0) break;
                }
            }

            if (disableExtAfterDrain)
            {
                TimingBackend = PresentTimingBackend.None;
                TimingStage = PresentStage.None;
            }
        }

        private bool TryConvertExtTimestamp(ulong sampleNs, VkTimeDomainKHR domain, ulong domainId, VkPresentStageFlagsEXT stage, out long stopwatchTimestamp)
        {
            stopwatchTimestamp = 0;
            var platform = PresentTimingClock.CurrentPlatform;
            var frequency = Stopwatch.Frequency;
            if (PresentTimingClock.IsDirectHostNanosecondDomain(platform, domain))
            {
                return PresentTimingClock.TryConvertDirectNanosecondsToStopwatch(sampleNs, frequency, out stopwatchTimestamp);
            }

            if (!PresentTimingClock.CanCalibrateNanosecondDomain(platform, domain, _device.CalibrateableTimeDomains))
            {
                return false;
            }

            var calibrationStage = domain == VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT ? stage : default;
            var now = Stopwatch.GetTimestamp();
            var hasMatchingCache = _hasCalibration
                && _calibrationDomain == domain
                && _calibrationDomainId == domainId
                && _calibrationStage == calibrationStage;
            var cacheAge = now >= _calibrationCapturedAt ? now - _calibrationCapturedAt : long.MaxValue;

            if (!hasMatchingCache || cacheAge >= frequency)
            {
                var isSwapchainLocal = domain is VK_TIME_DOMAIN_SWAPCHAIN_LOCAL_EXT or VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT;
                var canQueryFresh = !isSwapchainLocal || IsKnownSwapchainDomain(domain, domainId);
                if (canQueryFresh && TryCaptureCalibration(domain, domainId, calibrationStage, out var hostTicks, out var domainNs))
                {
                    _hasCalibration = true;
                    _calibrationDomain = domain;
                    _calibrationDomainId = domainId;
                    _calibrationStage = calibrationStage;
                    _calibrationHostTicks = hostTicks;
                    _calibrationDomainNs = domainNs;
                    _calibrationCapturedAt = now;
                }
                else if (!hasMatchingCache || cacheAge >= frequency * 5)
                {
                    return false;
                }
            }

            return PresentTimingClock.TryConvertCalibratedNanosecondsToStopwatch(
                sampleNs, _calibrationHostTicks, _calibrationDomainNs, frequency, out stopwatchTimestamp);
        }

        private bool TryCaptureCalibration(VkTimeDomainKHR domain, ulong domainId, VkPresentStageFlagsEXT calibrationStage, out ulong hostTicks, out ulong domainNs)
        {
            hostTicks = 0;
            domainNs = 0;
            if (_functions.vkGetCalibratedTimestampsKHR.IsNull) return false;
            if (!PresentTimingClock.TryGetHostStopwatchDomain(PresentTimingClock.CurrentPlatform, out var hostDomain)) return false;

            var swapchainInfo = new VkSwapchainCalibratedTimestampInfoEXT
            {
                swapchain = Handle,
                presentStage = calibrationStage,
                timeDomainId = domainId
            };

            var infos = stackalloc VkCalibratedTimestampInfoKHR[2];
            infos[0] = new VkCalibratedTimestampInfoKHR { timeDomain = hostDomain };
            infos[1] = new VkCalibratedTimestampInfoKHR
            {
                timeDomain = domain,
                pNext = domain is VK_TIME_DOMAIN_SWAPCHAIN_LOCAL_EXT or VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT ? &swapchainInfo : null
            };

            var timestamps = stackalloc ulong[2];
            ulong maxDeviation = 0;
            if (_functions.vkGetCalibratedTimestampsKHR.Invoke(_device.VkDevice, 2, infos, timestamps, &maxDeviation) != VK_SUCCESS)
            {
                return false;
            }

            if (timestamps[0] == 0 || timestamps[1] == 0) return false;
            hostTicks = timestamps[0];
            domainNs = timestamps[1];
            return true;
        }

        private void DrainGoogleTimings(PresentTimingRingBuffer history, ulong lastSubmittedPresentId)
        {
            var frequency = Stopwatch.Frequency;
            fixed (VkPastPresentationTimingGOOGLE* pEntries = _googleTimingScratch)
            {
                while (true)
                {
                    var count = (uint)_googleTimingScratch.Length;
                    var result = _functions.vkGetPastPresentationTimingGOOGLE.Invoke(_device.VkDevice, Handle, &count, pEntries);
                    if (result != VK_SUCCESS && result != VK_INCOMPLETE) break;

                    var readCount = Math.Min((int)count, _googleTimingScratch.Length);
                    for (var i = 0; i < readCount; i++)
                    {
                        ref readonly var entry = ref pEntries[i];
                        if (entry.actualPresentTime == 0) continue;
                        var presentId = PresentTimingClock.ReconstructGooglePresentId(entry.presentID, lastSubmittedPresentId);
                        if (presentId == 0) continue;
                        if (PresentTimingClock.TryConvertDirectNanosecondsToStopwatch(entry.actualPresentTime, frequency, out var stopwatchTimestamp))
                        {
                            history.Push(new PresentTiming(presentId, stopwatchTimestamp, PresentStage.DriverReported));
                        }
                    }

                    if (result != VK_INCOMPLETE || readCount == 0) break;
                }
            }
        }

        public void SetHdrMetadata(VkHdrMetadataEXT metadata)
        {
            var handle = Handle;
            _functions.vkSetHdrMetadataEXT.Invoke(_device.VkDevice, 1, &handle, &metadata);
        }

        public GraphicsSemaphore[] PresentSemaphores = [];
        public Texture[] Textures = [];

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
        /// Must be called after the last present, and before the creation of the next swapchain, which can destroy the images. The end of the submissions that follow does not matter.
        /// </summary>
        /// <param name="lastSubmission">The last submission that uses an image.</param>
        public void Retire(ulong lastSubmission)
        {
            foreach (var texture in Textures) texture.Tracking!.IsRetired = true;
            _device.OnImagesRetired();
            _lastSubmission = NeedsMarker ? 0 : lastSubmission;
            TrySubmitMarker();
        }

        /// <summary>
        /// Waits until a retired swapchain can be destroyed.
        /// </summary>
        /// <exception cref="GraphicsException">The driver failed: nothing says that it can be destroyed.</exception>
        public void Wait()
        {
            if (_device.IsFailing(NativeCall.WaitForPresents)) throw new GraphicsException("Unable to wait for the presents.");
            if (!TrySubmitMarker()) throw new GraphicsException("Unable to submit to the queue.");
            _device.Wait(_lastSubmission, ulong.MaxValue);
            for (var i = 0; i < _presentFences.Length; i++)
            {
                var fence = _presentFences[i];
                if (_isPresented[i]) _device.CheckDeviceResult(vkWaitForFences(_device.VkDevice, 1, &fence, true, ulong.MaxValue), "Unable to wait for the last present of an image.");
            }
        }

        /// <summary>
        /// Says whether a retired swapchain can be destroyed.
        /// </summary>
        public bool IsCompleted()
        {
            if (!TrySubmitMarker() || !_device.IsExecuted(_lastSubmission)) return false;
            for (var i = 0; i < _presentFences.Length; i++)
            {
                if (_isPresented[i] && !_device.IsSuccess(vkGetFenceStatus(_device.VkDevice, _presentFences[i]))) return false;
            }
            return true;
        }

        public void Dispose()
        {
            // An element is null when the creation has failed
            foreach (var fence in _presentFences) vkDestroyFence(_device.VkDevice, fence, null);
            foreach (var semaphore in PresentSemaphores) semaphore?.Dispose();
            _functions.vkDestroySwapchainKHR.Invoke(_device.VkDevice, Handle, null);
            _surface.ReleaseReference();
        }

        private bool NeedsMarker => _presentFences.Length == 0 && Array.IndexOf(_isPresented, true) >= 0;

        // It is tried again at each call until it succeeds
        private bool TrySubmitMarker()
        {
            if (_lastSubmission == 0 && NeedsMarker) _lastSubmission = _device.TrySubmitMarker();
            return _lastSubmission != 0 || !NeedsMarker;
        }
    }

    private sealed class SwapchainFunctions
    {
        public readonly PFN_vkGetPhysicalDeviceSurfaceSupportKHR vkGetPhysicalDeviceSurfaceSupportKHR;
        public readonly PFN_vkGetPhysicalDeviceSurfaceCapabilitiesKHR vkGetPhysicalDeviceSurfaceCapabilitiesKHR;
        public readonly PFN_vkGetPhysicalDeviceSurfaceCapabilities2KHR vkGetPhysicalDeviceSurfaceCapabilities2KHR;
        public readonly PFN_vkSetHdrMetadataEXT vkSetHdrMetadataEXT;
        public readonly PFN_vkGetPhysicalDeviceSurfacePresentModesKHR vkGetPhysicalDeviceSurfacePresentModesKHR;
        public readonly PFN_vkDestroySurfaceKHR vkDestroySurfaceKHR;
        public readonly PFN_vkCreateSwapchainKHR vkCreateSwapchainKHR;
        public readonly PFN_vkDestroySwapchainKHR vkDestroySwapchainKHR;
        public readonly PFN_vkGetSwapchainImagesKHR vkGetSwapchainImagesKHR;
        public readonly PFN_vkAcquireNextImageKHR vkAcquireNextImageKHR;
        public readonly PFN_vkQueuePresentKHR vkQueuePresentKHR;
        public readonly PFN_vkSetSwapchainPresentTimingQueueSizeEXT vkSetSwapchainPresentTimingQueueSizeEXT;
        public readonly PFN_vkGetSwapchainTimeDomainPropertiesEXT vkGetSwapchainTimeDomainPropertiesEXT;
        public readonly PFN_vkGetPastPresentationTimingEXT vkGetPastPresentationTimingEXT;
        public readonly PFN_vkGetCalibratedTimestampsKHR vkGetCalibratedTimestampsKHR;
        public readonly PFN_vkGetPastPresentationTimingGOOGLE vkGetPastPresentationTimingGOOGLE;

        public SwapchainFunctions(GraphicsDevice device)
        {
            var instance = device.Adapter.Manager.VkInstance;
            vkGetPhysicalDeviceSurfaceSupportKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceSupportKHR>(instance);
            vkGetPhysicalDeviceSurfaceCapabilitiesKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceCapabilitiesKHR>(instance);
            if (device.Adapter.Manager.EnabledInstanceExtensions.Contains(GraphicsManager.SurfaceCapabilitiesExtensionName))
                vkGetPhysicalDeviceSurfaceCapabilities2KHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceCapabilities2KHR>(instance);
            if (device.EnabledExtensions.Contains(GraphicsDevice.HdrMetadataExtensionName))
                vkSetHdrMetadataEXT = vkGetDeviceProcAddr<PFN_vkSetHdrMetadataEXT>(device.VkDevice);
            vkGetPhysicalDeviceSurfacePresentModesKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfacePresentModesKHR>(instance);
            vkDestroySurfaceKHR = vkGetInstanceProcAddr<PFN_vkDestroySurfaceKHR>(instance);
            vkCreateSwapchainKHR = vkGetDeviceProcAddr<PFN_vkCreateSwapchainKHR>(device.VkDevice);
            vkDestroySwapchainKHR = vkGetDeviceProcAddr<PFN_vkDestroySwapchainKHR>(device.VkDevice);
            vkGetSwapchainImagesKHR = vkGetDeviceProcAddr<PFN_vkGetSwapchainImagesKHR>(device.VkDevice);
            vkAcquireNextImageKHR = vkGetDeviceProcAddr<PFN_vkAcquireNextImageKHR>(device.VkDevice);
            vkQueuePresentKHR = vkGetDeviceProcAddr<PFN_vkQueuePresentKHR>(device.VkDevice);
            if (device.HasPresentTimingExt)
            {
                vkSetSwapchainPresentTimingQueueSizeEXT = vkGetDeviceProcAddr<PFN_vkSetSwapchainPresentTimingQueueSizeEXT>(device.VkDevice);
                vkGetSwapchainTimeDomainPropertiesEXT = vkGetDeviceProcAddr<PFN_vkGetSwapchainTimeDomainPropertiesEXT>(device.VkDevice);
                vkGetPastPresentationTimingEXT = vkGetDeviceProcAddr<PFN_vkGetPastPresentationTimingEXT>(device.VkDevice);
                vkGetCalibratedTimestampsKHR = vkGetDeviceProcAddr<PFN_vkGetCalibratedTimestampsKHR>(device.VkDevice);
            }
            if (device.HasGoogleDisplayTiming)
            {
                vkGetPastPresentationTimingGOOGLE = vkGetDeviceProcAddr<PFN_vkGetPastPresentationTimingGOOGLE>(device.VkDevice);
            }
        }
    }
}
