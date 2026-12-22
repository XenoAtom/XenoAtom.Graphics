// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// A DRM format modifier that a device supports for a pixel format: see <see cref="GraphicsAdapter.GetDrmFormatModifiers"/>.
/// </summary>
/// <param name="Modifier">The modifier. 0 is the linear one.</param>
/// <param name="PlaneCount">The count of memory planes of the textures with this modifier.</param>
/// <param name="Usage">What the textures with this modifier can do.</param>
public readonly record struct DrmFormatModifierProperties(ulong Modifier, int PlaneCount, TextureUsage Usage);
