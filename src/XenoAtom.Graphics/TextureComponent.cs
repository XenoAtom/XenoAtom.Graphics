// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// What a shader reads for one component of a texture. See <see cref="TextureSwizzle"/>.
/// </summary>
public enum TextureComponent : byte
{
    // These are the values of VkComponentSwizzle

    /// <summary>
    /// The component itself.
    /// </summary>
    Identity,

    /// <summary>
    /// The value 0.
    /// </summary>
    Zero,

    /// <summary>
    /// The value 1.
    /// </summary>
    One,

    /// <summary>
    /// The red component of the texture.
    /// </summary>
    Red,

    /// <summary>
    /// The green component of the texture.
    /// </summary>
    Green,

    /// <summary>
    /// The blue component of the texture.
    /// </summary>
    Blue,

    /// <summary>
    /// The alpha component of the texture.
    /// </summary>
    Alpha,
}
