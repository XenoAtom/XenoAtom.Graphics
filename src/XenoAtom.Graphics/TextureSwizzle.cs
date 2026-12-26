// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// What the shaders read for each component of a <see cref="TextureView"/>. The default value changes nothing.
/// </summary>
/// <param name="Red">What is read as red.</param>
/// <param name="Green">What is read as green.</param>
/// <param name="Blue">What is read as blue.</param>
/// <param name="Alpha">What is read as alpha.</param>
/// <remarks>
/// The adapter does it while it reads the texture, before the texels are filtered. What a sampler with <see cref="SamplerBorderColor.OpaqueBlack"/>
/// reads outside of the texture is not defined with a swizzle.
/// </remarks>
public readonly record struct TextureSwizzle(TextureComponent Red, TextureComponent Green, TextureComponent Blue, TextureComponent Alpha)
{
    /// <summary>
    /// Gets the swizzle that reads the colors as they are, and an alpha of 1: for a texture whose alpha has no meaning.
    /// </summary>
    public static TextureSwizzle Opaque => new(TextureComponent.Identity, TextureComponent.Identity, TextureComponent.Identity, TextureComponent.One);

    /// <summary>
    /// Gets a value indicating whether each component is read as it is.
    /// </summary>
    public bool IsIdentity
        => Red is TextureComponent.Identity or TextureComponent.Red
           && Green is TextureComponent.Identity or TextureComponent.Green
           && Blue is TextureComponent.Identity or TextureComponent.Blue
           && Alpha is TextureComponent.Identity or TextureComponent.Alpha;

    internal bool IsValid => Red <= TextureComponent.Alpha && Green <= TextureComponent.Alpha && Blue <= TextureComponent.Alpha && Alpha <= TextureComponent.Alpha;

    internal VkComponentMapping ToVk() => new()
    {
        r = (VkComponentSwizzle)Red,
        g = (VkComponentSwizzle)Green,
        b = (VkComponentSwizzle)Blue,
        a = (VkComponentSwizzle)Alpha,
    };
}
