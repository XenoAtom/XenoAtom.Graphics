using System;

namespace XenoAtom.Graphics
{
    /// <summary>
    /// A <see cref="Pipeline"/> component describing the properties of the rasterizer.
    /// </summary>
    public struct RasterizerStateDescription : IEquatable<RasterizerStateDescription>
    {
        /// <summary>
        /// Controls which face will be culled.
        /// </summary>
        public FaceCullMode CullMode;
        /// <summary>
        /// Controls how the rasterizer fills polygons.
        /// </summary>
        public PolygonFillMode FillMode;
        /// <summary>
        /// Controls the winding order used to determine the front face of primitives.
        /// </summary>
        public FrontFace FrontFace;
        /// <summary>
        /// Controls whether depth clipping is enabled.
        /// </summary>
        public bool DepthClipEnabled;
        /// <summary>
        /// Controls whether the scissor test is enabled.
        /// </summary>
        public bool ScissorTestEnabled;
        /// <summary>
        /// A constant added to the depth of each fragment, in units of the smallest difference that the depth format can represent. Shadow maps use it.
        /// </summary>
        public float DepthBias;
        /// <summary>
        /// A factor of the slope of the triangle, added to the depth of each fragment.
        /// </summary>
        public float SlopeScaledDepthBias;
        /// <summary>
        /// The maximum bias when it is positive, or the minimum one when it is negative. 0 is no limit, and is the only value without <see cref="GraphicsFeatures.DepthBiasClamp"/>.
        /// </summary>
        public float DepthBiasClamp;

        /// <summary>
        /// Constructs a new RasterizerStateDescription.
        /// </summary>
        /// <param name="cullMode">Controls which face will be culled.</param>
        /// <param name="fillMode">Controls how the rasterizer fills polygons.</param>
        /// <param name="frontFace">Controls the winding order used to determine the front face of primitives.</param>
        /// <param name="depthClipEnabled">Controls whether depth clipping is enabled.</param>
        /// <param name="scissorTestEnabled">Controls whether the scissor test is enabled.</param>
        public RasterizerStateDescription(
            FaceCullMode cullMode,
            PolygonFillMode fillMode,
            FrontFace frontFace,
            bool depthClipEnabled,
            bool scissorTestEnabled)
        {
            CullMode = cullMode;
            FillMode = fillMode;
            FrontFace = frontFace;
            DepthClipEnabled = depthClipEnabled;
            ScissorTestEnabled = scissorTestEnabled;
        }

        /// <summary>
        /// Describes the default rasterizer state, with clockwise backface culling, solid polygon filling, depth
        /// clipping, and no scissor test.
        /// Settings:
        ///     CullMode = FaceCullMode.Back
        ///     FillMode = PolygonFillMode.Solid
        ///     FrontFace = FrontFace.Clockwise
        ///     DepthClipEnabled = true
        ///     ScissorTestEnabled = false
        /// </summary>
        public static readonly RasterizerStateDescription Default = new RasterizerStateDescription
        {
            CullMode = FaceCullMode.Back,
            FillMode = PolygonFillMode.Solid,
            FrontFace = FrontFace.Clockwise,
            DepthClipEnabled = true,
            ScissorTestEnabled = false,
        };

        /// <summary>
        /// Describes a rasterizer state with no culling, solid polygon filling, depth
        /// clipping, and no scissor test.
        /// Settings:
        ///     CullMode = FaceCullMode.None
        ///     FillMode = PolygonFillMode.Solid
        ///     FrontFace = FrontFace.Clockwise
        ///     DepthClipEnabled = true
        ///     ScissorTestEnabled = false
        /// </summary>
        public static readonly RasterizerStateDescription CullNone = new RasterizerStateDescription
        {
            CullMode = FaceCullMode.None,
            FillMode = PolygonFillMode.Solid,
            FrontFace = FrontFace.Clockwise,
            DepthClipEnabled = true,
            ScissorTestEnabled = false,
        };

        /// <summary>
        /// Element-wise equality.
        /// </summary>
        /// <param name="other">The instance to compare to.</param>
        /// <returns>True if all elements are equal; false otherswise.</returns>
        public bool Equals(RasterizerStateDescription other)
        {
            return CullMode == other.CullMode
                && FillMode == other.FillMode
                && FrontFace == other.FrontFace
                && DepthClipEnabled.Equals(other.DepthClipEnabled)
                && ScissorTestEnabled.Equals(other.ScissorTestEnabled)
                && DepthBias.Equals(other.DepthBias)
                && SlopeScaledDepthBias.Equals(other.SlopeScaledDepthBias)
                && DepthBiasClamp.Equals(other.DepthBiasClamp);
        }

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is RasterizerStateDescription other && Equals(other);

        /// <summary>
        /// Returns the hash code for this instance.
        /// </summary>
        /// <returns>A 32-bit signed integer that is the hash code for this instance.</returns>
        public override int GetHashCode()
        {
            return HashHelper.Combine(
                (int)CullMode,
                (int)FillMode,
                (int)FrontFace,
                DepthClipEnabled.GetHashCode(),
                ScissorTestEnabled.GetHashCode(),
                HashCode.Combine(DepthBias, SlopeScaledDepthBias, DepthBiasClamp));
        }
    }
}
