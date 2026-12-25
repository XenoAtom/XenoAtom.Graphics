namespace XenoAtom.Graphics
{
    /// <summary>
    /// Represents a single output of a <see cref="Framebuffer"/>. May be a color or depth attachment.
    /// </summary>
    public struct FramebufferAttachment
    {
        private readonly PixelFormat? _format;

        /// <summary>
        /// The target <see cref="Texture"/> which will be rendered to.
        /// </summary>
        public Texture Target { get; }
        /// <summary>
        /// The target array layer.
        /// </summary>
        public uint ArrayLayer { get; }
        /// <summary>
        /// The target mip level.
        /// </summary>
        public uint MipLevel { get; }
        /// <summary>
        /// The format in which the texture is rendered. It is the one of the <see cref="Target"/>, unless <see cref="FramebufferAttachmentDescription.Format"/> has another one.
        /// </summary>
        public PixelFormat Format
        {
            readonly get => _format ?? Target.Format;
            init => _format = value == Target?.Format ? null : value;
        }

        /// <summary>
        /// Constructs a new FramebufferAttachment.
        /// </summary>
        /// <param name="target">The target <see cref="Texture"/> which will be rendered to.</param>
        /// <param name="arrayLayer">The target array layer.</param>
        public FramebufferAttachment(Texture target, uint arrayLayer)
        {
            Target = target;
            ArrayLayer = arrayLayer;
            MipLevel = 0;
        }

        /// <summary>
        /// Constructs a new FramebufferAttachment.
        /// </summary>
        /// <param name="target">The target <see cref="Texture"/> which will be rendered to.</param>
        /// <param name="arrayLayer">The target array layer.</param>
        /// <param name="mipLevel">The target mip level.</param>
        public FramebufferAttachment(Texture target, uint arrayLayer, uint mipLevel)
        {
            Target = target;
            ArrayLayer = arrayLayer;
            MipLevel = mipLevel;
        }
    }
}
