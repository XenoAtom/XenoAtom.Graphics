// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// Where a <see cref="Swapchain"/> is in its frame.
/// </summary>
public enum SwapchainState
{
    /// <summary>The next image can be acquired.</summary>
    Idle,

    /// <summary>An image is acquired. A submission with the swapchain can render to it.</summary>
    Acquired,

    /// <summary>The commands of the image are submitted. It can be presented.</summary>
    Submitted,

    /// <summary>There is no image to acquire until a <see cref="Swapchain.Resize"/> that succeeds: the last one failed, or the size is empty.</summary>
    NeedsResize,

    /// <summary>The swapchain can only be disposed.</summary>
    Faulted
}
