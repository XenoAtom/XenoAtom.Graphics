using System;

namespace XenoAtom.Graphics
{
    /// <summary>
    /// A <see cref="Pipeline"/> component describing how values are blended into each individual color target.
    /// </summary>
    public struct BlendStateDescription : IEquatable<BlendStateDescription>
    {
        /// <summary>
        /// A constant blend color used in <see cref="BlendFactor.BlendFactor"/> and <see cref="BlendFactor.InverseBlendFactor"/>,
        /// or otherwise ignored.
        /// </summary>
        public RgbaFloat BlendFactor;
        /// <summary>
        /// An array of <see cref="BlendAttachmentDescription"/> describing how blending is performed for each color target
        /// used in the <see cref="Pipeline"/>.
        /// </summary>
        public BlendAttachmentDescription[] AttachmentStates;
        /// <summary>
        /// Enables alpha-to-coverage, which causes a fragment's alpha value to be used when determining multi-sample coverage.
        /// </summary>
        public bool AlphaToCoverageEnabled;

        /// <summary>
        /// Constructs a new <see cref="BlendStateDescription"/>,
        /// </summary>
        /// <param name="blendFactor">The constant blend color.</param>
        /// <param name="attachmentStates">The blend attachment states.</param>
        public BlendStateDescription(RgbaFloat blendFactor, params BlendAttachmentDescription[] attachmentStates)
        {
            BlendFactor = blendFactor;
            AttachmentStates = attachmentStates;
            AlphaToCoverageEnabled = false;
        }

        /// <summary>
        /// Constructs a new <see cref="BlendStateDescription"/>,
        /// </summary>
        /// <param name="blendFactor">The constant blend color.</param>
        /// <param name="alphaToCoverageEnabled">Enables alpha-to-coverage, which causes a fragment's alpha value to be
        /// used when determining multi-sample coverage.</param>
        /// <param name="attachmentStates">The blend attachment states.</param>
        public BlendStateDescription(
            RgbaFloat blendFactor,
            bool alphaToCoverageEnabled,
            params BlendAttachmentDescription[] attachmentStates)
        {
            BlendFactor = blendFactor;
            AttachmentStates = attachmentStates;
            AlphaToCoverageEnabled = alphaToCoverageEnabled;
        }

        /// <summary>
        /// Describes a blend state in which a single color target is overridden, without blending: see <see cref="BlendAttachmentDescription.OverrideBlend"/>.
        /// </summary>
        /// <remarks>It has a new array at each call: read it once for several pipelines.</remarks>
        public static BlendStateDescription SingleOverrideBlend => new(default, BlendAttachmentDescription.OverrideBlend);

        /// <summary>
        /// Describes a blend state in which a single color target is blended with <see cref="BlendAttachmentDescription.PremultipliedAlphaBlend"/>.
        /// </summary>
        /// <remarks>It has a new array at each call: read it once for several pipelines.</remarks>
        public static BlendStateDescription SinglePremultipliedAlphaBlend => new(default, BlendAttachmentDescription.PremultipliedAlphaBlend);

        /// <summary>
        /// Describes a blend state in which a single color target is blended with <see cref="BlendAttachmentDescription.AlphaBlend"/>.
        /// </summary>
        /// <remarks>It has a new array at each call: read it once for several pipelines.</remarks>
        public static BlendStateDescription SingleAlphaBlend => new(default, BlendAttachmentDescription.AlphaBlend);

        /// <summary>
        /// Describes a blend state in which a single color target is blended with <see cref="BlendAttachmentDescription.AdditiveBlend"/>.
        /// </summary>
        /// <remarks>It has a new array at each call: read it once for several pipelines.</remarks>
        public static BlendStateDescription SingleAdditiveBlend => new(default, BlendAttachmentDescription.AdditiveBlend);

        /// <summary>
        /// Describes an empty blend state in which no color targets are used.
        /// </summary>
        public static readonly BlendStateDescription Empty = new BlendStateDescription
        {
            AttachmentStates = Array.Empty<BlendAttachmentDescription>()
        };

        /// <summary>
        /// Element-wise equality.
        /// </summary>
        /// <param name="other">The instance to compare to.</param>
        /// <returns>True if all elements and all array elements are equal; false otherswise.</returns>
        public bool Equals(BlendStateDescription other)
        {
            return BlendFactor.Equals(other.BlendFactor)
                && AlphaToCoverageEnabled.Equals(other.AlphaToCoverageEnabled)
                && Util.ArrayEqualsEquatable(AttachmentStates, other.AttachmentStates);
        }

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is BlendStateDescription other && Equals(other);

        /// <summary>
        /// Returns the hash code for this instance.
        /// </summary>
        /// <returns>A 32-bit signed integer that is the hash code for this instance.</returns>
        public override int GetHashCode()
        {
            return HashHelper.Combine(
                BlendFactor.GetHashCode(),
                AlphaToCoverageEnabled.GetHashCode(),
                HashHelper.Array(AttachmentStates));
        }
    }
}
