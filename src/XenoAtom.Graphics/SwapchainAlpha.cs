// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>How the window system reads the alpha of the images of a swapchain.</summary>
public enum SwapchainAlpha
{
    /// <summary>The alpha is ignored, and nothing behind the window is seen through it.</summary>
    Opaque,

    /// <summary>
    /// What is behind the window is seen where the alpha is below 1. The colors are already multiplied by the alpha. The window systems mix the stored
    /// numbers, so they are multiplied after the encoding for sRGB, and not in linear light.
    /// </summary>
    Premultiplied,

    /// <summary>What is behind the window is seen where the alpha is below 1. The colors are not multiplied by the alpha.</summary>
    Straight,

    /// <summary>The window decides, for example with an attribute that the application has given it.</summary>
    Inherited,
}
