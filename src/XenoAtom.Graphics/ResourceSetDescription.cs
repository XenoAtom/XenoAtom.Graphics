// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;

namespace XenoAtom.Graphics;

/// <summary>
/// Describes a <see cref="ResourceSet"/>, for its creation by <see cref="GraphicsDevice.CreateResourceSet(in ResourceSetDescription)"/>.
/// </summary>
/// <param name="layout">The layout of the set.</param>
/// <param name="boundResources">The resources, in the order of the layout: see <see cref="BoundResources"/>.</param>
public struct ResourceSetDescription(ResourceLayout layout, params BindableResource[] boundResources) : IEquatable<ResourceSetDescription>
{
    /// <summary>
    /// The layout of the set.
    /// </summary>
    public ResourceLayout Layout = layout;

    /// <summary>
    /// The resources, one per element of the <see cref="Layout"/>, in the same order. An array has its <see cref="ResourceLayoutElementDescription.Count"/> of consecutive places.
    /// </summary>
    /// <remarks>
    /// With <see cref="GraphicsFeatures.PartiallyBoundArrays"/>, a place of an array can have no resource (<c>default</c>), and the last places can be omitted when the last element is an array. A shader
    /// must not use them: Vulkan does not say what happens.
    /// </remarks>
    public BindableResource[] BoundResources = boundResources;

    /// <inheritdoc />
    public readonly bool Equals(ResourceSetDescription other)
        => ReferenceEquals(Layout, other.Layout) && Util.ArrayEqualsEquatable(BoundResources, other.BoundResources);

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is ResourceSetDescription other && Equals(other);

    /// <inheritdoc />
    public override readonly int GetHashCode() => HashHelper.Combine(Layout?.GetHashCode() ?? 0, HashHelper.Array(BoundResources));
}
