namespace XenoAtom.Graphics
{
    /// <summary>
    /// Controls the influence of components in a blend operation.
    /// </summary>
    public enum BlendFactor : byte
    {
        /// <summary>
        /// Each component is multiplied by 0.
        /// </summary>
        Zero,
        /// <summary>
        /// Each component is multiplied by 1.
        /// </summary>
        One,
        /// <summary>
        /// Each component is multiplied by the source alpha component.
        /// </summary>
        SourceAlpha,
        /// <summary>
        /// Each component is multiplied by (1 - source alpha).
        /// </summary>
        InverseSourceAlpha,
        /// <summary>
        /// Each component is multiplied by the destination alpha component.
        /// </summary>
        DestinationAlpha,
        /// <summary>
        /// Each component is multiplied by (1 - destination alpha).
        /// </summary>
        InverseDestinationAlpha,
        /// <summary>
        /// Each component is multiplied by the matching component of the source color.
        /// </summary>
        SourceColor,
        /// <summary>
        /// Each component is multiplied by (1 - the matching component of the source color).
        /// </summary>
        InverseSourceColor,
        /// <summary>
        /// Each component is multiplied by the matching component of the destination color.
        /// </summary>
        DestinationColor,
        /// <summary>
        /// Each component is multiplied by (1 - the matching component of the destination color).
        /// </summary>
        InverseDestinationColor,
        /// <summary>
        /// Each component is multiplied by the matching component in constant factor specified in <see cref="BlendStateDescription.BlendFactor"/>.
        /// </summary>
        BlendFactor,
        /// <summary>
        /// Each component is multiplied by (1 - the matching component in constant factor specified in <see cref="BlendStateDescription.BlendFactor"/>).
        /// </summary>
        InverseBlendFactor,
        /// <summary>
        /// Each component is multiplied by the matching component of the second color of the fragment shader.
        /// </summary>
        /// <remarks>
        /// The second color is the output <c>layout(location = 0, index = 1)</c>, beside the one with <c>index = 0</c> which is the source color. This factor and the next three need
        /// <see cref="GraphicsFeatures.DualSourceBlend"/>, and a pipeline with a single color target.
        /// </remarks>
        Source1Color,
        /// <summary>
        /// Each component is multiplied by (1 - the matching component of the second color of the fragment shader). See <see cref="Source1Color"/>.
        /// </summary>
        InverseSource1Color,
        /// <summary>
        /// Each component is multiplied by the alpha component of the second color of the fragment shader. See <see cref="Source1Color"/>.
        /// </summary>
        Source1Alpha,
        /// <summary>
        /// Each component is multiplied by (1 - the alpha component of the second color of the fragment shader). See <see cref="Source1Color"/>.
        /// </summary>
        InverseSource1Alpha,
    }
}
