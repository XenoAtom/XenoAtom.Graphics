// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// The image that an implementation of <see cref="Swapchain"/> has acquired.
/// </summary>
/// <param name="ImageIndex">The index of the image, among the ones given to <see cref="Swapchain.SetImages(System.ReadOnlySpan{SwapchainImage}, PixelFormat?, System.IDisposable?)"/>.</param>
/// <param name="WaitSemaphore">
/// What the GPU waits for before it renders to the image, or <c>null</c> when the image is already free. The base class always consumes it with a submission, also when the frame is
/// abandoned.
/// </param>
public readonly record struct SwapchainAcquisition(int ImageIndex, SemaphoreOperation? WaitSemaphore = null);
