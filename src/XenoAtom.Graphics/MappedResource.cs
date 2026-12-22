using System;
using System.Runtime.CompilerServices;

namespace XenoAtom.Graphics
{
    /// <summary>
    /// A structure describing the layout of a mapped <see cref="IMappableResource"/> object.
    /// </summary>
    public struct MappedResource
    {
        /// <summary>
        /// The resource which has been mapped.
        /// </summary>
        public readonly IMappableResource Resource;
        /// <summary>
        /// Identifies the <see cref="MapMode"/> that was used to map the resource.
        /// </summary>
        public readonly MapMode Mode;
        /// <summary>
        /// A pointer to the start of the mapped data region.
        /// </summary>
        public readonly IntPtr Data;
        /// <summary>
        /// The total size, in bytes, of the mapped data region.
        /// </summary>
        public readonly uint SizeInBytes;
        /// <summary>
        /// For mapped <see cref="Texture"/> resources, this is the subresource which is mapped.
        /// For <see cref="DeviceBuffer"/> resources, this field has no meaning.
        /// </summary>
        public readonly uint Subresource;
        /// <summary>
        /// For mapped <see cref="Texture"/> resources, this is the number of bytes between each row of texels.
        /// For <see cref="DeviceBuffer"/> resources, this field has no meaning.
        /// </summary>
        public readonly uint RowPitch;
        /// <summary>
        /// For mapped <see cref="Texture"/> resources, this is the number of bytes between each depth slice of a 3D Texture.
        /// For <see cref="DeviceBuffer"/> resources or 2D Textures, this field has no meaning.
        /// </summary>
        public readonly uint DepthPitch;

        internal MappedResource(
            IMappableResource resource,
            MapMode mode,
            IntPtr data,
            uint sizeInBytes,
            uint subresource,
            uint rowPitch,
            uint depthPitch)
        {
            Resource = resource;
            Mode = mode;
            Data = data;
            SizeInBytes = sizeInBytes;
            Subresource = subresource;
            RowPitch = rowPitch;
            DepthPitch = depthPitch;
        }

        internal MappedResource(IMappableResource resource, MapMode mode, IntPtr data, uint sizeInBytes)
        {
            Resource = resource;
            Mode = mode;
            Data = data;
            SizeInBytes = sizeInBytes;

            Subresource = 0;
            RowPitch = 0;
            DepthPitch = 0;
        }
    }

    /// <summary>
    /// A typed view of a <see cref="MappedResource"/>. Provides by-reference structured access to individual elements in the
    /// mapped resource.
    /// </summary>
    /// <typeparam name="T">The blittable value type which mapped data is viewed as.</typeparam>
    public unsafe struct MappedResourceView<T> where T : unmanaged
    {
        /// <summary>
        /// The <see cref="MappedResource"/> that this instance views.
        /// </summary>
        public readonly MappedResource MappedResource;
        /// <summary>
        /// The total size in bytes of the mapped resource.
        /// </summary>
        public readonly uint SizeInBytes;
        /// <summary>
        /// The total number of structures that is contained in the resource. This is effectively the total number of bytes
        /// divided by the size of the structure type.
        /// </summary>
        public readonly int Count;

        /// <summary>
        /// Constructs a new MappedResourceView which wraps the given <see cref="MappedResource"/>.
        /// </summary>
        /// <param name="rawResource">The raw resource which has been mapped.</param>
        /// <exception cref="GraphicsException">The memory has more than <see cref="int.MaxValue"/> elements of this type.</exception>
        public MappedResourceView(MappedResource rawResource)
        {
            var count = rawResource.SizeInBytes / (uint)sizeof(T);
            if (count > int.MaxValue) throw new GraphicsException($"The mapped memory has {count} elements of type {typeof(T).Name}: a view cannot have more than {int.MaxValue}.");
            MappedResource = rawResource;
            SizeInBytes = rawResource.SizeInBytes;
            Count = (int)count;
        }

        /// <summary>
        /// Gets a span which represents the entire mapped resource.
        /// </summary>
        public Span<T> Span => new Span<T>((void*)MappedResource.Data, Count);

        /// <summary>
        /// Gets a reference to the structure value at the given index.
        /// </summary>
        /// <param name="index">The index of the value.</param>
        /// <returns>A reference to the value at the given index.</returns>
        /// <exception cref="IndexOutOfRangeException">The value is not in the mapped memory.</exception>
        public ref T this[int index] => ref GetElement(ToCoordinate(index), 0, 0);

        /// <summary>
        /// Gets a reference to the structure value at the given index.
        /// </summary>
        /// <param name="index">The index of the value.</param>
        /// <returns>A reference to the value at the given index.</returns>
        /// <exception cref="IndexOutOfRangeException">The value is not in the mapped memory.</exception>
        public ref T this[uint index] => ref GetElement(index, 0, 0);

        /// <summary>
        /// Gets a reference to the structure at the given 2-dimensional texture coordinates.
        /// </summary>
        /// <param name="x">The X coordinate.</param>
        /// <param name="y">The Y coordinate.</param>
        /// <returns>A reference to the value at the given coordinates.</returns>
        /// <exception cref="IndexOutOfRangeException">The value is not in the mapped memory.</exception>
        public ref T this[int x, int y] => ref GetElement(ToCoordinate(x), ToCoordinate(y), 0);

        /// <summary>
        /// Gets a reference to the structure at the given 2-dimensional texture coordinates.
        /// </summary>
        /// <param name="x">The X coordinate.</param>
        /// <param name="y">The Y coordinate.</param>
        /// <returns>A reference to the value at the given coordinates.</returns>
        /// <exception cref="IndexOutOfRangeException">The value is not in the mapped memory.</exception>
        public ref T this[uint x, uint y] => ref GetElement(x, y, 0);

        /// <summary>
        /// Gets a reference to the structure at the given 3-dimensional texture coordinates.
        /// </summary>
        /// <param name="x">The X coordinate.</param>
        /// <param name="y">The Y coordinate.</param>
        /// <param name="z">The Z coordinate.</param>
        /// <returns>A reference to the value at the given coordinates.</returns>
        /// <exception cref="IndexOutOfRangeException">The value is not in the mapped memory.</exception>
        public ref T this[int x, int y, int z] => ref GetElement(ToCoordinate(x), ToCoordinate(y), ToCoordinate(z));

        /// <summary>
        /// Gets a reference to the structure at the given 3-dimensional texture coordinates.
        /// </summary>
        /// <param name="x">The X coordinate.</param>
        /// <param name="y">The Y coordinate.</param>
        /// <param name="z">The Z coordinate.</param>
        /// <returns>A reference to the value at the given coordinates.</returns>
        /// <exception cref="IndexOutOfRangeException">The value is not in the mapped memory.</exception>
        public ref T this[uint x, uint y, uint z] => ref GetElement(x, y, z);

        private ref T GetElement(uint x, uint y, uint z)
        {
            // Without a pitch, the only row or slice is the first one: a buffer has a single row
            if ((y != 0 && MappedResource.RowPitch == 0) || (z != 0 && MappedResource.DepthPitch == 0)) ThrowOutOfRange(x, y, z);

            // One product fits in 64 bits, but not always the sum of the three
            var offset = (ulong)z * MappedResource.DepthPitch;
            if (offset <= SizeInBytes) offset += (ulong)y * MappedResource.RowPitch;
            if (offset <= SizeInBytes) offset += (ulong)x * (uint)sizeof(T);
            if (offset > SizeInBytes || SizeInBytes - offset < (uint)sizeof(T)) ThrowOutOfRange(x, y, z);
            return ref Unsafe.AsRef<T>((byte*)MappedResource.Data + (nuint)offset);
        }

        // A negative value is above all the valid ones
        private static uint ToCoordinate(int value) => value < 0 ? uint.MaxValue : (uint)value;

        private readonly void ThrowOutOfRange(uint x, uint y, uint z)
            => throw new IndexOutOfRangeException($"The element ({(int)x}, {(int)y}, {(int)z}) is not in the mapped memory of {SizeInBytes} bytes.");

        /// <summary>
        /// Implicitly converts a <see cref="MappedResourceView{T}"/> to a <see cref="Span{T}"/> which represents the entire mapped resource.
        /// </summary>
        /// <param name="view">The mapped view</param>
        public static implicit operator Span<T>(MappedResourceView<T> view) => view.Span;
    }
}