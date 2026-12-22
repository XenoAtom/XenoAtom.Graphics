// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// Who uses an external texture while the device does not.
/// </summary>
public enum ExternalTextureOwner
{
    /// <summary>The same queue family of the same device: only the layout changes. It is also right for an image whose content is not kept.</summary>
    None,

    /// <summary>Another Vulkan device with the same driver, in this process or in another one (<c>VK_QUEUE_FAMILY_EXTERNAL</c>).</summary>
    External,

    /// <summary>
    /// Anything else: another GPU, the display, a video decoder, the CPU (<c>VK_QUEUE_FAMILY_FOREIGN_EXT</c>). It requires <see cref="GraphicsFeatures.ForeignQueueFamily"/>.
    /// </summary>
    Foreign
}
