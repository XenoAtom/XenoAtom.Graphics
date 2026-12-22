// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// The Vulkan layout of an image outside of the library: see <see cref="ExternalTextureState"/>.
/// </summary>
/// <remarks>A layout other than <see cref="Undefined"/>, <see cref="General"/> and <see cref="PresentSource"/> requires a texture with the usage of its name.</remarks>
public enum TextureLayout
{
    /// <summary>The content of the image is lost when it is acquired (<c>VK_IMAGE_LAYOUT_UNDEFINED</c>). An image cannot be released in this layout.</summary>
    Undefined,

    /// <summary><c>VK_IMAGE_LAYOUT_GENERAL</c>, the usual layout of an image shared with something else than Vulkan.</summary>
    General,

    /// <summary><c>VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL</c>.</summary>
    ColorAttachment,

    /// <summary><c>VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL</c>.</summary>
    ShaderReadOnly,

    /// <summary><c>VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL</c>.</summary>
    TransferSource,

    /// <summary><c>VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL</c>.</summary>
    TransferDestination,

    /// <summary><c>VK_IMAGE_LAYOUT_PRESENT_SRC_KHR</c>, the layout of an image that a window system presents. It requires <see cref="GraphicsFeatures.Presentation"/>.</summary>
    PresentSource
}
