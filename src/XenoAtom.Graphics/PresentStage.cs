// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// The display event reported by <see cref="SurfaceSwapchain.ReadPresentTimings"/>.
/// </summary>
public enum PresentStage
{
    /// <summary>Presentation timing is disabled or not supported by the active swapchain.</summary>
    None = 0,

    /// <summary>The first pixel of the presented image became visible on the display (<c>VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_VISIBLE_BIT_EXT</c>).</summary>
    FirstPixelVisible = 1,

    /// <summary>The first pixel of the presented image left the presentation engine for the display (<c>VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_OUT_BIT_EXT</c>).</summary>
    FirstPixelOut = 2,

    /// <summary>The display time reported by the driver through <c>VK_GOOGLE_display_timing</c>.</summary>
    DriverReported = 3
}
