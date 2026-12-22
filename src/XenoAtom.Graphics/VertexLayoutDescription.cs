using System;

namespace XenoAtom.Graphics
{
    /// <summary>
    /// Describes the layout of vertex data in a single <see cref="DeviceBuffer"/> used as a vertex buffer.
    /// </summary>
    public struct VertexLayoutDescription : IEquatable<VertexLayoutDescription>
    {
        /// <summary>
        /// The number of bytes in between successive elements in the <see cref="DeviceBuffer"/>.
        /// </summary>
        public uint Stride;
        /// <summary>
        /// An array of <see cref="VertexElementDescription"/> objects, each describing a single element of vertex data.
        /// </summary>
        public VertexElementDescription[] Elements;
        /// <summary>
        /// A value controlling how often data for instances is advanced for this layout. For per-vertex elements, this value
        /// should be 0.
        /// For example, an InstanceStepRate of 3 indicates that 3 instances will be drawn with the same value for this layout. The
        /// next 3 instances will be drawn with the next value, and so on. A value above 1 requires <see cref="GraphicsFeatures.VertexAttributeDivisor"/>.
        /// </summary>
        /// <remarks>
        /// Some adapters support a value above 1 only for the draws whose first instance is 0. The direct draws check it. The arguments of the indirect draws are not checked:
        /// a portable application leaves their first instance at 0.
        /// </remarks>
        public uint InstanceStepRate;

        /// <summary>
        /// Constructs a new VertexLayoutDescription.
        /// </summary>
        /// <param name="stride">The number of bytes in between successive elements in the <see cref="DeviceBuffer"/>.</param>
        /// <param name="elements">An array of <see cref="VertexElementDescription"/> objects, each describing a single element
        /// of vertex data.</param>
        public VertexLayoutDescription(uint stride, params VertexElementDescription[] elements)
        {
            Stride = stride;
            Elements = elements;
            InstanceStepRate = 0;
        }

        /// <summary>
        /// Constructs a new VertexLayoutDescription.
        /// </summary>
        /// <param name="stride">The number of bytes in between successive elements in the <see cref="DeviceBuffer"/>.</param>
        /// <param name="elements">An array of <see cref="VertexElementDescription"/> objects, each describing a single element
        /// of vertex data.</param>
        /// <param name="instanceStepRate">A value controlling how often data for instances is advanced for this element. For
        /// per-vertex elements, this value should be 0.
        /// For example, an InstanceStepRate of 3 indicates that 3 instances will be drawn with the same value for this element.
        /// The next 3 instances will be drawn with the next value for this element, and so on.</param>
        public VertexLayoutDescription(uint stride, uint instanceStepRate, params VertexElementDescription[] elements)
        {
            Stride = stride;
            Elements = elements;
            InstanceStepRate = instanceStepRate;
        }

        /// <summary>
        /// Constructs a new VertexLayoutDescription. The stride is the end of the last element: the sum of the size of all elements when they have no explicit offset.
        /// </summary>
        /// <param name="elements">An array of <see cref="VertexElementDescription"/> objects, each describing a single element
        /// of vertex data.</param>
        public VertexLayoutDescription(params VertexElementDescription[] elements)
        {
            Elements = elements;
            uint end = 0;
            foreach (ref readonly var element in elements.AsSpan()) GetOffset(element, ref end);
            Stride = end;
            InstanceStepRate = 0;
        }

        /// <summary>
        /// Gets the offset of an element: its own one, or the end of the previous element when it is 0.
        /// </summary>
        /// <param name="element">The element.</param>
        /// <param name="end">The end of the previous element, replaced by the end of this one.</param>
        /// <exception cref="OverflowException">The end does not fit in 32 bits.</exception>
        internal static uint GetOffset(in VertexElementDescription element, ref uint end)
        {
            var offset = element.Offset != 0 ? element.Offset : end;
            end = checked(offset + FormatSizeHelpers.GetSizeInBytes(element.Format));
            return offset;
        }

        /// <summary>
        /// Element-wise equality.
        /// </summary>
        /// <param name="other">The instance to compare to.</param>
        /// <returns>True if all elements and all array elements are equal; false otherswise.</returns>
        public bool Equals(VertexLayoutDescription other)
        {
            return Stride.Equals(other.Stride)
                && Util.ArrayEqualsEquatable(Elements, other.Elements)
                && InstanceStepRate.Equals(other.InstanceStepRate);
        }

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is VertexLayoutDescription other && Equals(other);

        /// <summary>
        /// Returns the hash code for this instance.
        /// </summary>
        /// <returns>A 32-bit signed integer that is the hash code for this instance.</returns>
        public override int GetHashCode()
        {
            return HashHelper.Combine(Stride.GetHashCode(), HashHelper.Array(Elements), InstanceStepRate.GetHashCode());
        }
    }
}
