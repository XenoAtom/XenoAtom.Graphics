using System;

namespace XenoAtom.Graphics
{
    /// <summary>
    /// Describes a single attachment (color or depth) for a <see cref="Framebuffer"/>.
    /// </summary>
    public struct FramebufferAttachmentDescription : IEquatable<FramebufferAttachmentDescription>
    {
        /// <summary>
        /// The target texture to render into. For color attachments, this resource must have been created with the
        /// <see cref="TextureUsage.RenderTarget"/> flag. For depth attachments, this resource must have been created with the
        /// <see cref="TextureUsage.DepthStencil"/> flag.
        /// </summary>
        public Texture Target;
        /// <summary>
        /// The array layer to render to. This value must be less than <see cref="Texture.ArrayLayers"/> in the target
        /// <see cref="Texture"/>.
        /// </summary>
        public uint ArrayLayer;
        /// <summary>
        /// The mip level to render to. This value must be less than <see cref="Texture.MipLevels"/> in the target
        /// <see cref="Texture"/>.
        /// </summary>
        public uint MipLevel;
        /// <summary>
        /// The format in which the texture is rendered, or <c>null</c> for the format of the <see cref="Target"/>.
        /// </summary>
        /// <remarks>
        /// <para>With the sRGB counterpart of a <c>UNorm</c> format, the shaders write linear colors, the blending is linear, and the texels are the same as without it for the other uses of the texture.
        /// The pipelines have this format: see <see cref="Framebuffer.OutputDescription"/>.</para>
        /// <para>Another format than the one of the texture needs a color target with <see cref="TextureUsage.MutableFormat"/>, and a format with the same size and count of components.</para>
        /// </remarks>
        public PixelFormat? Format;

        /// <summary>
        /// Constructs a new FramebufferAttachmentDescription.
        /// </summary>
        /// <param name="target">The target texture to render into. For color attachments, this resource must have been created
        /// with the <see cref="TextureUsage.RenderTarget"/> flag. For depth attachments, this resource must have been created
        /// with the <see cref="TextureUsage.DepthStencil"/> flag.</param>
        /// <param name="arrayLayer">The array layer to render to. This value must be less than <see cref="Texture.ArrayLayers"/>
        /// in the target <see cref="Texture"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="target"/> is null.</exception>
        /// <exception cref="GraphicsException">The target does not have this array layer or this mip level.</exception>
        public FramebufferAttachmentDescription(Texture target, uint arrayLayer)
            : this(target, arrayLayer, 0)
        { }

        /// <summary>
        /// Constructs a new FramebufferAttachmentDescription.
        /// </summary>
        /// <param name="target">The target texture to render into. For color attachments, this resource must have been created
        /// with the <see cref="TextureUsage.RenderTarget"/> flag. For depth attachments, this resource must have been created
        /// with the <see cref="TextureUsage.DepthStencil"/> flag.</param>
        /// <param name="arrayLayer">The array layer to render to. This value must be less than <see cref="Texture.ArrayLayers"/>
        /// in the target <see cref="Texture"/>.</param>
        /// <param name="mipLevel">The mip level to render to. This value must be less than <see cref="Texture.MipLevels"/> in
        /// the target <see cref="Texture"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="target"/> is null.</exception>
        /// <exception cref="GraphicsException">The target does not have this array layer or this mip level.</exception>
        public FramebufferAttachmentDescription(Texture target, uint arrayLayer, uint mipLevel)
        {
            ArgumentNullException.ThrowIfNull(target);
            uint effectiveArrayLayers = target.ArrayLayers;
            if ((target.Usage & TextureUsage.Cubemap) != 0)
            {
                effectiveArrayLayers *= 6;
            }

            if (arrayLayer >= effectiveArrayLayers)
            {
                throw new GraphicsException(
                    $"{nameof(arrayLayer)} must be less than {nameof(target)}.{nameof(Texture.ArrayLayers)}.");
            }
            if (mipLevel >= target.MipLevels)
            {
                throw new GraphicsException(
                    $"{nameof(mipLevel)} must be less than {nameof(target)}.{nameof(Texture.MipLevels)}.");
            }
            Target = target;
            ArrayLayer = arrayLayer;
            MipLevel = mipLevel;
        }

        /// <summary>
        /// Element-wise equality.
        /// </summary>
        /// <param name="other">The instance to compare to.</param>
        /// <returns>True if all elements and all array elements are equal; false otherswise.</returns>
        public bool Equals(FramebufferAttachmentDescription other)
        {
            return ReferenceEquals(Target, other.Target) && ArrayLayer.Equals(other.ArrayLayer) && MipLevel.Equals(other.MipLevel) && Format == other.Format;
        }

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is FramebufferAttachmentDescription other && Equals(other);

        /// <summary>
        /// Returns the hash code for this instance.
        /// </summary>
        /// <returns>A 32-bit signed integer that is the hash code for this instance.</returns>
        public override int GetHashCode()
        {
            return HashHelper.Combine(Target?.GetHashCode() ?? 0, ArrayLayer.GetHashCode(), MipLevel.GetHashCode(), Format.GetHashCode());
        }
    }
}
