// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// The result of <see cref="Swapchain.Acquire()"/> and <see cref="Swapchain.Present"/>.
/// </summary>
public enum SwapchainStatus
{
    /// <summary>The image is acquired, or presented.</summary>
    Success,

    /// <summary>The image is acquired, or presented, but the images do not match the target exactly any more: <see cref="Swapchain.Resize"/> should be called.</summary>
    Suboptimal,

    /// <summary>No image is available in time. Nothing is acquired.</summary>
    Timeout,

    /// <summary>The images cannot be used any more: <see cref="Swapchain.Resize"/> must be called. Nothing is acquired, or the presented image is not shown.</summary>
    OutOfDate,

    /// <summary>The target does not exist any more: the swapchain must be disposed.</summary>
    SurfaceLost
}
