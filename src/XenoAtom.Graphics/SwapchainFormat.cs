// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>A native image format and color space offered together by a surface.</summary>
/// <param name="Format">The pixel format of the images, not necessarily that of the render view.</param>
/// <param name="ColorSpace">How the display interprets the stored values.</param>
public readonly record struct SwapchainFormat(PixelFormat Format, SwapchainColorSpace ColorSpace);
