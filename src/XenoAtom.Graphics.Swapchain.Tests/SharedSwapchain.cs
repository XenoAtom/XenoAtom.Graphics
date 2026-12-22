// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// A swapchain whose images are read by a compositor without a copy: the memory of the images is sent once, then each frame sends a fence and receives another one.
/// </summary>
internal sealed class SharedSwapchain : Swapchain
{
    private const int FrameCount = 3;
    private const TextureUsage Usage = TextureUsage.RenderTarget | TextureUsage.TransferSource;

    private readonly Compositor _compositor;
    private readonly Frame[] _frames = new Frame[FrameCount];
    private readonly GraphicsSemaphore? _timeline;
    private readonly GraphicsSemaphore? _compositorTimeline;
    private long _surface;
    private ulong _frameNumber;
    private int _nextFrame;

    public SharedSwapchain(GraphicsDevice device, Compositor compositor, uint width, uint height) : base(device)
    {
        _compositor = compositor;
        try
        {
            if (compositor.Mode.UsesSyncFiles)
            {
                for (var i = 0; i < FrameCount; i++)
                {
                    _frames[i].Acquired = device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary));
                    _frames[i].Rendered = device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary) { ExportType = ExternalSemaphoreHandleType.SyncFd });
                }
            }
            else
            {
                _timeline = device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline) { ExportType = compositor.Mode.Semaphore });
                _compositorTimeline = device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
                var handle = _timeline.ExportHandle();
                var compositorHandle = compositor.Connect(handle);
                _compositorTimeline.ImportHandle(compositor.Mode.Semaphore, compositorHandle);
                NativeHandle.Close(handle);
                NativeHandle.Close(compositorHandle);
            }
            compositor.SurfaceReleased = ReleaseSurface;
            Resize(width, height);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>The retired surfaces that the compositor still shows.</summary>
    public int RetiredCount { get; private set; }

    protected override void ResizeCore(uint width, uint height)
    {
        var description = TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, Usage);
        var textures = new Texture[FrameCount];
        var images = new SharedImage[FrameCount];
        try
        {
            for (var i = 0; i < FrameCount; i++)
            {
                var export = new TextureExportDescription(_compositor.Mode.Memory);
                if (_compositor.Mode.Memory == ExternalMemoryHandleType.DmaBuf)
                {
                    export = export with { DrmFormatModifiers = Array.ConvertAll(Device.Adapter.GetDrmFormatModifiers(description.Format), modifier => modifier.Modifier) };
                }
                var texture = textures[i] = Device.CreateExportableTexture(description, export);
                var planes = new TexturePlaneLayout[texture.PlaneCount];
                for (var plane = 0; plane < planes.Length; plane++) planes[plane] = texture.GetPlaneLayout(plane);
                images[i] = new SharedImage(texture.ExportMemory(out var memoryInfo), memoryInfo, texture.DrmFormatModifier, planes);
            }

            _surface = SetImages(Array.ConvertAll(textures, texture => new SwapchainImage(texture, Compositor.SharedState)), null, null);
            _compositor.Attach(_surface, description, images);
        }
        finally
        {
            foreach (var image in images)
            {
                if (image.Memory != 0) NativeHandle.Close(image.Memory);
            }
        }

        // The compositor has not used the new images yet
        for (var i = 0; i < FrameCount; i++)
        {
            CloseFence(ref _frames[i]);
            _frames[i].HasFence = false;
        }
    }

    protected override SwapchainStatus AcquireCore(TimeSpan timeout, out SwapchainAcquisition acquisition)
    {
        ref var frame = ref _frames[_nextFrame];
        acquisition = default;

        // The CPU is not more than the count of images ahead of the GPU, and the semaphores of the frame are free
        if (!frame.LastUse.Wait(timeout)) return SwapchainStatus.Timeout;

        SemaphoreOperation? wait = null;
        if (frame.HasFence)
        {
            if (_compositorTimeline is not null)
            {
                wait = new(_compositorTimeline, (ulong)frame.Fence);
            }
            else
            {
                frame.Acquired!.ImportHandle(ExternalSemaphoreHandleType.SyncFd, frame.Fence);
                CloseFence(ref frame);
                wait = frame.Acquired!;
            }
            frame.HasFence = false;
        }
        acquisition = new SwapchainAcquisition(_nextFrame, wait);
        _nextFrame = (_nextFrame + 1) % FrameCount;
        return SwapchainStatus.Success;
    }

    protected override SemaphoreOperation? GetPresentSemaphore(int imageIndex) => _timeline is null ? _frames[imageIndex].Rendered! : new SemaphoreOperation(_timeline, ++_frameNumber);

    protected override SwapchainStatus PresentCore(int imageIndex, SubmissionToken submission)
    {
        ref var frame = ref _frames[imageIndex];
        frame.LastUse = submission;
        var fence = _timeline is null ? frame.Rendered!.ExportHandle() : (nint)_frameNumber;
        try
        {
            frame.Fence = _compositor.Commit(_surface, imageIndex, fence);
            frame.HasFence = true;
        }
        finally
        {
            if (_timeline is null) NativeHandle.Close(fence);
        }
        return SwapchainStatus.Success;
    }

    protected override void CancelAcquireCore(int imageIndex, SubmissionToken submission) => _frames[imageIndex].LastUse = submission;

    // The compositor shows an image of the old surface until the first frame of the new one
    protected override void OnImagesRetired(long generation) => RetiredCount++;

    protected override void DisposeCore()
    {
        _compositor.SurfaceReleased = null;
        for (var i = 0; i < FrameCount; i++)
        {
            CloseFence(ref _frames[i]);
            _frames[i].Acquired?.Dispose();
            _frames[i].Rendered?.Dispose();
        }
        _timeline?.Dispose();
        _compositorTimeline?.Dispose();
    }

    private void ReleaseSurface(long surface)
    {
        RetiredCount--;
        ReleaseImages(surface);
    }

    private void CloseFence(ref Frame frame)
    {
        if (frame.HasFence && _timeline is null) NativeHandle.Close(frame.Fence);
    }

    private struct Frame
    {
        // What the application waits for, and what it signals, when the fences are sync files
        public GraphicsSemaphore? Acquired;
        public GraphicsSemaphore? Rendered;

        // The fence of the compositor: a sync file or a value of its timeline
        public nint Fence;
        public bool HasFence;
        public SubmissionToken LastUse;
    }
}
