using System;

namespace XenoAtom.Graphics
{
    /// <summary>
    /// Describes a set of output attachments and their formats. It cannot be changed once it is created.
    /// </summary>
    public readonly struct OutputDescription : IEquatable<OutputDescription>
    {
        // Never given to the callers: a pipeline and a framebuffer rely on it. It is null for the default value.
        private readonly OutputAttachmentDescription[]? _colorAttachments;

        /// <summary>
        /// Constructs a new <see cref="OutputDescription"/>, with one sample per texel.
        /// </summary>
        /// <param name="depthAttachment">A description of the depth attachment, or null if none exists.</param>
        /// <param name="colorAttachments">The descriptions of the color attachments, which are copied.</param>
        public OutputDescription(OutputAttachmentDescription? depthAttachment, params ReadOnlySpan<OutputAttachmentDescription> colorAttachments)
            : this(depthAttachment, colorAttachments, TextureSampleCount.Count1)
        {
        }

        /// <summary>
        /// Constructs a new <see cref="OutputDescription"/>.
        /// </summary>
        /// <param name="depthAttachment">A description of the depth attachment, or null if none exists.</param>
        /// <param name="colorAttachments">The descriptions of the color attachments, which are copied.</param>
        /// <param name="sampleCount">The number of samples in each target attachment.</param>
        public OutputDescription(OutputAttachmentDescription? depthAttachment, ReadOnlySpan<OutputAttachmentDescription> colorAttachments, TextureSampleCount sampleCount)
        {
            DepthAttachment = depthAttachment;
            _colorAttachments = colorAttachments.ToArray();
            SampleCount = sampleCount;
        }

        // The array is not copied: nothing else can have it
        private OutputDescription(TextureSampleCount sampleCount, OutputAttachmentDescription? depthAttachment, OutputAttachmentDescription[] colorAttachments)
        {
            DepthAttachment = depthAttachment;
            _colorAttachments = colorAttachments;
            SampleCount = sampleCount;
        }

        /// <summary>
        /// Gets the description of the depth attachment, or null if none exists.
        /// </summary>
        public OutputAttachmentDescription? DepthAttachment { get; }

        /// <summary>
        /// Gets the descriptions of the color attachments. May be empty.
        /// </summary>
        public ReadOnlySpan<OutputAttachmentDescription> ColorAttachments => _colorAttachments;

        /// <summary>
        /// Gets the number of samples in each target attachment.
        /// </summary>
        public TextureSampleCount SampleCount { get; }

        internal static OutputDescription CreateFromFramebuffer(Framebuffer fb)
        {
            TextureSampleCount sampleCount = 0;
            OutputAttachmentDescription? depthAttachment = null;
            if (fb.DepthTarget != null)
            {
                depthAttachment = new OutputAttachmentDescription(fb.DepthTarget.Value.Target.Format);
                sampleCount = fb.DepthTarget.Value.Target.SampleCount;
            }
            OutputAttachmentDescription[] colorAttachments = new OutputAttachmentDescription[fb.ColorTargets.Length];
            for (int i = 0; i < colorAttachments.Length; i++)
            {
                colorAttachments[i] = new OutputAttachmentDescription(fb.ColorTargets[i].Target.Format);
                sampleCount = fb.ColorTargets[i].Target.SampleCount;
            }

            return new OutputDescription(sampleCount, depthAttachment, colorAttachments);
        }

        /// <summary>
        /// Element-wise equality.
        /// </summary>
        /// <param name="other">The instance to compare to.</param>
        /// <returns>True if all elements and all array elements are equal; false otherswise.</returns>
        public bool Equals(OutputDescription other)
        {
            return Util.NullableEquals(DepthAttachment, other.DepthAttachment)
                && ColorAttachments.SequenceEqual(other.ColorAttachments)
                && SampleCount == other.SampleCount;
        }

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is OutputDescription other && Equals(other);

        /// <summary>
        /// Returns the hash code for this instance.
        /// </summary>
        /// <returns>A 32-bit signed integer that is the hash code for this instance.</returns>
        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(DepthAttachment.HasValue);
            hash.Add(DepthAttachment);
            foreach (var attachment in ColorAttachments) hash.Add(attachment);
            hash.Add(SampleCount);
            return hash.ToHashCode();
        }
    }
}
