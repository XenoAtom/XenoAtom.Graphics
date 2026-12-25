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
public readonly record struct SwapchainAcquisition(int ImageIndex, SemaphoreOperation? WaitSemaphore = null)
{
    /// <summary>
    /// Gets a value indicating whether the image still has the content of its last frame: <see cref="Swapchain.ImageAge"/> then says how old it is. It is <c>false</c> by default.
    /// </summary>
    /// <remarks>
    /// <para>Set it only when neither the target nor <see cref="Swapchain.RecordPresentCore"/> has written to the image since the frame was rendered. The base class knows the rest: the first use of an
    /// image, the frames that are not presented and the new images need nothing here.</para>
    /// <para>An external texture also needs a <see cref="SwapchainImage.AcquireState"/>: without it, the content is discarded, and this value is ignored.</para>
    /// </remarks>
    public bool IsContentKept { get; init; }
}
