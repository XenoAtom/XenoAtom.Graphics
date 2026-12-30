// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// The kinds of handles that share a semaphore with another device, API or process.
/// </summary>
public enum ExternalSemaphoreHandleType
{
    /// <summary>
    /// A POSIX file descriptor of the semaphore itself, that only the same driver and the same device understand. It requires
    /// <see cref="GraphicsFeatures.ExternalSemaphoreFd"/>.
    /// </summary>
    OpaqueFd,

    /// <summary>
    /// A file descriptor of a Linux sync file: one signal of a binary semaphore, that other drivers and devices understand. -1 means that the signal is already done. It
    /// requires <see cref="GraphicsFeatures.ExternalSemaphoreFd"/>.
    /// </summary>
    SyncFd,

    /// <summary>
    /// A Windows NT handle of the semaphore itself, that only the same driver and the same device understand. It requires
    /// <see cref="GraphicsFeatures.ExternalSemaphoreWin32"/>.
    /// </summary>
    OpaqueWin32,

    /// <summary>
    /// A Windows NT handle of a Direct3D 11 or Direct3D 12 shared fence, shared as a timeline semaphore. It requires
    /// <see cref="GraphicsFeatures.ExternalSemaphoreWin32"/>.
    /// </summary>
    D3D11Fence,

    /// <summary>A Metal shared event for a timeline semaphore on macOS. It requires <see cref="GraphicsFeatures.MetalObjects"/>.</summary>
    MTLSharedEvent
}
