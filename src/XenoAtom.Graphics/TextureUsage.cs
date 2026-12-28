using System;

namespace XenoAtom.Graphics
{
    /// <summary>
    /// A bitmask indicating how a <see cref="Texture"/> is permitted to be used.
    /// </summary>
    [Flags]
    public enum TextureUsage
    {
        /// <summary>
        /// The Texture can be used as the target of a read-only <see cref="TextureView"/>, and can be accessed from a shader.
        /// </summary>
        Sampled = 1 << 0,
        /// <summary>
        /// The Texture can be used as the target of a read-write <see cref="TextureView"/>, and can be accessed from a shader.
        /// </summary>
        Storage = 1 << 1,
        /// <summary>
        /// The Texture can be used as the color target of a <see cref="Framebuffer"/>.
        /// </summary>
        RenderTarget = 1 << 2,
        /// <summary>
        /// The Texture can be used as the depth target of a <see cref="Framebuffer"/>.
        /// </summary>
        DepthStencil = 1 << 3,
        /// <summary>
        /// The Texture is a two-dimensional cubemap.
        /// </summary>
        Cubemap = 1 << 4,
        /// <summary>
        /// The Texture is used as a read-write staging resource for uploading Texture data.
        /// With this flag, a Texture can be mapped using the <see cref="GraphicsDevice.Map(IMappableResource, MapMode, uint)"/>
        /// method.
        /// </summary>
        Staging = 1 << 5,
        /// <summary>
        /// The Texture supports automatic generation of mipmaps through <see cref="CommandBuffer.GenerateMipmaps(Texture)"/>.
        /// </summary>
        GenerateMipmaps = 1 << 6,

        /// <summary>
        /// Indicates that a <see cref="TextureView"/> or a target of a <see cref="Framebuffer"/> can have another format than the texture. It can make the accesses of the GPU slower.
        /// The views of an external texture (see <see cref="Texture.IsExternal"/>) can only have its format with or without sRGB.
        /// </summary>
        MutableFormat = 1 << 7,

        /// <summary>
        /// The Texture can be the source of a copy, of a resolve or of the generation of mipmaps. It is implied, except for a texture shared with the outside (see
        /// <see cref="Texture.IsExternal"/>).
        /// </summary>
        TransferSource = 1 << 8,

        /// <summary>
        /// The Texture can be the destination of an update, of a copy, of a resolve or of the generation of mipmaps. It is implied, except for a texture shared with the
        /// outside (see <see cref="Texture.IsExternal"/>).
        /// </summary>
        TransferDestination = 1 << 9,

        /// <summary>
        /// A <see cref="TextureView"/> or a target of a <see cref="Framebuffer"/> can use the format of the texture with or without sRGB.
        /// The format must exist in both forms. The driver receives the list of these two formats, which can help it compress the texture.
        /// Use the view without sRGB for <see cref="Storage"/>. Cannot be combined with <see cref="MutableFormat"/>.
        /// </summary>
        MutableSrgb = 1 << 10,
    }
}
