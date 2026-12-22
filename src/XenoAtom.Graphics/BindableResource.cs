// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;

namespace XenoAtom.Graphics;

/// <summary>
/// A resource that can be given to a shader: a <see cref="DeviceBuffer"/>, a <see cref="DeviceBufferRange"/>, a <see cref="Texture"/>, a <see cref="TextureView"/>, a
/// <see cref="Sampler"/> or, except in a <see cref="ResourceSet"/>, a <see cref="TransientBufferRange"/>. Each of them converts implicitly to this type.
/// </summary>
public readonly record struct BindableResource
{
    private BindableResource(GraphicsDeviceObject? resource, uint offset, uint sizeInBytes, ulong generation = 0)
    {
        Resource = resource;
        Offset = offset;
        SizeInBytes = sizeInBytes;
        Generation = generation;
    }

    // The buffer, the texture, the view or the sampler
    internal GraphicsDeviceObject? Resource { get; }

    // The part of a buffer
    internal uint Offset { get; }

    internal uint SizeInBytes { get; }

    // The recording that owns the data, or 0 when it is not transient
    internal ulong Generation { get; }

    /// <summary>
    /// Binds a whole buffer.
    /// </summary>
    /// <param name="buffer">The buffer.</param>
    public static implicit operator BindableResource(DeviceBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return new BindableResource(buffer, 0, buffer.SizeInBytes);
    }

    /// <summary>
    /// Binds a part of a buffer.
    /// </summary>
    /// <param name="range">The part of the buffer.</param>
    public static implicit operator BindableResource(DeviceBufferRange range) => new(range.Buffer, range.Offset, range.SizeInBytes);

    /// <summary>
    /// Binds data of the current recording.
    /// </summary>
    /// <param name="range">The data.</param>
    public static implicit operator BindableResource(TransientBufferRange range) => new(range.Buffer, range.Offset, range.SizeInBytes, range.Generation);

    /// <summary>
    /// Binds a whole texture.
    /// </summary>
    /// <param name="texture">The texture.</param>
    public static implicit operator BindableResource(Texture texture) => new(texture, 0, 0);

    /// <summary>
    /// Binds a part of a texture.
    /// </summary>
    /// <param name="view">The view of the texture.</param>
    public static implicit operator BindableResource(TextureView view) => new(view, 0, 0);

    /// <summary>
    /// Binds a sampler.
    /// </summary>
    /// <param name="sampler">The sampler.</param>
    public static implicit operator BindableResource(Sampler sampler) => new(sampler, 0, 0);

    internal Texture? Texture => Resource as Texture ?? (Resource as TextureView)?.Target;
}
