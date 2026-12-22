// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;

namespace XenoAtom.Graphics;

/// <summary>
/// A resource that can be given to a shader through a <see cref="ResourceSet"/>: a <see cref="DeviceBuffer"/>, a <see cref="DeviceBufferRange"/>, a <see cref="Texture"/>,
/// a <see cref="TextureView"/> or a <see cref="Sampler"/>. Each of them converts implicitly to this type.
/// </summary>
public readonly record struct BindableResource
{
    private BindableResource(GraphicsDeviceObject? resource, uint offset, uint sizeInBytes)
    {
        Resource = resource;
        Offset = offset;
        SizeInBytes = sizeInBytes;
    }

    /// <summary>
    /// Gets the buffer, the texture, the view or the sampler.
    /// </summary>
    public GraphicsDeviceObject? Resource { get; }

    /// <summary>
    /// Gets the first byte that is visible, for a buffer.
    /// </summary>
    public uint Offset { get; }

    /// <summary>
    /// Gets the count of visible bytes, for a buffer.
    /// </summary>
    public uint SizeInBytes { get; }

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
