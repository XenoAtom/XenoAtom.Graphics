// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;

namespace XenoAtom.Graphics;

/// <summary>
/// How a recording of a <see cref="CommandBuffer"/> will be submitted.
/// </summary>
[Flags]
public enum CommandBufferBeginFlags
{
    /// <summary>
    /// The recording can be submitted several times. The GPU must have completed a submission before the next one.
    /// </summary>
    None = 0,

    /// <summary>
    /// The recording is submitted once.
    /// </summary>
    OneTime = 1 << 0,

    /// <summary>
    /// The recording can be submitted again while the GPU still executes it.
    /// </summary>
    Simultaneous = 1 << 1
}
