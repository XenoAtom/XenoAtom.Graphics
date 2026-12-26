// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>How the display interprets the colors stored in a swapchain image.</summary>
/// <remarks>
/// Vulkan does not report headroom. On macOS read <c>NSScreen.maximumExtendedDynamicRangeColorComponentValue</c>.
/// On Windows divide <c>AdvancedColorInfo.MaxLuminanceInNits</c> by <c>SdrWhiteLevelInNits</c>.
/// On Wayland estimate headroom from the output image description in <c>color-management-v1</c> when available.
/// Divide the target maximum luminance by the reference white luminance. A PQ description can specify 10,000 cd/m²
/// even on a dimmer screen. X11 has no standard live headroom query. Recheck when the screen or brightness changes.
/// </remarks>
public enum SwapchainColorSpace
{
    /// <summary>Nonlinear sRGB. White (1, 1, 1) is the screen's normal SDR white.</summary>
    Srgb,

    /// <summary>Display P3 primaries with the sRGB curve. White (1, 1, 1) is the screen's normal SDR white.</summary>
    DisplayP3,

    /// <summary>
    /// Extended linear sRGB in 16-bit floats. On Windows, (1, 1, 1) encodes 80 cd/m² in HDR mode and normal screen white in SDR mode.
    /// On macOS it means normal screen white without EDR metadata. With HDR metadata, KosmicKrisp sets an optical output
    /// scale of 1, so (1, 1, 1) represents 1 cd/m² on the reference display before system tone mapping.
    /// </summary>
    ScRgb,

    /// <summary>Rec. 2020 with the absolute PQ (ST 2084) curve. White (1, 1, 1) means 10,000 cd/m², not the peak of the screen.</summary>
    Rec2020Pq,

    /// <summary>Rec. 2020 with the relative HLG curve. White (1, 1, 1) is peak signal white. Its luminance depends on the display.</summary>
    Rec2020Hlg
}
