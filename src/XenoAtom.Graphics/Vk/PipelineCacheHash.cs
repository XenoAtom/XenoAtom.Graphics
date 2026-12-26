// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Security.Cryptography;

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// The bytes that the library adds after the data of a pipeline cache: a marker and the SHA-256 of the data. Vulkan checks only the header, and damaged data can crash the driver.
/// </summary>
internal static class PipelineCacheHash
{
    /// <summary>
    /// The number of bytes added.
    /// </summary>
    public const int Size = 8 + SHA256.HashSizeInBytes;

    // It tells data without a hash from data with a wrong one. The digits are the version of this format.
    private static ReadOnlySpan<byte> Marker => "XAGPC001"u8;

    /// <summary>
    /// Writes the hash in the last <see cref="Size"/> bytes, for the data before them.
    /// </summary>
    public static void Write(Span<byte> data)
    {
        var footer = data[^Size..];
        Marker.CopyTo(footer);
        SHA256.HashData(data[..^Size], footer[Marker.Length..]);
    }

    /// <summary>
    /// Checks that the data ends with a hash, right or wrong.
    /// </summary>
    public static bool IsPresent(ReadOnlySpan<byte> data) => data.Length >= Size && data[^Size..].StartsWith(Marker);

    /// <summary>
    /// Checks the hash of data that has one.
    /// </summary>
    public static bool IsRight(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(data[..^Size], hash);
        return data.EndsWith(hash);
    }
}
