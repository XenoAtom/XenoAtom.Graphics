// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using XenoAtom.Graphics.Vk;

namespace XenoAtom.Graphics;

/// <summary>
/// Identifies a recording of a <see cref="CommandBuffer"/>, to know when nothing can execute its commands any more.
/// </summary>
/// <remarks>
/// <para>The library keeps alive the resources that a recording uses, but not a part of their content. Code that shares a buffer or a texture between many uses, such as an atlas, keeps the
/// tokens of the recordings that read a place, and writes this place again once they are all released. The recordings are not released in the order in which they began: the token of the last
/// one says nothing about the others.</para>
/// <para>A <see cref="SubmissionToken"/> does not say it: a recording may not be submitted yet, may be submitted again, or may never be submitted.</para>
/// <para>The default value is always released. Two tokens are equal when they identify the same recording. All the members can be used from any thread, also after the disposal of the
/// command buffer and of the device.</para>
/// </remarks>
public readonly record struct RecordingToken
{
    private readonly CommandRecording? _recording;
    private readonly ulong _generation;

    internal RecordingToken(CommandRecording recording)
    {
        _recording = recording;
        _generation = recording.Generation;
    }

    /// <summary>
    /// Gets a value indicating whether the recording is released: its command buffer has let go of it, and the GPU has completed all its submissions. It then stays <c>true</c>.
    /// </summary>
    /// <remarks>
    /// <para>A command buffer lets go of its recording when it begins another one, when it is reset or disposed, or when one of its commands loses the recording. Until then the recording
    /// could be submitted, so this is <c>false</c> even if the GPU has completed it.</para>
    /// <para>This only reads a value: it costs almost nothing, and does not ask the driver. The value changes when the device looks at what the GPU has completed: at each submission, at the
    /// end of a wait for one, and with <see cref="GraphicsDevice.Refresh"/>. A loop that waits for it must call one of them.</para>
    /// </remarks>
    public bool IsReleased => _recording is null || _recording.IsReleased(_generation);
}
