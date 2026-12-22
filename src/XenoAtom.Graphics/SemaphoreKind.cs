// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// The kinds of <see cref="GraphicsSemaphore"/>.
/// </summary>
public enum SemaphoreKind
{
    /// <summary>Signaled or not. Each signal is consumed by one wait, and only the GPU signals it and waits for it.</summary>
    Binary,

    /// <summary>A number that only increases. A wait is for a value, and any count of waits, of the GPU or of the CPU, can wait for the same one.</summary>
    Timeline
}
