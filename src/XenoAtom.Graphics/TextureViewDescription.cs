using System;

namespace XenoAtom.Graphics
{
    /// <summary>
    /// Describes a <see cref="TextureView"/>, for creation using a <see cref="GraphicsDevice"/>.
    /// </summary>
    public struct TextureViewDescription : IEquatable<TextureViewDescription>
    {
        /// <summary>
        /// The desired target <see cref="Texture"/>.
        /// </summary>
        public Texture Target;
        /// <summary>
        /// The base mip level visible in the view. Must be less than <see cref="Texture.MipLevels"/>.
        /// </summary>
        public uint BaseMipLevel;
        /// <summary>
        /// The number of mip levels visible in the view.
        /// </summary>
        public uint MipLevels;
        /// <summary>
        /// The base array layer visible in the view.
        /// </summary>
        public uint BaseArrayLayer;
        /// <summary>
        /// The number of array layers visible in the view.
        /// </summary>
        public uint ArrayLayers;
        /// <summary>
        /// An optional <see cref="PixelFormat"/> which specifies how the data within <see cref="Target"/> will be viewed.
        /// If this value is null, then the created TextureView will use the same <see cref="PixelFormat"/> as the target
        /// <see cref="Texture"/>. Both <see cref="TextureUsage.MutableSrgb"/> and <see cref="TextureUsage.MutableFormat"/> allow the sRGB counterpart.
        /// With <see cref="TextureUsage.MutableFormat"/>, an uncompressed texture that is not external can also have views
        /// in other compatible formats with the same size and number of components.
        /// </summary>
        public PixelFormat? Format;
        /// <summary>
        /// What the shaders read for each component. By default, each one is its own. A view with another swizzle can only be read: it cannot be a
        /// <see cref="ResourceKind.TextureReadWrite"/>.
        /// </summary>
        public TextureSwizzle Swizzle;

        /// <summary>
        /// Constructs a new TextureViewDescription.
        /// </summary>
        /// <param name="target">The texture with <see cref="TextureUsage.Sampled"/> or <see cref="TextureUsage.Storage"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="target"/> is null.</exception>
        public TextureViewDescription(Texture target)
        {
            ArgumentNullException.ThrowIfNull(target);
            Target = target;
            BaseMipLevel = 0;
            MipLevels = target.MipLevels;
            BaseArrayLayer = 0;
            ArrayLayers = target.ArrayLayers;
            Format = target.Format;
        }

        /// <summary>
        /// Constructs a new TextureViewDescription.
        /// </summary>
        /// <param name="target">The texture with <see cref="TextureUsage.Sampled"/> or <see cref="TextureUsage.Storage"/>.</param>
        /// <param name="format">How to read the texels. See <see cref="Format"/> for the allowed formats.</param>
        /// <exception cref="ArgumentNullException"><paramref name="target"/> is null.</exception>
        public TextureViewDescription(Texture target, PixelFormat format)
        {
            ArgumentNullException.ThrowIfNull(target);
            Target = target;
            BaseMipLevel = 0;
            MipLevels = target.MipLevels;
            BaseArrayLayer = 0;
            ArrayLayers = target.ArrayLayers;
            Format = format;
        }

        /// <summary>
        /// Constructs a new TextureViewDescription.
        /// </summary>
        /// <param name="target">The desired target <see cref="Texture"/>.</param>
        /// <param name="baseMipLevel">The base mip level visible in the view. Must be less than <see cref="Texture.MipLevels"/>.
        /// </param>
        /// <param name="mipLevels">The number of mip levels visible in the view.</param>
        /// <param name="baseArrayLayer">The base array layer visible in the view.</param>
        /// <param name="arrayLayers">The number of array layers visible in the view.</param>
        /// <exception cref="ArgumentNullException"><paramref name="target"/> is null.</exception>
        public TextureViewDescription(Texture target, uint baseMipLevel, uint mipLevels, uint baseArrayLayer, uint arrayLayers)
        {
            ArgumentNullException.ThrowIfNull(target);
            Target = target;
            BaseMipLevel = baseMipLevel;
            MipLevels = mipLevels;
            BaseArrayLayer = baseArrayLayer;
            ArrayLayers = arrayLayers;
            Format = target.Format;
        }

        /// <summary>
        /// Constructs a new TextureViewDescription.
        /// </summary>
        /// <param name="target">The desired target <see cref="Texture"/>.</param>
        /// <param name="format">How to read the texels. See <see cref="Format"/> for the allowed formats.</param>
        /// <param name="baseMipLevel">The base mip level visible in the view. Must be less than <see cref="Texture.MipLevels"/>.
        /// </param>
        /// <param name="mipLevels">The number of mip levels visible in the view.</param>
        /// <param name="baseArrayLayer">The base array layer visible in the view.</param>
        /// <param name="arrayLayers">The number of array layers visible in the view.</param>
        /// <exception cref="ArgumentNullException"><paramref name="target"/> is null.</exception>
        public TextureViewDescription(Texture target, PixelFormat format, uint baseMipLevel, uint mipLevels, uint baseArrayLayer, uint arrayLayers)
        {
            ArgumentNullException.ThrowIfNull(target);
            Target = target;
            BaseMipLevel = baseMipLevel;
            MipLevels = mipLevels;
            BaseArrayLayer = baseArrayLayer;
            ArrayLayers = arrayLayers;
            Format = format;
        }

        /// <summary>
        /// Element-wise equality.
        /// </summary>
        /// <param name="other">The instance to compare to.</param>
        /// <returns>True if all elements are equal; false otherswise.</returns>
        public bool Equals(TextureViewDescription other)
        {
            return ReferenceEquals(Target, other.Target)
                && BaseMipLevel.Equals(other.BaseMipLevel)
                && MipLevels.Equals(other.MipLevels)
                && BaseArrayLayer.Equals(other.BaseArrayLayer)
                && ArrayLayers.Equals(other.ArrayLayers)
                && Format == other.Format
                && Swizzle == other.Swizzle;
        }

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is TextureViewDescription other && Equals(other);

        /// <summary>
        /// Returns the hash code for this instance.
        /// </summary>
        /// <returns>A 32-bit signed integer that is the hash code for this instance.</returns>
        public override int GetHashCode()
        {
            return HashHelper.Combine(
                Target?.GetHashCode() ?? 0,
                BaseMipLevel.GetHashCode(),
                MipLevels.GetHashCode(),
                BaseArrayLayer.GetHashCode(),
                ArrayLayers.GetHashCode(),
                Format?.GetHashCode() ?? 0,
                Swizzle.GetHashCode());
        }
    }
}
