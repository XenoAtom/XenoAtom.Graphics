// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Runtime.CompilerServices;

namespace XenoAtom.Graphics;

internal static unsafe class Util
{
    internal static bool NullableEquals<T>(T? left, T? right) where T : struct, IEquatable<T>
        => left.HasValue && right.HasValue ? left.Value.Equals(right.Value) : left.HasValue == right.HasValue;

    internal static bool ArrayEquals<T>(T[]? left, T[]? right) where T : class
    {
        if (left is null || right is null) return left == right;
        if (left.Length != right.Length) return false;
        for (var i = 0; i < left.Length; i++)
        {
            if (!ReferenceEquals(left[i], right[i])) return false;
        }
        return true;
    }

    internal static bool ArrayEqualsEquatable<T>(T[]? left, T[]? right) where T : struct, IEquatable<T>
        => left is null || right is null ? left == right : left.AsSpan().SequenceEqual(right);

    /// <summary>
    /// Rounds up to a multiple of a power of two.
    /// </summary>
    internal static uint AlignUp(uint value, uint alignment) => (value + alignment - 1) & ~(alignment - 1);

    internal static void GetMipDimensions(Texture texture, uint mipLevel, out uint width, out uint height, out uint depth)
    {
        width = GetDimension(texture.Width, mipLevel);
        height = GetDimension(texture.Height, mipLevel);
        depth = GetDimension(texture.Depth, mipLevel);
    }

    internal static uint GetDimension(uint largestLevelDimension, uint mipLevel) => Math.Max(1, largestLevelDimension >> (int)mipLevel);

    /// <summary>
    /// Gets the offset of a mip level in a layer of a staging texture.
    /// </summary>
    internal static uint ComputeMipOffset(Texture texture, uint mipLevel)
    {
        var offset = 0u;
        for (var level = 0u; level < mipLevel; level++)
        {
            GetMipDimensions(texture, level, out var width, out var height, out var depth);
            offset += FormatHelpers.GetRegionSize(width, height, depth, texture.Format);
        }
        return offset;
    }

    /// <summary>
    /// Gets the size of a layer of a staging texture, with all its mip levels.
    /// </summary>
    internal static uint ComputeArrayLayerSize(Texture texture) => ComputeMipOffset(texture, texture.MipLevels);

    /// <summary>
    /// Copies rows of texels, or of blocks of texels, between two memories with different pitches.
    /// </summary>
    internal static void CopyTextureRegion(byte* source, uint sourceRowPitch, uint sourceDepthPitch, byte* destination, uint destinationRowPitch, uint destinationDepthPitch,
        uint rowSize, uint rowCount, uint depth)
    {
        if (sourceRowPitch == rowSize && destinationRowPitch == rowSize && sourceDepthPitch == destinationDepthPitch)
        {
            var size = (ulong)sourceDepthPitch * (depth - 1) + (ulong)rowSize * rowCount;
            Buffer.MemoryCopy(source, destination, size, size);
            return;
        }

        for (var z = 0u; z < depth; z++)
        {
            for (var y = 0u; y < rowCount; y++)
            {
                Unsafe.CopyBlockUnaligned(destination + (nuint)destinationDepthPitch * z + (nuint)destinationRowPitch * y, source + (nuint)sourceDepthPitch * z + (nuint)sourceRowPitch * y, rowSize);
            }
        }
    }

    /// <summary>
    /// Makes sure that an array has a minimum length. Its content is lost when it is replaced.
    /// </summary>
    internal static void EnsureArrayMinimumSize<T>(ref T[] array, int size)
    {
        if (array.Length < size) array = new T[Math.Max(size, array.Length * 2)];
    }

    /// <summary>
    /// Converts a timeout for Vulkan.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The timeout is negative, and is not <see cref="System.Threading.Timeout.InfiniteTimeSpan"/>.</exception>
    internal static ulong ToNanoseconds(TimeSpan timeout)
    {
        if (timeout == System.Threading.Timeout.InfiniteTimeSpan) return ulong.MaxValue;
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        const ulong NanosecondsPerTick = (ulong)TimeSpan.NanosecondsPerTick;
        return (ulong)timeout.Ticks > ulong.MaxValue / NanosecondsPerTick ? ulong.MaxValue : (ulong)timeout.Ticks * NanosecondsPerTick;
    }
}
