// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// Describes a <see cref="GraphicsSemaphore"/>: see <see cref="GraphicsDevice.CreateSemaphore"/>.
/// </summary>
/// <param name="Kind">The kind of the semaphore.</param>
public readonly record struct SemaphoreDescription(SemaphoreKind Kind)
{
    /// <summary>
    /// Gets the first value of a timeline semaphore.
    /// </summary>
    public ulong InitialValue { get; init; }

    /// <summary>
    /// Gets the kind of the handles that the semaphore can export, or <c>null</c>.
    /// </summary>
    public ExternalSemaphoreHandleType? ExportType { get; init; }
}
