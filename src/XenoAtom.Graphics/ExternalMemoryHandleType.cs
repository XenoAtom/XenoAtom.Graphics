// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// The kinds of handles that share the memory of a texture with another device, API or process.
/// </summary>
public enum ExternalMemoryHandleType
{
    /// <summary>
    /// A POSIX file descriptor that only the same driver and the same device understand. It requires <see cref="GraphicsFeatures.ExternalMemoryFd"/>.
    /// </summary>
    OpaqueFd,

    /// <summary>
    /// A file descriptor of a Linux dma-buf, that other drivers and devices understand. It requires <see cref="GraphicsFeatures.ExternalMemoryDmaBuf"/>.
    /// </summary>
    DmaBuf,

    /// <summary>
    /// A Windows NT handle that only the same driver and the same device understand. It requires <see cref="GraphicsFeatures.ExternalMemoryWin32"/>.
    /// </summary>
    OpaqueWin32,

    /// <summary>
    /// A Windows NT handle of a Direct3D 11 shared texture (import only). It requires <see cref="GraphicsFeatures.ExternalMemoryWin32"/>.
    /// </summary>
    D3D11Texture,

    /// <summary>An IOSurfaceRef for a 2D image on macOS. It requires <see cref="GraphicsFeatures.MetalObjects"/>.</summary>
    IOSurface
}
