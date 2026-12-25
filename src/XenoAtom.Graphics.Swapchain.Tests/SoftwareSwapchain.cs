// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// A swapchain that copies each image to a memory of the CPU, as a display server does with a software Vulkan driver.
/// </summary>
internal sealed class SoftwareSwapchain : Swapchain
{
    private const int FrameCount = 2;
    private const TextureUsage Usage = TextureUsage.RenderTarget;

    // The copies of the images that the CPU reads
    private Texture[] _staging = [];
    private int _nextFrame;

    private readonly PixelFormat? _colorFormat;

    public SoftwareSwapchain(GraphicsDevice device, uint width, uint height, PixelFormat? depthFormat, PixelFormat? colorFormat = null) : base(device)
    {
        DepthFormat = depthFormat;
        _colorFormat = colorFormat;
        try
        {
            Resize(width, height);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public PixelFormat? DepthFormat { get; }

    /// <summary>
    /// The memory of the display, without padding between the rows.
    /// </summary>
    public byte[] Display { get; private set; } = [];

    protected override void ResizeCore(uint width, uint height)
    {
        var description = TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, _colorFormat is null ? Usage : Usage | TextureUsage.MutableFormat);
        var display = new byte[width * height * 4];
        var staging = new Texture[FrameCount];
        var textures = new Texture[FrameCount];
        try
        {
            for (var i = 0; i < FrameCount; i++)
            {
                staging[i] = Device.CreateTexture(description with { Usage = TextureUsage.Staging });
                textures[i] = Device.CreateTexture(description);
            }

            // Last: from here, the images belong to the base class and the next frame uses them
            SetImages(Array.ConvertAll(textures, texture => new SwapchainImage(texture)), _colorFormat, DepthFormat, null);
        }
        catch
        {
            foreach (var texture in staging) texture?.Dispose();
            foreach (var texture in textures) texture?.Dispose();
            throw;
        }
        foreach (var texture in _staging) texture.Dispose();
        _staging = staging;
        Display = display;
    }

    protected override SwapchainStatus AcquireCore(TimeSpan timeout, out SwapchainAcquisition acquisition)
    {
        // PresentCore waits for the GPU: an image is always free. The copies do not change it.
        acquisition = new SwapchainAcquisition(_nextFrame) { IsContentKept = true };
        _nextFrame = (_nextFrame + 1) % FrameCount;
        return SwapchainStatus.Success;
    }

    protected override void RecordPresentCore(int imageIndex) => GetPresentCommandBuffer().CopyTexture(GetImage(imageIndex), _staging[imageIndex]);

    protected override unsafe SwapchainStatus PresentCore(int imageIndex, SubmissionToken submission)
    {
        submission.Wait();
        var staging = _staging[imageIndex];
        var map = Device.Map(staging, MapMode.Read);
        var rowSize = (int)staging.Width * 4;
        for (var y = 0; y < staging.Height; y++)
        {
            new ReadOnlySpan<byte>((byte*)map.Data + y * map.RowPitch, rowSize).CopyTo(Display.AsSpan(y * rowSize));
        }
        Device.Unmap(staging);
        return SwapchainStatus.Success;
    }

    protected override void DisposeCore()
    {
        foreach (var texture in _staging) texture.Dispose();
    }
}
