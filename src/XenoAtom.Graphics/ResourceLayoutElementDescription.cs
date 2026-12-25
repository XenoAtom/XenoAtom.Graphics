using System;

namespace XenoAtom.Graphics
{
    /// <summary>
    /// Describes an individual resource element in a <see cref="ResourceLayout"/>.
    /// </summary>
    public struct ResourceLayoutElementDescription : IEquatable<ResourceLayoutElementDescription>
    {
        /// <summary>
        /// The name of the element.
        /// </summary>
        public string Name;
        /// <summary>
        /// The kind of resource.
        /// </summary>
        public ResourceKind Kind;
        /// <summary>
        /// The <see cref="ShaderStages"/> in which this element is used.
        /// </summary>
        public ShaderStages Stages;
        /// <summary>
        /// Miscellaneous resource options for this element.
        /// </summary>
        public ResourceLayoutElementOptions Options;

        // The default value is an element with one resource
        private uint _countAfterFirst;

        /// <summary>
        /// The count of resources of the element: 1 by default, or the size of an array in the shaders.
        /// </summary>
        /// <remarks>
        /// <para>Only a <see cref="ResourceKind.TextureReadOnly"/> or a <see cref="ResourceKind.Sampler"/> can be an array. <see cref="GraphicsAdapter.Limits"/> has the maximum counts, and the features
        /// <see cref="GraphicsFeatures.SampledImageArrayDynamicIndexing"/>, <see cref="GraphicsFeatures.SampledImageArrayNonUniformIndexing"/>, <see cref="GraphicsFeatures.PartiallyBoundArrays"/> and
        /// <see cref="GraphicsFeatures.RuntimeSizedArrays"/> say what a shader can do with it.</para>
        /// <para>Each texture of the array counts as read by each draw or dispatch, even when the shader does not use it. So none of them can be a target of the framebuffer.</para>
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">The value is zero.</exception>
        public uint Count
        {
            readonly get => _countAfterFirst + 1;
            set
            {
                ArgumentOutOfRangeException.ThrowIfZero(value);
                _countAfterFirst = value - 1;
            }
        }

        /// <summary>
        /// Constructs a new ResourceLayoutElementDescription.
        /// </summary>
        /// <param name="name">The name of the element.</param>
        /// <param name="kind">The kind of resource.</param>
        /// <param name="stages">The <see cref="ShaderStages"/> in which this element is used.</param>
        public ResourceLayoutElementDescription(string name, ResourceKind kind, ShaderStages stages)
        {
            Name = name;
            Kind = kind;
            Stages = stages;
            Options = ResourceLayoutElementOptions.None;
        }

        /// <summary>
        /// Constructs a new ResourceLayoutElementDescription.
        /// </summary>
        /// <param name="name">The name of the element.</param>
        /// <param name="kind">The kind of resource.</param>
        /// <param name="stages">The <see cref="ShaderStages"/> in which this element is used.</param>
        /// <param name="options">Miscellaneous resource options for this element.</param>
        public ResourceLayoutElementDescription(
            string name,
            ResourceKind kind,
            ShaderStages stages,
            ResourceLayoutElementOptions options)
        {
            Name = name;
            Kind = kind;
            Stages = stages;
            Options = options;
        }

        /// <summary>
        /// Element-wise equality.
        /// </summary>
        /// <param name="other">The instance to compare to.</param>
        /// <returns>True if all elements are equal; false otherswise.</returns>
        public bool Equals(ResourceLayoutElementDescription other)
        {
            return Name == other.Name && Kind == other.Kind && Stages == other.Stages && Options == other.Options && Count == other.Count;
        }

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is ResourceLayoutElementDescription other && Equals(other);

        /// <summary>
        /// Returns the hash code for this instance.
        /// </summary>
        /// <returns>A 32-bit signed integer that is the hash code for this instance.</returns>
        public override int GetHashCode()
        {
            return HashHelper.Combine(Name?.GetHashCode() ?? 0, (int)Kind, (int)Stages, (int)Options, (int)Count);
        }
    }

    /// <summary>
    /// Miscellaneous options for an element in a <see cref="ResourceLayout"/>.
    /// </summary>
    [Flags]
    public enum ResourceLayoutElementOptions
    {
        /// <summary>
        /// No special options.
        /// </summary>
        None,
        /// <summary>
        /// Can be applied to a buffer type resource (<see cref="ResourceKind.StructuredBufferReadOnly"/>,
        /// <see cref="ResourceKind.StructuredBufferReadWrite"/>, or <see cref="ResourceKind.UniformBuffer"/>), allowing it to be
        /// bound with a dynamic offset using <see cref="CommandBuffer.SetGraphicsResourceSet(uint, ResourceSet, ReadOnlySpan{uint})"/>.
        /// Offsets specified this way must be a multiple of <see cref="GraphicsDevice.UniformBufferMinOffsetAlignment"/> or
        /// <see cref="GraphicsDevice.StructuredBufferMinOffsetAlignment"/>.
        /// </summary>
        DynamicBinding = 1 << 0,
    }
}
