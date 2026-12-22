// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// Data that lives as long as one recording of a <see cref="CommandBuffer"/>: constants, vertices, indices or structures that change at each frame. It is allocated by
/// <see cref="CommandBuffer.AllocateTransient(uint, out System.Span{byte})"/>.
/// </summary>
/// <remarks>
/// It can be used only by the recording that allocated it: as a vertex or an index buffer, or in <see cref="CommandBuffer.SetGraphicsResources"/> and
/// <see cref="CommandBuffer.SetComputeResources"/>. There is nothing to dispose.
/// </remarks>
public readonly record struct TransientBufferRange
{
    internal readonly DeviceBuffer? Buffer;
    internal readonly uint Offset;

    // The recording that owns the memory
    internal readonly ulong Generation;

    internal TransientBufferRange(DeviceBuffer buffer, uint offset, uint sizeInBytes, ulong generation)
    {
        Buffer = buffer;
        Offset = offset;
        SizeInBytes = sizeInBytes;
        Generation = generation;
    }

    /// <summary>
    /// Gets the size of the data.
    /// </summary>
    public uint SizeInBytes { get; }
}
