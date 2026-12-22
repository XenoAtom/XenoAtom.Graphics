// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// Gives an external texture to the device, or gives it back, in a submission: see <see cref="SubmitDescription.AcquiredTextures"/> and
/// <see cref="SubmitDescription.ReleasedTextures"/>.
/// </summary>
/// <param name="Texture">The texture, whose <see cref="Graphics.Texture.IsExternal"/> is <c>true</c>.</param>
/// <param name="State">The state outside of the library: the current one of an acquired texture, the next one of a released texture.</param>
public readonly record struct ExternalTextureTransfer(Texture Texture, ExternalTextureState State);
