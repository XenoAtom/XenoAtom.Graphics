// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Numerics;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>Static HDR information about the content, not the screen on which it is shown.</summary>
/// <remarks>Leave unknown values at zero.</remarks>
public readonly record struct HdrMetadata
{
    /// <summary>Gets the CIE 1931 xy coordinates of the mastering display's red primary.</summary>
    public Vector2 Red { get; init; }

    /// <summary>Gets the CIE 1931 xy coordinates of the mastering display's green primary.</summary>
    public Vector2 Green { get; init; }

    /// <summary>Gets the CIE 1931 xy coordinates of the mastering display's blue primary.</summary>
    public Vector2 Blue { get; init; }

    /// <summary>Gets the CIE 1931 xy coordinates of the mastering display's white point.</summary>
    public Vector2 WhitePoint { get; init; }

    /// <summary>Gets the mastering display's black level in cd/m².</summary>
    public float MinLuminance { get; init; }

    /// <summary>Gets the mastering display's peak luminance in cd/m².</summary>
    public float MaxLuminance { get; init; }

    /// <summary>Gets the luminance of the brightest pixel in the content, in cd/m².</summary>
    public float MaxContentLightLevel { get; init; }

    /// <summary>Gets the highest average luminance of any frame, in cd/m².</summary>
    public float MaxFrameAverageLightLevel { get; init; }

    internal VkHdrMetadataEXT ToVulkan()
    {
        if (!IsValid(MinLuminance) || !IsValid(MaxLuminance) || (MaxLuminance != 0 && MinLuminance > MaxLuminance) ||
            !IsValid(MaxContentLightLevel) || !IsValid(MaxFrameAverageLightLevel))
        {
            throw new ArgumentException("HDR luminances must be finite and nonnegative. The minimum cannot exceed the maximum.");
        }

        return new VkHdrMetadataEXT
        {
            displayPrimaryRed = ToColor(Red),
            displayPrimaryGreen = ToColor(Green),
            displayPrimaryBlue = ToColor(Blue),
            whitePoint = ToColor(WhitePoint),
            minLuminance = MinLuminance,
            maxLuminance = MaxLuminance,
            maxContentLightLevel = MaxContentLightLevel,
            maxFrameAverageLightLevel = MaxFrameAverageLightLevel
        };

        static bool IsValid(float value) => float.IsFinite(value) && value >= 0;

        static VkXYColorEXT ToColor(Vector2 point)
        {
            if (!IsValid(point.X) || !IsValid(point.Y) || point.X + point.Y > 1)
                throw new ArgumentException("HDR chromaticity coordinates must be nonnegative and sum to at most 1.");
            return new VkXYColorEXT { x = point.X, y = point.Y };
        }
    }
}
