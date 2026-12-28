// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Threading;

namespace XenoAtom.Graphics;

/// <summary>
/// The images of a frame that are shown on a target: a window (see <see cref="GraphicsDevice.CreateSwapchain"/>), or any other one with a class outside of this library.
/// </summary>
/// <remarks>
/// <para>A frame is made of <see cref="Acquire()"/>, one submission with <see cref="SubmitDescription.Swapchain"/> that renders to the <see cref="Framebuffer"/>, then
/// <see cref="Present"/>. Several command buffers can render to the image, all in this submission. The image has the content of an older frame, or an undefined one: see <see cref="ImageAge"/>.</para>
/// <para>One thread at a time can use a swapchain, its submission included. It owns its images, its framebuffers and its depth texture.</para>
/// <para>
/// To write another swapchain, derive from this class, and give images to <see cref="SetImages(ReadOnlySpan{SwapchainImage}, PixelFormat?, IDisposable?)"/> in the constructor and in <see cref="ResizeCore"/>. They are external textures when the target
/// reads them (see <see cref="GraphicsDevice.CreateExportableTexture"/>, <see cref="GraphicsDevice.ImportTexture"/> and <see cref="GraphicsDevice.WrapTexture"/>), or ordinary ones when
/// <see cref="RecordPresentCore"/> copies them. This class checks the order of the calls, transfers the external images between the device and the target, orders the submission with the
/// semaphores and keeps the images alive as long as they are used. It calls the protected methods from the thread that uses the swapchain, without holding any lock.
/// </para>
/// </remarks>
public abstract class Swapchain : GraphicsDeviceObject
{
    // Created by the first call of GetPresentCommandBuffer
    private CommandBuffer? _presentCommands;
    private bool _isRecordingPresent;
    private ImageSet? _images;
    private Exception? _faultReason;

    // The frame
    private int _imageIndex;
    private int _imageAge;
    private bool _isRendered;
    private SemaphoreOperation? _acquireSemaphore;
    private SemaphoreOperation? _presentSemaphore;

    // The parts of a submission, reused by the next one
    private CommandBuffer[] _commandBuffers = new CommandBuffer[4];
    private SemaphoreOperation[] _waits = new SemaphoreOperation[2];
    private SemaphoreOperation[] _signals = new SemaphoreOperation[2];
    private ExternalTextureTransfer[] _acquired = new ExternalTextureTransfer[2];
    private ExternalTextureTransfer[] _released = new ExternalTextureTransfer[2];

    /// <summary>
    /// Initializes a swapchain, which has no image until <see cref="SetImages(ReadOnlySpan{SwapchainImage}, PixelFormat?, IDisposable?)"/>.
    /// </summary>
    /// <param name="device">The device that renders to the images. It must be disposed after the swapchain.</param>
    protected Swapchain(GraphicsDevice device) : base(device)
    {
    }

    /// <summary>
    /// Gets where the swapchain is in its frame.
    /// </summary>
    public SwapchainState State { get; private set; } = SwapchainState.NeedsResize;

    /// <summary>
    /// Gets the framebuffer of the acquired image, with the depth texture if there is one.
    /// </summary>
    /// <remarks>It changes with each frame. Only the submission with this swapchain can use it.</remarks>
    /// <exception cref="InvalidOperationException">No image is acquired.</exception>
    public Framebuffer Framebuffer
        => State is SwapchainState.Acquired or SwapchainState.Submitted ? _images!.Framebuffers[_imageIndex] : throw new InvalidOperationException("The swapchain has no acquired image.");

    /// <summary>
    /// Gets how many frames ago the content of the acquired image was presented: 1 for the previous frame, or 0 when the content is undefined.
    /// </summary>
    /// <remarks>
    /// <para>A renderer can draw only what has changed since the image was presented: the changes of this frame, and with an age of <c>n</c> the ones of the <c>n - 1</c> frames before it. With 0, it
    /// must draw everything. <see cref="CommandBuffer.SetRenderArea"/> limits the draws and the clears to what has changed.</para>
    /// <para>A frame is counted when <see cref="Present"/> returns <see cref="SwapchainStatus.Success"/> or <see cref="SwapchainStatus.Suboptimal"/>. The age is 0 whenever the content is not certain:
    /// for a new image until a command buffer writes to it, for all the images after a <see cref="Present"/> with another status, for an image that was presented without a command buffer, and always
    /// when the implementation does not keep the content.</para>
    /// <para>The value is the one of the acquisition: it does not change with the submission of the frame.</para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">No image is acquired.</exception>
    public int ImageAge => State is SwapchainState.Acquired or SwapchainState.Submitted ? _imageAge : throw new InvalidOperationException("The swapchain has no acquired image.");

    /// <summary>
    /// Gets the formats of the framebuffers, for the creation of a <see cref="Pipeline"/>. They can change with <see cref="Resize"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The swapchain has no image.</exception>
    public OutputDescription OutputDescription => _images?.Framebuffers[0].OutputDescription ?? throw new InvalidOperationException("The swapchain has no image.");

    /// <summary>
    /// Gets the width of the images in texels, or 0 before the first ones. It can be different from the one that was asked for.
    /// </summary>
    /// <remarks>It does not change with a <see cref="Resize"/> to an empty size: see <see cref="State"/>.</remarks>
    public uint Width => _images?.Framebuffers[0].Width ?? 0;

    /// <summary>
    /// Gets the height of the images in texels, or 0 before the first ones. It can be different from the one that was asked for.
    /// </summary>
    /// <remarks>It does not change with a <see cref="Resize"/> to an empty size: see <see cref="State"/>.</remarks>
    public uint Height => _images?.Framebuffers[0].Height ?? 0;

    /// <summary>
    /// Gets the count of images, or 0 before the first ones.
    /// </summary>
    /// <remarks>It does not change with a <see cref="Resize"/> to an empty size: see <see cref="State"/>.</remarks>
    public int ImageCount => _images?.Images.Length ?? 0;

    /// <summary>
    /// Gets the last submission with this swapchain.
    /// </summary>
    protected SubmissionToken LastSubmission { get; private set; }

    /// <summary>
    /// Waits for the next image, without a time limit.
    /// </summary>
    /// <inheritdoc cref="Acquire(TimeSpan)" />
    public SwapchainStatus Acquire() => Acquire(System.Threading.Timeout.InfiniteTimeSpan);

    /// <summary>
    /// Waits for the next image.
    /// </summary>
    /// <param name="timeout">The maximum time to wait. <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> to wait without a limit.</param>
    /// <returns><see cref="SwapchainStatus.Success"/> or <see cref="SwapchainStatus.Suboptimal"/> if an image is acquired. Nothing is acquired with the other ones.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The timeout is negative.</exception>
    /// <exception cref="InvalidOperationException">An image is already acquired.</exception>
    /// <exception cref="GraphicsException">The swapchain is faulted, or cannot acquire an image.</exception>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    /// <exception cref="ObjectDisposedException">The swapchain is disposed.</exception>
    public SwapchainStatus Acquire(TimeSpan timeout)
    {
        ThrowIfNotUsable();
        if (timeout != System.Threading.Timeout.InfiniteTimeSpan) ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        if (State is SwapchainState.Acquired or SwapchainState.Submitted) throw new InvalidOperationException($"The acquired image must be given to {nameof(Present)} before the next one.");
        if (State == SwapchainState.NeedsResize) return SwapchainStatus.OutOfDate;

        var images = _images;
        SwapchainStatus status;
        SwapchainAcquisition acquisition;
        try
        {
            status = AcquireCore(timeout, out acquisition);
        }
        catch (Exception exception)
        {
            OnFailure(exception, hasNewImages: _images != images);
            throw;
        }
        if (status is not (SwapchainStatus.Success or SwapchainStatus.Suboptimal)) return status;

        if ((uint)acquisition.ImageIndex >= (uint)ImageCount)
        {
            var exception = new GraphicsException($"{GetType().Name} has acquired the image {acquisition.ImageIndex}, but it has {ImageCount} images.");
            Fault(exception);
            throw exception;
        }
        _imageIndex = acquisition.ImageIndex;
        _acquireSemaphore = GetOperation(acquisition.WaitSemaphore);
        _imageAge = _images!.TakeContent(_imageIndex, acquisition.IsContentKept);
        _isRendered = false;
        State = SwapchainState.Acquired;
        return status;
    }

    /// <summary>
    /// Presents the acquired image. When no submission has rendered to it, its content is undefined.
    /// </summary>
    /// <returns>
    /// The status. The image is not acquired any more, whatever it is. With <see cref="SwapchainStatus.Suboptimal"/> and <see cref="SwapchainStatus.OutOfDate"/>, call <see cref="Resize"/>.
    /// </returns>
    /// <exception cref="InvalidOperationException">No image is acquired.</exception>
    /// <exception cref="GraphicsException">
    /// The swapchain is faulted, or the image cannot be presented. When the <see cref="State"/> is still <see cref="SwapchainState.Submitted"/>, this method can be called again.
    /// </exception>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    /// <exception cref="ObjectDisposedException">The swapchain is disposed.</exception>
    public SwapchainStatus Present()
    {
        ThrowIfNotUsable();
        if (State == SwapchainState.Acquired) Submit(default);
        if (State != SwapchainState.Submitted) throw new InvalidOperationException($"{nameof(Acquire)} must be called before {nameof(Present)}.");

        SwapchainStatus status;
        try
        {
            status = PresentCore(_imageIndex, LastSubmission);
        }
        catch (Exception exception)
        {
            // The signal of the frame was exported, and cannot be a second time
            if (exception is GraphicsDeviceLostException || _presentSemaphore is { Semaphore.IsConsumed: true }) Fault(exception);
            throw;
        }
        _images!.OnPresented(_imageIndex, status is SwapchainStatus.Success or SwapchainStatus.Suboptimal, _isRendered);
        State = SwapchainState.Idle;
        return status;
    }

    /// <summary>
    /// Replaces the images by new ones with another size. If an image is acquired, it is abandoned.
    /// </summary>
    /// <param name="width">The width that is asked for.</param>
    /// <param name="height">The height that is asked for. When the size is empty, the images stay but none can be acquired until the next call.</param>
    /// <remarks>
    /// <para>The command buffers that were recorded with the old images cannot be submitted any more.</para>
    /// <para>When it throws, there is no image to acquire until another call succeeds. If the acquired image could not be abandoned, it is still acquired.</para>
    /// </remarks>
    /// <exception cref="GraphicsException">The swapchain is faulted, or the images cannot be created.</exception>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    /// <exception cref="ObjectDisposedException">The swapchain is disposed.</exception>
    public void Resize(uint width, uint height)
    {
        ThrowIfNotUsable();
        try
        {
            CancelFrame();
            if (width != 0 && height != 0) ResizeCore(width, height);
        }
        catch (Exception exception)
        {
            OnFailure(exception, hasNewImages: true);
            throw;
        }
    }

    /// <summary>
    /// Gives new images to this class, which disposes them. The previous ones are released: they are destroyed when the GPU, the command buffers and <see cref="HoldImages"/> do not use them.
    /// </summary>
    /// <param name="images">The images, with the same size and the same format. When this method throws, they still belong to the caller.</param>
    /// <param name="depthFormat">The format of the depth texture shared by the framebuffers, or <c>null</c>.</param>
    /// <param name="resources">
    /// What must live as long as the images, or <c>null</c>. It is disposed once, when they are destroyed: released, and used by no command buffer and no pending submission any more. This
    /// can happen in any thread that uses the device, or in the one that disposes a command buffer. It must not throw: its exceptions are ignored.
    /// </param>
    /// <remarks>
    /// It can be called by the constructor, <see cref="ResizeCore"/> and <see cref="AcquireCore"/>, once everything else that can fail is done. When they throw after this call, there is nothing to
    /// acquire until the next <see cref="Resize"/>.
    /// </remarks>
    /// <exception cref="ArgumentException">There is no image, or they are not different render targets of the device with the same size and format, or one is already in a swapchain, or is an ordinary texture that a command buffer has used.</exception>
    /// <exception cref="InvalidOperationException">An image is acquired.</exception>
    /// <exception cref="GraphicsException">The driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The swapchain or an image is disposed.</exception>
    protected void SetImages(ReadOnlySpan<SwapchainImage> images, PixelFormat? depthFormat, IDisposable? resources) => SetImages(images, null, depthFormat, resources);

    /// <summary>
    /// Gives new images to this class, and renders them in another format than their own.
    /// </summary>
    /// <param name="images">The images, with the same size and the same format. When this method throws, they still belong to the caller.</param>
    /// <param name="colorFormat">
    /// The format of the color target of the framebuffers, or <c>null</c> for the one of the images. For example, a linear renderer needs the sRGB counterpart of a <c>UNorm</c> format. Another format
    /// than the one of the images needs <see cref="TextureUsage.MutableSrgb"/> or <see cref="TextureUsage.MutableFormat"/>. See <see cref="FramebufferAttachmentDescription.Format"/>.
    /// </param>
    /// <param name="depthFormat">The format of the depth texture shared by the framebuffers, or <c>null</c>.</param>
    /// <param name="resources">
    /// What must live as long as the images, or <c>null</c>. It is disposed once, when they are destroyed: released, and used by no command buffer and no pending submission any more. This
    /// can happen in any thread that uses the device, or in the one that disposes a command buffer. It must not throw: its exceptions are ignored.
    /// </param>
    /// <remarks>
    /// It can be called by the constructor, <see cref="ResizeCore"/> and <see cref="AcquireCore"/>, once everything else that can fail is done. When they throw after this call, there is nothing to
    /// acquire until the next <see cref="Resize"/>.
    /// </remarks>
    /// <exception cref="ArgumentException">There is no image, or they are not different render targets of the device with the same size and format, or one is already in a swapchain, or is an ordinary texture that a command buffer has used.</exception>
    /// <exception cref="InvalidOperationException">An image is acquired.</exception>
    /// <exception cref="GraphicsException">The images cannot be rendered in this format, or the driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The swapchain or an image is disposed.</exception>
    protected void SetImages(ReadOnlySpan<SwapchainImage> images, PixelFormat? colorFormat, PixelFormat? depthFormat, IDisposable? resources)
    {
        ThrowIfNotUsable();
        if (State is SwapchainState.Acquired or SwapchainState.Submitted) throw new InvalidOperationException("The images cannot change while one of them is acquired.");
        if (images.IsEmpty) throw new ArgumentException("A swapchain needs at least one image.", nameof(images));
        var first = images[0].Texture;
        for (var i = 0; i < images.Length; i++)
        {
            var texture = images[i].Texture;
            if (texture is null || texture.Device != Device || (texture.Usage & TextureUsage.RenderTarget) == 0)
            {
                throw new ArgumentException("The image of a swapchain must be a texture of the same device, with TextureUsage.RenderTarget.", nameof(images));
            }
            if (texture.Width != first.Width || texture.Height != first.Height || texture.Format != first.Format || texture.SampleCount != first.SampleCount)
            {
                throw new ArgumentException("The images of a swapchain must have the same size and format.", nameof(images));
            }
            texture.ThrowIfDisposed();
            var isDuplicate = texture.Owner is not null;
            for (var j = 0; j < i; j++) isDuplicate |= images[j].Texture == texture;
            if (isDuplicate) throw new ArgumentException("A texture can be only one image of one swapchain.", nameof(images));

            // This recording could be submitted without the swapchain. The recordings that use an external texture are always checked.
            if (texture.Tracking is { GuardedTexture: null, IsRecorded: true }) throw new ArgumentException("A texture that a command buffer has already used cannot be an image of a swapchain.", nameof(images));
        }

        var set = new ImageSet(Device, images, colorFormat, depthFormat, resources);
        var previous = _images;
        _images = set;
        State = SwapchainState.Idle;
        previous?.ReleaseAll();
    }

    /// <summary>
    /// Keeps the images of the last <see cref="SetImages(ReadOnlySpan{SwapchainImage}, PixelFormat?, IDisposable?)"/> and their resources alive while the target uses them, for example while a display still scans one of them after a resize.
    /// </summary>
    /// <returns>
    /// What to dispose when the target does not use the images any more. This can be done once, by any thread, also after the disposal of the swapchain but before the one of the device.
    /// </returns>
    /// <exception cref="InvalidOperationException">There is no image.</exception>
    protected IDisposable HoldImages() => new ImageLease((_images ?? throw new InvalidOperationException("The swapchain has no image.")).Images);

    /// <summary>
    /// Releases the images without having other ones. There is then nothing to acquire until the next <see cref="Resize"/>.
    /// </summary>
    private protected void RemoveImages()
    {
        _images?.ReleaseAll();
        _images = null;
        if (State == SwapchainState.Idle) State = SwapchainState.NeedsResize;
    }

    /// <summary>
    /// Gets an image of the last <see cref="SetImages(ReadOnlySpan{SwapchainImage}, PixelFormat?, IDisposable?)"/>.
    /// </summary>
    /// <param name="imageIndex">The index of the image.</param>
    /// <returns>The texture, which belongs to this class.</returns>
    /// <exception cref="ArgumentOutOfRangeException">There is no image with this index.</exception>
    protected Texture GetImage(int imageIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(imageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(imageIndex, ImageCount);
        return _images!.Images[imageIndex].Texture;
    }

    /// <summary>
    /// Makes the swapchain unusable, when its target is in an unknown state or is lost: it can then only be disposed.
    /// </summary>
    /// <param name="reason">Why. It is the inner exception of the ones that the next calls throw.</param>
    protected void Fault(Exception reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        _faultReason ??= reason;
        State = SwapchainState.Faulted;
    }

    /// <summary>
    /// Waits for an image that the target does not use any more, or for which it gives a semaphore.
    /// </summary>
    /// <param name="timeout">The maximum time to wait. <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> to wait without a limit.</param>
    /// <param name="acquisition">The image, with <see cref="SwapchainStatus.Success"/> and <see cref="SwapchainStatus.Suboptimal"/>.</param>
    /// <returns>The status, returned by <see cref="Acquire(TimeSpan)"/>. When this method throws, nothing is acquired.</returns>
    protected abstract SwapchainStatus AcquireCore(TimeSpan timeout, out SwapchainAcquisition acquisition);

    /// <summary>
    /// Records commands after the ones of the frame, for example a copy of the image to a staging texture, in the command buffer of <see cref="GetPresentCommandBuffer"/>. The image must be in no
    /// other command buffer of the implementation. By default, there is no command.
    /// </summary>
    /// <param name="imageIndex">The index of the image.</param>
    protected virtual void RecordPresentCore(int imageIndex)
    {
    }

    /// <summary>
    /// Gets the command buffer submitted after the ones of the frame, for the implementation of <see cref="RecordPresentCore"/>. A frame that does not call this method submits nothing more.
    /// </summary>
    /// <returns>The command buffer, whose recording has begun and is ended by the base class. It belongs to the base class: do not dispose it. All that is recorded is submitted, commands of other Vulkan code included.</returns>
    /// <exception cref="InvalidOperationException">The caller is not in <see cref="RecordPresentCore"/>.</exception>
    protected CommandBuffer GetPresentCommandBuffer()
    {
        if (!_isRecordingPresent) throw new InvalidOperationException($"The command buffer is available only in {nameof(RecordPresentCore)}.");
        _presentCommands ??= new CommandBuffer(Device);
        if (_presentCommands.State == CommandBufferState.Ready) _presentCommands.Begin(CommandBufferBeginFlags.OneTime);
        return _presentCommands;
    }

    /// <summary>
    /// Gets the semaphore that the submission of the frame signals, for the target.
    /// </summary>
    /// <param name="imageIndex">The index of the image.</param>
    /// <returns>The semaphore, with a value for a timeline one, or <c>null</c>. A binary one must not be signaled: the target has consumed the previous signal.</returns>
    protected virtual SemaphoreOperation? GetPresentSemaphore(int imageIndex) => null;

    /// <summary>
    /// Gives an image to the target.
    /// </summary>
    /// <param name="imageIndex">The index of the image.</param>
    /// <param name="submission">The submission of the frame. The GPU may not have completed it: the target waits for the present semaphore, or this method waits for the token.</param>
    /// <returns>The status, returned by <see cref="Present"/>. The image now belongs to the target, or is free, whatever it is.</returns>
    /// <remarks>
    /// When this method throws, the image is still submitted, and <see cref="Present"/> can be called again. If this is not possible, call <see cref="Fault"/> before. The base class does it
    /// when the sync file of the present semaphore was already exported.
    /// </remarks>
    protected abstract SwapchainStatus PresentCore(int imageIndex, SubmissionToken submission);

    /// <summary>
    /// Takes back an image that was acquired and will not be presented, because of <see cref="Resize"/> or of the disposal.
    /// </summary>
    /// <param name="imageIndex">The index of the image.</param>
    /// <param name="submission">The last submission that uses the image, and the semaphores of the acquisition and of the present. They can be used again when it is completed.</param>
    protected virtual void CancelAcquireCore(int imageIndex, SubmissionToken submission)
    {
    }

    /// <summary>
    /// Creates images with a new size, prepares the target, then gives the images to <see cref="SetImages(ReadOnlySpan{SwapchainImage}, PixelFormat?, IDisposable?)"/>. If it does not call it, or throws, there is nothing to acquire until the next
    /// <see cref="Resize"/>.
    /// </summary>
    /// <param name="width">The width that is asked for, not 0.</param>
    /// <param name="height">The height that is asked for, not 0.</param>
    protected abstract void ResizeCore(uint width, uint height);

    /// <summary>
    /// Stops the target and disposes what the derived class owns. The base class then releases the images. It is called once, also when the constructor of the derived class has failed
    /// and calls <see cref="GraphicsObject.Dispose"/>, when the swapchain is faulted and when the device is lost. It must not throw.
    /// </summary>
    /// <remarks>
    /// If the target may still use an image, because it is in another process or could not be stopped, let something that lives longer dispose the result of <see cref="HoldImages"/>.
    /// </remarks>
    protected virtual void DisposeCore()
    {
    }

    /// <summary>
    /// Submits the frame: the description of the caller, with what the image needs.
    /// </summary>
    internal SubmissionToken Submit(scoped in SubmitDescription description)
    {
        ThrowIfNotUsable();
        if (State != SwapchainState.Acquired) throw new InvalidOperationException($"{nameof(Acquire)} must be called before the submission, which is the only one with this swapchain in the frame.");

        ref readonly var image = ref _images!.Images[_imageIndex];
        var isFirstUse = !_images.IsUsed[_imageIndex];
        try
        {
            _isRecordingPresent = true;
            RecordPresentCore(_imageIndex);
            _isRecordingPresent = false;
            var hasPresentCommands = _presentCommands is { State: not CommandBufferState.Ready };
            if (_presentCommands is { State: CommandBufferState.Recording }) _presentCommands.End();
            _presentSemaphore = GetOperation(GetPresentSemaphore(_imageIndex));

            LastSubmission = Device.Submit(new SubmitDescription
            {
                CommandBuffers = Append(ref _commandBuffers, description.CommandBuffers, _presentCommands!, hasPresentCommands),
                WaitSemaphores = Append(ref _waits, description.WaitSemaphores, _acquireSemaphore.GetValueOrDefault(), _acquireSemaphore is not null),
                SignalSemaphores = Append(ref _signals, description.SignalSemaphores, _presentSemaphore.GetValueOrDefault(), _presentSemaphore is not null),
                AcquiredTextures = Append(ref _acquired, description.AcquiredTextures, new(image.Texture, isFirstUse ? ExternalTextureState.Discarded : image.AcquireState), image.Texture.IsExternal),
                ReleasedTextures = Append(ref _released, description.ReleasedTextures, new(image.Texture, image.PresentState), image.Texture.IsExternal),
                SwapchainTexture = image.Texture
            });
            _images.IsUsed[_imageIndex] = true;

            // A frame without changes keeps the content of its image, when there is one: commands that only read a new image do not give it any
            foreach (var commands in description.CommandBuffers) _isRendered |= _imageAge > 0 || commands.HasWritten(image.Texture);
            State = SwapchainState.Submitted;
            return LastSubmission;
        }
        catch (GraphicsDeviceLostException exception)
        {
            Fault(exception);
            throw;
        }
        finally
        {
            _isRecordingPresent = false;
            if (_presentCommands is not null && _presentCommands.State != CommandBufferState.Ready) _presentCommands.Reset();
            Array.Clear(_commandBuffers);
        }
    }

    private protected override void OnDispose()
    {
        try
        {
            if (State != SwapchainState.Faulted) CancelFrame();
        }
        catch (GraphicsException)
        {
            // The device is lost, or the submission is not possible now. What the frame uses lives until the GPU has finished with it.
        }
        finally
        {
            try
            {
                DisposeCore();
            }
            finally
            {
                _images?.ReleaseAll();
                _presentCommands?.Dispose();
            }
        }
    }

    internal sealed override void DestroyNative()
    {
    }

    private void CancelFrame()
    {
        var hasImage = State is SwapchainState.Acquired or SwapchainState.Submitted;

        // What the target would have waited for, or what it signaled, must be consumed: the implementation can then use the semaphore again
        if (State == SwapchainState.Acquired)
        {
            LastSubmission = _acquireSemaphore is { } acquired ? Device.Submit(new SubmitDescription { WaitSemaphores = [acquired] }) : Device.Flush();
        }
        else if (State == SwapchainState.Submitted && _presentSemaphore is { Semaphore: { Kind: SemaphoreKind.Binary, IsConsumed: false } } presented)
        {
            LastSubmission = Device.Submit(new SubmitDescription { WaitSemaphores = [presented] });
        }
        State = SwapchainState.NeedsResize;
        if (hasImage) CancelAcquireCore(_imageIndex, LastSubmission);
    }

    private void OnFailure(Exception exception, bool hasNewImages)
    {
        if (exception is GraphicsDeviceLostException) Fault(exception);
        else if (hasNewImages && State == SwapchainState.Idle) State = SwapchainState.NeedsResize; // The target may not know the new images
    }

    private void ThrowIfNotUsable()
    {
        ThrowIfDisposed();
        if (_faultReason is not null) throw new GraphicsException("The swapchain is faulted: it can only be disposed.", _faultReason);
    }

    // In C#, "condition ? null : operation" is an operation without a semaphore, because a GraphicsSemaphore is converted to an operation
    private static SemaphoreOperation? GetOperation(SemaphoreOperation? operation) => operation?.Semaphore is null ? default(SemaphoreOperation?) : operation;

    private static ReadOnlySpan<T> Append<T>(ref T[] array, ReadOnlySpan<T> values, T last, bool hasLast)
    {
        if (!hasLast) return values;
        Util.EnsureArrayMinimumSize(ref array, values.Length + 1);
        values.CopyTo(array);
        array[values.Length] = last;
        return array.AsSpan(0, values.Length + 1);
    }

    /// <summary>
    /// The images of one <see cref="SetImages(ReadOnlySpan{SwapchainImage}, PixelFormat?, IDisposable?)"/>. Each texture has a reference, so that the resources are disposed after the last texture is destroyed.
    /// </summary>
    private sealed class ImageSet : GraphicsObject
    {
        private readonly IDisposable? _resources;
        private readonly Texture? _depth;

        // The number of the last frame presented, and of the one that each image contains: 0 when its content is not certain
        private readonly ulong[] _contents;
        private ulong _lastFrame;

        public ImageSet(GraphicsDevice device, ReadOnlySpan<SwapchainImage> images, PixelFormat? colorFormat, PixelFormat? depthFormat, IDisposable? resources)
        {
            Images = images.ToArray();
            IsUsed = new bool[images.Length];
            _contents = new ulong[images.Length];
            Framebuffers = new Framebuffer[images.Length];
            try
            {
                var first = Images[0].Texture;
                if (depthFormat is { } format)
                {
                    var description = TextureDescription.Texture2D(first.Width, first.Height, 1, 1, format, TextureUsage.DepthStencil, first.SampleCount);
                    device.ThrowIfInvalid(description, isExternal: false);
                    _depth = new Texture(device, description);
                }
                for (var i = 0; i < Framebuffers.Length; i++)
                {
                    var texture = Images[i].Texture;
                    if (colorFormat is { } renderFormat) device.ThrowIfCannotRender(texture, renderFormat);
                    var color = new FramebufferAttachmentDescription(texture, 0) { Format = colorFormat };
                    Framebuffers[i] = new Framebuffer(device, new FramebufferDescription(_depth is null ? null : new FramebufferAttachmentDescription(_depth, 0), [color]));
                }
            }
            catch
            {
                foreach (var framebuffer in Framebuffers) framebuffer?.Dispose();
                _depth?.Dispose();
                throw;
            }

            // Nothing fails from here: the images now belong to the set
            _resources = resources;
            foreach (var image in Images)
            {
                AddReference();
                image.Texture.Owner = this;
                image.Texture.Tracking!.GuardedTexture = image.Texture;
            }
        }

        public SwapchainImage[] Images { get; }

        public Framebuffer[] Framebuffers { get; }

        public bool[] IsUsed { get; }

        /// <summary>
        /// Gets the age of an acquired image. Its content is then not certain any more, until <see cref="OnPresented"/>.
        /// </summary>
        public int TakeContent(int imageIndex, bool isKept)
        {
            ref readonly var image = ref Images[imageIndex];
            var content = _contents[imageIndex];
            _contents[imageIndex] = 0;
            if (content == 0 || !isKept || (image.Texture.IsExternal && image.AcquireState.Layout == TextureLayout.Undefined)) return 0;
            return int.CreateSaturating(_lastFrame - content + 1);
        }

        public void OnPresented(int imageIndex, bool isShown, bool isRendered)
        {
            // The changes of a frame that is not shown would be missing in the count
            if (!isShown)
            {
                Array.Clear(_contents);
                return;
            }
            _lastFrame++;
            if (isRendered) _contents[imageIndex] = _lastFrame;
        }

        public void ReleaseAll()
        {
            foreach (var framebuffer in Framebuffers) framebuffer.Dispose();
            _depth?.Dispose();
            foreach (var image in Images) image.Texture.Dispose();
            Dispose();
        }

        internal override void Destroy()
        {
            try
            {
                _resources?.Dispose();
            }
            catch
            {
                // The caller is any code that releases an image: it can do nothing about it, and has other things to release
            }
        }
    }

    /// <summary>
    /// A reference on each image, which then keep the resources alive.
    /// </summary>
    private sealed class ImageLease : IDisposable
    {
        private SwapchainImage[]? _images;

        public ImageLease(SwapchainImage[] images)
        {
            foreach (var image in images) image.Texture.AddReference();
            _images = images;
        }

        public void Dispose()
        {
            foreach (var image in Interlocked.Exchange(ref _images, null) ?? []) image.Texture.ReleaseReference();
        }
    }
}
