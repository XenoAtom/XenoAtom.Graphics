// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// The state of a <see cref="CommandBuffer"/>. It does not say whether the GPU has completed the commands: see <see cref="SubmissionToken"/>.
/// </summary>
public enum CommandBufferState
{
    /// <summary>
    /// There is no recording: <see cref="CommandBuffer.Begin()"/> can be called.
    /// </summary>
    Ready,

    /// <summary>
    /// The commands can be recorded, until <see cref="CommandBuffer.End"/>.
    /// </summary>
    Recording,

    /// <summary>
    /// The recording can be submitted. <see cref="CommandBuffer.Begin()"/> replaces it.
    /// </summary>
    Recorded
}
