// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// An image given to the base class by an implementation of <see cref="Swapchain"/>: see <see cref="Swapchain.SetImages(System.ReadOnlySpan{SwapchainImage}, PixelFormat?, System.IDisposable?)"/>.
/// </summary>
/// <param name="Texture">A texture with <see cref="TextureUsage.RenderTarget"/>.</param>
/// <param name="PresentState">The state that the target of the swapchain needs: each frame releases an external texture in this state. It is ignored for another texture.</param>
public readonly record struct SwapchainImage(Texture Texture, ExternalTextureState PresentState)
{
    /// <summary>
    /// Creates an image that is not external: the target never uses it, because the swapchain copies it.
    /// </summary>
    /// <param name="texture">A texture with <see cref="TextureUsage.RenderTarget"/>.</param>
    public SwapchainImage(Texture texture) : this(texture, default)
    {
    }

    /// <summary>
    /// Gets the state in which the target gives the texture back, to keep its content from one use to the next: see <see cref="SwapchainAcquisition.IsContentKept"/>. By default, the content is discarded, as it is by the first use.
    /// </summary>
    public ExternalTextureState AcquireState { get; init; }
}
