// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Linq;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// A swapchain whose images are read by a compositor without a copy: the memory of the images is sent once, then each frame sends a fence and receives another one.
/// </summary>
internal sealed class SharedSwapchain : Swapchain
{
    private const int FrameCount = 3;
    internal const TextureUsage Usage = TextureUsage.RenderTarget | TextureUsage.TransferSource | TextureUsage.TransferDestination;

    private readonly Compositor _compositor;
    private readonly PixelFormat? _colorFormat;
    private readonly Frame[] _frames = new Frame[FrameCount];
    private readonly GraphicsSemaphore? _timeline;
    private readonly GraphicsSemaphore? _compositorTimeline;

    // The images that the compositor knows: the ones of the current surface, and of the old ones that it may still show. They are held until it has finished with them.
    private readonly Dictionary<long, IDisposable> _surfaces = new();
    private long _surface;
    private bool _isSurfaceShown;

    private ulong _frameNumber;
    private int _nextFrame;

    public SharedSwapchain(GraphicsDevice device, Compositor compositor, uint width, uint height, PixelFormat? colorFormat = null) : base(device)
    {
        _compositor = compositor;
        _colorFormat = colorFormat;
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
                ConnectTimelines(_timeline, _compositorTimeline);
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
    public int RetiredCount => _surfaces.Keys.Count(surface => surface != _surface);

    protected override void ResizeCore(uint width, uint height)
    {
        var description = TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, _colorFormat is null ? Usage : Usage | TextureUsage.MutableFormat);
        var surface = _surface + 1;
        var isAttached = false;
        var textures = new List<Texture>();
        try
        {
            for (var i = 0; i < FrameCount; i++)
            {
                var export = new TextureExportDescription(_compositor.Mode.Memory) { DrmFormatModifiers = _compositor.Mode.Modifiers };
                textures.Add(Device.CreateExportableTexture(description, export));
            }
            Attach(surface, description, textures);
            isAttached = true;

            // Last: from here, the images belong to the base class and the next frame uses them
            SetImages(textures.Select(texture => new SwapchainImage(texture, Compositor.SharedState) { AcquireState = Compositor.SharedState }).ToArray(), _colorFormat, null, null);
        }
        catch
        {
            if (isAttached) _compositor.Detach(surface);
            foreach (var texture in textures) texture.Dispose();
            throw;
        }

        // The compositor shows the old surface until the first frame of the new one. It never releases a surface that it has not shown.
        var previous = _surface;
        _surface = surface;
        _surfaces.Add(surface, HoldImages());
        if (previous != 0 && !_isSurfaceShown)
        {
            _compositor.Detach(previous);
            ReleaseSurface(previous);
        }
        _isSurfaceShown = false;

        // The compositor has not used the new images yet
        for (var i = 0; i < FrameCount; i++) CloseFence(ref _frames[i]);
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
                wait = frame.Acquired!;
            }
            CloseFence(ref frame);
        }
        acquisition = new SwapchainAcquisition(_nextFrame, wait) { IsContentKept = true }; // The compositor only reads it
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
            _isSurfaceShown = true;
        }
        finally
        {
            if (_timeline is null) NativeHandle.Close(fence);
        }
        return SwapchainStatus.Success;
    }

    protected override void CancelAcquireCore(int imageIndex, SubmissionToken submission) => _frames[imageIndex].LastUse = submission;

    protected override void DisposeCore()
    {
        _compositor.SurfaceReleased = null;
        foreach (var (surface, images) in _surfaces)
        {
            _compositor.Detach(surface);
            images.Dispose();
        }
        _surfaces.Clear();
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
        if (_surfaces.Remove(surface, out var images)) images.Dispose();
    }

    private void Attach(long surface, in TextureDescription description, List<Texture> textures)
    {
        var images = new List<SharedImage>();
        try
        {
            foreach (var texture in textures)
            {
                var planes = new TexturePlaneLayout[texture.PlaneCount];
                for (var plane = 0; plane < planes.Length; plane++) planes[plane] = texture.GetPlaneLayout(plane);
                images.Add(new SharedImage(texture.ExportMemory(out var memoryInfo), memoryInfo, texture.DrmFormatModifier, planes));
            }
            _compositor.Attach(surface, description, images.ToArray());
        }
        finally
        {
            foreach (var image in images) NativeHandle.Close(image.Memory);
        }
    }

    private void ConnectTimelines(GraphicsSemaphore timeline, GraphicsSemaphore compositorTimeline)
    {
        nint compositorHandle;
        var handle = timeline.ExportHandle();
        try
        {
            compositorHandle = _compositor.Connect(handle);
        }
        finally
        {
            NativeHandle.Close(handle);
        }
        try
        {
            compositorTimeline.ImportHandle(_compositor.Mode.Semaphore, compositorHandle);
        }
        finally
        {
            NativeHandle.Close(compositorHandle);
        }
    }

    private void CloseFence(ref Frame frame)
    {
        if (frame.HasFence && _timeline is null) NativeHandle.Close(frame.Fence);
        frame.HasFence = false;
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
