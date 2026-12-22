// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// What a device can do with an external texture: see <see cref="GraphicsAdapter.TryGetExternalTextureProperties(in TextureDescription, ExternalMemoryHandleType, ulong?, out ExternalTextureProperties)"/>.
/// </summary>
/// <param name="IsImportable"><c>true</c> when the memory can be imported.</param>
/// <param name="IsExportable"><c>true</c> when the memory can be exported.</param>
/// <param name="IsDedicatedOnly"><c>true</c> when the memory must be allocated for the texture only. The library always does it.</param>
/// <param name="MaxWidth">The maximum width.</param>
/// <param name="MaxHeight">The maximum height.</param>
public readonly record struct ExternalTextureProperties(bool IsImportable, bool IsExportable, bool IsDedicatedOnly, uint MaxWidth, uint MaxHeight);
