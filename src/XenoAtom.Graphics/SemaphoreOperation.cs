// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// A wait for a semaphore, or its signal, by a submission.
/// </summary>
/// <param name="Semaphore">The semaphore.</param>
/// <param name="Value">The value to wait for or to set, for a timeline semaphore. It is ignored for a binary one.</param>
public readonly record struct SemaphoreOperation(GraphicsSemaphore Semaphore, ulong Value = 0)
{
    /// <summary>
    /// Converts a binary semaphore.
    /// </summary>
    /// <param name="semaphore">The semaphore.</param>
    public static implicit operator SemaphoreOperation(GraphicsSemaphore semaphore) => new(semaphore);
}
