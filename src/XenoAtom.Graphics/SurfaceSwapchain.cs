// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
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

    // The longest call of the driver that waits for a present. The replacement of the images and the disposal wait for the end of this call, and some drivers never return from an unlimited one.
    private static readonly TimeSpan MaxPresentWait = TimeSpan.FromMilliseconds(5);

    // The semaphores signaled by the acquisitions. One is free again when the submission that waits for it is completed.
    private readonly List<GraphicsSemaphore> _acquireSemaphores = new();
    private NativeSwapchain? _swapchain;

    // The previous ones, until the GPU and the window system have finished with them
    private readonly List<NativeSwapchain> _retiredSwapchains = new();
    private readonly SwapchainTimingFunctions? _timingFunctions;
    private readonly PresentTimingRingBuffer? _timingHistory;
    private ulong _nextPresentId;
    private ulong _lastPresentId;

    // Other threads can wait for a present. This lock protects the two fields: the native swapchain that can be waited for, and how many threads call the driver with it now.
    private readonly object _presentWaitLock = new();
    private NativeSwapchain? _waitableSwapchain;
    private int _presentWaitCount;
    private uint _requestedWidth;
    private uint _requestedHeight;
    private readonly SwapchainAlpha _alpha;
    private readonly bool _preferMinimumImageCount;
    private bool _syncToVerticalBlank;
    private bool _mustRecreate;
    private SwapchainFormat? _preferredFormat;
    private (SwapchainFormat Format, VkHdrMetadataEXT Value)? _hdrMetadata;

    internal SurfaceSwapchain(GraphicsDevice device, in SwapchainDescription description) : base(device)
    {
        _functions = new SwapchainFunctions(device);
        if (device.HasPresentTimingExt || device.HasGoogleDisplayTiming)
        {
            _timingFunctions = new SwapchainTimingFunctions(device);
            _timingHistory = new PresentTimingRingBuffer(64);
        }
        _syncToVerticalBlank = description.SyncToVerticalBlank;
        _colorSrgb = description.ColorSrgb;
        _preferredFormat = description.PreferredFormat;
        _preferBgraOrder = description.PreferBgraOrder;
        _depthFormat = description.DepthFormat;
        _alpha = description.Alpha;
        _preferMinimumImageCount = description.PreferMinimumImageCount;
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

    /// <summary>
    /// Gets how the window system reads the alpha of the images, or null without images. Read on the swapchain thread. It differs from
    /// <see cref="SwapchainDescription.Alpha"/> when the surface cannot do that.
    /// </summary>
    public SwapchainAlpha? ActiveAlpha => _swapchain?.Alpha;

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
    /// The identifier increases monotonically across resizes for the lifetime of this swapchain, matches <see cref="PresentTiming.PresentId"/> and can be given to
    /// <see cref="TryWaitForPresent"/>. It does not need <see cref="GraphicsDeviceOptions.EnablePresentTiming"/> nor <see cref="GraphicsDeviceOptions.EnablePresentWait"/>.
    /// </remarks>
    public ulong LastPresentId => _lastPresentId;

    /// <summary>
    /// Gets a value indicating whether <see cref="TryWaitForPresent"/> can wait with the active swapchain. It is <c>false</c> without images, without
    /// <see cref="GraphicsDeviceOptions.EnablePresentWait"/>, when the device or surface does not support it, and with MoltenVK, whose wait only says that the GPU has finished the frame. Read on
    /// the swapchain thread.
    /// </summary>
    public bool CanWaitForPresent => _swapchain is { CanWaitForPresent: true };

    /// <summary>
    /// Waits until a present does not wait for the display any more, for a limited time. Any thread can call it, while another one uses or disposes the swapchain.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The result is <c>true</c> when this present or a later one is on the display. It is also <c>true</c> when nothing will say it: the present was dropped, its images were replaced
    /// (by a <see cref="Swapchain.Resize"/> for example), the surface is out of date or lost, the swapchain is disposed meanwhile, or <see cref="CanWaitForPresent"/> is <c>false</c>. A frame loop can
    /// then go on, and <see cref="Swapchain.Acquire()"/> reports what is wrong. For the time of the display, use <see cref="ReadPresentTimings"/>.
    /// </para>
    /// <para>
    /// The window system can keep a present for as long as the window is hidden or minimized. Do not wait again and again for the same one without doing something else: there is no unlimited wait. The
    /// driver can wait a little longer than the timeout.
    /// </para>
    /// <para>
    /// A call that replaces the images, or the disposal, ends the waits of the other threads. This takes a few milliseconds, during which it blocks.
    /// </para>
    /// </remarks>
    /// <param name="presentId">A value that <see cref="LastPresentId"/> had after a <see cref="Swapchain.Present"/>. With 0, the result is <c>true</c>.</param>
    /// <param name="timeout">The maximum time to wait. With <see cref="TimeSpan.Zero"/>, the method asks without waiting.</param>
    /// <returns><c>false</c> if the present still waits for the display when the time is over.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The timeout is negative or infinite, or nothing was presented with this identifier yet.</exception>
    /// <exception cref="GraphicsException">The driver failed.</exception>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    /// <exception cref="ObjectDisposedException">The swapchain was disposed before the call.</exception>
    public bool TryWaitForPresent(ulong presentId, TimeSpan timeout)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(presentId, Volatile.Read(ref _lastPresentId));

        var start = Stopwatch.GetTimestamp();
        var remaining = timeout;
        while (true)
        {
            Device.ThrowIfLost();
            NativeSwapchain swapchain;
            lock (_presentWaitLock)
            {
                // Vulkan does not allow to wait with a swapchain that is replaced
                if (_waitableSwapchain is null || presentId < _waitableSwapchain.FirstPresentId) return true;
                swapchain = _waitableSwapchain;
                _presentWaitCount++;
            }

            SwapchainStatus status;
            try
            {
                var result = swapchain.WaitForPresent(presentId, Util.ToNanoseconds(remaining < MaxPresentWait ? remaining : MaxPresentWait));
                status = GetStatus(result, "Unable to wait for a present.");
            }
            finally
            {
                lock (_presentWaitLock)
                {
                    if (--_presentWaitCount == 0) Monitor.PulseAll(_presentWaitLock);
                }
            }
            if (status != SwapchainStatus.Timeout) return true;

            remaining = timeout - Stopwatch.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero) return false;
        }
    }

    /// <summary>
    /// Gets the display event reported by <see cref="ReadPresentTimings"/> for the active swapchain, or <see cref="PresentStage.None"/>
    /// when presentation timing is disabled or not supported by the device or surface. Read on the swapchain thread.
    /// </summary>
    public PresentStage TimingStage => _swapchain?.Timings?.TimingStage ?? PresentStage.None;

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
            // MoltenVK (1.4.2) does not bind an index to a texture: MVKPresentableSwapchainImage releases its CAMetalDrawable at each acquisition, and takes the one that nextDrawable gives at the first use
            // of the image. The image then has the content of another frame. This condition can go when an index of MoltenVK keeps its texture.
            var isContentKept = !Device.Adapter.IsMoltenVK;
            acquisition = new SwapchainAcquisition((int)imageIndex, semaphore) { IsContentKept = isContentKept };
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

        // The timings and the wait share one identifier
        var nextPresentId = _nextPresentId + 1;
        var presentIdInfo = new VkPresentIdKHR { pNext = baseNext, swapchainCount = 1, pPresentIds = &nextPresentId };
        if (native.UsesPresentId) baseNext = &presentIdInfo;
        var presentId2Info = new VkPresentId2KHR { pNext = baseNext, swapchainCount = 1, pPresentIds = &nextPresentId };
        if (native.UsesPresentId2) baseNext = &presentId2Info;

        var timingChain = default(PresentTimingChain);
        var queryExtTiming = false;
        info.pNext = native.Timings is { } timings
            ? timings.AttachPresentInfo(&timingChain, nextPresentId, baseNext, out queryExtTiming)
            : baseNext;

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
                Volatile.Write(ref _lastPresentId, nextPresentId);
                if (queryExtTiming) native.Timings!.OnTimingQueryEnqueued();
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

        var createFlags = GetPresentFlags(out var extStage, out var extVkStage);
        if (isMutable) createFlags |= VK_SWAPCHAIN_CREATE_MUTABLE_FORMAT_BIT_KHR;

        var (compositeAlpha, activeAlpha) = ChooseCompositeAlpha(_alpha, capabilities.supportedCompositeAlpha);
        var info = new VkSwapchainCreateInfoKHR
        {
            pNext = isMutable ? &formatList : null,
            flags = createFlags,
            surface = _surface.Handle,
            presentMode = ChoosePresentMode(syncToVerticalBlank),
            imageFormat = format.format,
            imageColorSpace = format.colorSpace,
            imageExtent = extent,
            minImageCount = _preferMinimumImageCount ? capabilities.minImageCount : Math.Min(maxImageCount, capabilities.minImageCount + 1),
            imageArrayLayers = 1,
            imageUsage = VkFormats.VdToVkTextureUsage(usage, isExternal: true),
            imageSharingMode = VK_SHARING_MODE_EXCLUSIVE,
            preTransform = (capabilities.supportedTransforms & VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR) != 0 ? VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR : capabilities.currentTransform,
            compositeAlpha = compositeAlpha,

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
            swapchain = new NativeSwapchain(Device, _functions, _surface, handle, active, activeAlpha)
            {
                FirstPresentId = _nextPresentId + 1,
                UsesPresentId = Device.PresentWait == PresentWaitKind.PresentWait,
                UsesPresentId2 = (createFlags & VK_SWAPCHAIN_CREATE_PRESENT_ID_2_BIT_KHR) != 0,
                CanWaitForPresent = Device.PresentWait == PresentWaitKind.PresentWait || (createFlags & VK_SWAPCHAIN_CREATE_PRESENT_WAIT_2_BIT_KHR) != 0
            };

            _functions.vkGetSwapchainImagesKHR.Invoke(Device.VkDevice, handle, out var count).VkCheck("Unable to get the images of a swapchain.");
            var images = new VkImage[count];
            _functions.vkGetSwapchainImagesKHR.Invoke(Device.VkDevice, handle, images).VkCheck("Unable to get the images of a swapchain.");
            swapchain.CreatePresentObjects((int)count);
            if (_timingFunctions is not null)
            {
                swapchain.Timings = SwapchainTimings.TryCreate(Device, _timingFunctions, handle, extStage, extVkStage, count);
            }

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
        if (swapchain.CanWaitForPresent)
        {
            lock (_presentWaitLock) _waitableSwapchain = swapchain;
        }
        _mustRecreate = _preferredFormat != preferredFormat || _syncToVerticalBlank != syncToVerticalBlank;
        return true;
    }

    // Asks what the surface can do with the presents. VK_KHR_present_wait and VK_GOOGLE_display_timing have nothing to ask.
    private VkSwapchainCreateFlagsKHR GetPresentFlags(out PresentStage timingStage, out VkPresentStageFlagsEXT vkTimingStage)
    {
        timingStage = PresentStage.None;
        vkTimingStage = default;
        var hasPresentWait2 = Device.PresentWait == PresentWaitKind.PresentWait2;
        if (!Device.HasPresentTimingExt && !hasPresentWait2) return default;

        var timing = new VkPresentTimingSurfaceCapabilitiesEXT();
        var presentWait2 = new VkSurfaceCapabilitiesPresentWait2KHR();
        var presentId2 = new VkSurfaceCapabilitiesPresentId2KHR();
        if (Device.HasPresentTimingExt)
        {
            presentId2.pNext = &timing;
        }
        if (hasPresentWait2)
        {
            presentWait2.pNext = presentId2.pNext;
            presentId2.pNext = &presentWait2;
        }
        var capabilities = new VkSurfaceCapabilities2KHR { pNext = &presentId2 };
        var surfaceInfo = new VkPhysicalDeviceSurfaceInfo2KHR { surface = _surface!.Handle };
        if (_functions.vkGetPhysicalDeviceSurfaceCapabilities2KHR.Invoke(Device.Adapter.VkPhysicalDevice, &surfaceInfo, &capabilities) != VK_SUCCESS || !presentId2.presentId2Supported) return default;

        VkSwapchainCreateFlagsKHR flags = default;
        if (timing.presentTimingSupported)
        {
            (timingStage, vkTimingStage) = PresentTimingClock.SelectStage(timing.presentStageQueries);
            if (timingStage != PresentStage.None) flags |= VK_SWAPCHAIN_CREATE_PRESENT_TIMING_BIT_EXT | VK_SWAPCHAIN_CREATE_PRESENT_ID_2_BIT_KHR;
        }
        if (presentWait2.presentWait2Supported) flags |= VK_SWAPCHAIN_CREATE_PRESENT_WAIT_2_BIT_KHR | VK_SWAPCHAIN_CREATE_PRESENT_ID_2_BIT_KHR;
        return flags;
    }

    // Nothing presents with the current swapchain any more, and no submission can use its images any more
    private void RetireSwapchain()
    {
        DestroyRetiredSwapchains();
        if (_swapchain is null) return;
        lock (_presentWaitLock)
        {
            _waitableSwapchain = null;
            while (_presentWaitCount > 0) Monitor.Wait(_presentWaitLock);
        }
        _swapchain.Retire(LastSubmission.Value);
        _retiredSwapchains.Add(_swapchain);
        _swapchain = null;
    }

    private void DrainAllTimings()
    {
        if (_timingHistory is null) return;
        for (var i = 0; i < _retiredSwapchains.Count; i++)
        {
            _retiredSwapchains[i].Timings?.Drain(_timingHistory, _nextPresentId);
        }
        _swapchain?.Timings?.Drain(_timingHistory, _nextPresentId);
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
                if (_timingHistory is not null) swapchain.Timings?.Drain(_timingHistory, _nextPresentId);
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

    /// <summary>Chooses what was asked for, then what leaves it to the window, and then what is there. A surface supports at least one of them.</summary>
    internal static (VkCompositeAlphaFlagsKHR Vulkan, SwapchainAlpha Alpha) ChooseCompositeAlpha(SwapchainAlpha wanted, VkCompositeAlphaFlagsKHR supported)
    {
        foreach (var alpha in (ReadOnlySpan<SwapchainAlpha>)[wanted, SwapchainAlpha.Inherited, SwapchainAlpha.Opaque, SwapchainAlpha.Premultiplied])
        {
            var flag = ToVulkan(alpha);
            if ((supported & flag) != 0) return (flag, alpha);
        }
        return (VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR, SwapchainAlpha.Straight);

        static VkCompositeAlphaFlagsKHR ToVulkan(SwapchainAlpha alpha) => alpha switch
        {
            SwapchainAlpha.Premultiplied => VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR,
            SwapchainAlpha.Straight => VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR,
            SwapchainAlpha.Inherited => VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR,
            _ => VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR,
        };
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

    /// <summary>
    /// A native swapchain, with the objects that its presents use.
    /// </summary>
    private sealed class NativeSwapchain : IDisposable
    {
        private readonly GraphicsDevice _device;
        private readonly SwapchainFunctions _functions;
        private readonly Surface _surface;

        // They tell when a present does not use its semaphore any more. Empty without the extension swapchain_maintenance1.
        private VkFence[] _presentFences = [];
        private bool[] _isPresented = [];

        // What the queue must have executed, once retired. Without fences, it must come after the presents: 0 until this marker is submitted.
        private ulong _lastSubmission;

        public NativeSwapchain(GraphicsDevice device, SwapchainFunctions functions, Surface surface, VkSwapchainKHR handle, SwapchainFormat format, SwapchainAlpha alpha)
        {
            _device = device;
            _functions = functions;
            _surface = surface;
            Handle = handle;
            Format = format;
            Alpha = alpha;
            surface.AddReference();
        }

        public readonly VkSwapchainKHR Handle;
        public readonly SwapchainFormat Format;
        public readonly SwapchainAlpha Alpha;
        public SwapchainTimings? Timings;

        // The identifiers before this one belong to the swapchains that this one replaces
        public required ulong FirstPresentId { get; init; }
        public required bool UsesPresentId { get; init; }
        public required bool UsesPresentId2 { get; init; }
        public required bool CanWaitForPresent { get; init; }

        public VkResult WaitForPresent(ulong presentId, ulong nanoseconds)
        {
            if (_device.NeverDisplaysPresents) return VK_TIMEOUT;
            if (_device.IsFailing(NativeCall.WaitForPresentOutOfDate)) return VK_ERROR_OUT_OF_DATE_KHR;
            if (_device.PresentWait == PresentWaitKind.PresentWait) return _functions.vkWaitForPresentKHR.Invoke(_device.VkDevice, Handle, presentId, nanoseconds);
            var info = new VkPresentWait2InfoKHR { presentId = presentId, timeout = nanoseconds };
            return _functions.vkWaitForPresent2KHR.Invoke(_device.VkDevice, Handle, &info);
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
        public readonly PFN_vkWaitForPresentKHR vkWaitForPresentKHR;
        public readonly PFN_vkWaitForPresent2KHR vkWaitForPresent2KHR;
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
            if (device.EnabledExtensions.Contains(GraphicsDevice.HdrMetadataExtensionName))
                vkSetHdrMetadataEXT = vkGetDeviceProcAddr<PFN_vkSetHdrMetadataEXT>(device.VkDevice);
            if (device.HasPresentTimingExt || device.PresentWait == PresentWaitKind.PresentWait2)
                vkGetPhysicalDeviceSurfaceCapabilities2KHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceCapabilities2KHR>(instance);
            if (device.PresentWait == PresentWaitKind.PresentWait2) vkWaitForPresent2KHR = vkGetDeviceProcAddr<PFN_vkWaitForPresent2KHR>(device.VkDevice);
            else if (device.PresentWait == PresentWaitKind.PresentWait) vkWaitForPresentKHR = vkGetDeviceProcAddr<PFN_vkWaitForPresentKHR>(device.VkDevice);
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
