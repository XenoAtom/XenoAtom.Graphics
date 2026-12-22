// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;

namespace XenoAtom.Graphics;

/// <summary>
/// Describes a submission with more than command buffers: see <see cref="GraphicsDevice.Submit(in SubmitDescription)"/>.
/// </summary>
public readonly ref struct SubmitDescription
{
    /// <summary>
    /// Gets the command buffers, in their order of execution. May be empty.
    /// </summary>
    public ReadOnlySpan<CommandBuffer> CommandBuffers { get; init; }

    /// <summary>
    /// Gets the semaphores to wait for before any command.
    /// </summary>
    public ReadOnlySpan<SemaphoreOperation> WaitSemaphores { get; init; }

    /// <summary>
    /// Gets the semaphores to signal after all the commands.
    /// </summary>
    public ReadOnlySpan<SemaphoreOperation> SignalSemaphores { get; init; }

    /// <summary>
    /// Gets the external textures that the outside gives to the device, before the command buffers. The device keeps them until a submission releases them.
    /// </summary>
    public ReadOnlySpan<ExternalTextureTransfer> AcquiredTextures { get; init; }

    /// <summary>
    /// Gets the external textures that the device gives to the outside, after the command buffers.
    /// </summary>
    public ReadOnlySpan<ExternalTextureTransfer> ReleasedTextures { get; init; }

    /// <summary>
    /// Gets the swapchain whose acquired image is the target of the command buffers, or <c>null</c>. It adds what the image needs to the submission: see <see cref="Graphics.Swapchain"/>.
    /// </summary>
    public Swapchain? Swapchain { get; init; }

    /// <summary>
    /// The acquired image, set only by its swapchain.
    /// </summary>
    internal Texture? SwapchainTexture { get; init; }

    /// <summary>
    /// True to submit something even when all the rest is empty.
    /// </summary>
    internal bool IsMarker { get; init; }
}
