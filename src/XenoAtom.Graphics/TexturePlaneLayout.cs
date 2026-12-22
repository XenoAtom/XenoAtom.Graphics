// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// Where a memory plane of a texture is in its memory. The count of planes depends on the DRM format modifier: a compressed RGBA image can have one for the texels and one for the
/// metadata of the compression.
/// </summary>
/// <param name="Offset">The offset of the plane from the start of the memory, in bytes.</param>
/// <param name="RowPitch">The count of bytes between two rows, the stride of the plane.</param>
public readonly record struct TexturePlaneLayout(ulong Offset, ulong RowPitch);
