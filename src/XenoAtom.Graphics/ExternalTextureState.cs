// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// The state of an external texture outside of the library: how the other side left it when it is acquired, or must find it when it is released.
/// </summary>
/// <param name="Layout">The layout of the image.</param>
/// <param name="Owner">Who uses the texture outside.</param>
public readonly record struct ExternalTextureState(TextureLayout Layout, ExternalTextureOwner Owner = ExternalTextureOwner.None)
{
    /// <summary>
    /// The state of a texture whose content is not needed: the first time that it is acquired, or each time that it is rendered from scratch.
    /// </summary>
    public static readonly ExternalTextureState Discarded = new(TextureLayout.Undefined);
}
