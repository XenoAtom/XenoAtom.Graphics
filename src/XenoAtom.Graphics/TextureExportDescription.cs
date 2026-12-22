// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// Describes how the memory of a new texture can be exported: see <see cref="GraphicsDevice.CreateExportableTexture"/>.
/// </summary>
/// <param name="HandleType">The kind of the handles to export.</param>
public readonly record struct TextureExportDescription(ExternalMemoryHandleType HandleType)
{
    /// <summary>
    /// Gets the DRM format modifiers that the importer accepts, among which the driver chooses the best one: see <see cref="Texture.DrmFormatModifier"/>. It is only for
    /// <see cref="ExternalMemoryHandleType.DmaBuf"/>. When it is <c>null</c>, the memory of a dma-buf is linear.
    /// </summary>
    /// <remarks>The ones that the device does not support with the description of the texture are ignored.</remarks>
    public ulong[]? DrmFormatModifiers { get; init; }
}
