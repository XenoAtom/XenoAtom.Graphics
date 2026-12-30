// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// Describes the memory of a texture created elsewhere: see <see cref="GraphicsDevice.ImportTexture"/>.
/// </summary>
public readonly record struct TextureImportDescription
{
    private TextureImportDescription(ExternalMemoryHandleType handleType, nint handle)
    {
        HandleType = handleType;
        Handle = handle;
    }

    /// <summary>
    /// Gets the kind of the handle.
    /// </summary>
    public ExternalMemoryHandleType HandleType { get; }

    /// <summary>
    /// Gets the handle. It still belongs to the caller after the import, which duplicates it when it is needed.
    /// </summary>
    public nint Handle { get; }

    /// <summary>
    /// Gets the memory behind an opaque handle.
    /// </summary>
    public ExternalMemoryInfo MemoryInfo { get; private init; }

    /// <summary>
    /// Gets the DRM format modifier of a dma-buf, or <c>null</c> for a linear image whose producer has no modifier.
    /// </summary>
    public ulong? DrmFormatModifier { get; private init; }

    /// <summary>
    /// Gets the memory planes of a dma-buf.
    /// </summary>
    public TexturePlaneLayout[]? Planes { get; private init; }

    /// <summary>
    /// Describes a dma-buf with a DRM format modifier.
    /// </summary>
    /// <param name="fd">The file descriptor of the dma-buf, which contains all the planes.</param>
    /// <param name="drmFormatModifier">The modifier, which requires <see cref="GraphicsFeatures.DrmFormatModifier"/>.</param>
    /// <param name="planes">The memory planes, as many as the modifier has.</param>
    /// <returns>The description.</returns>
    public static TextureImportDescription FromDmaBuf(nint fd, ulong drmFormatModifier, params TexturePlaneLayout[] planes)
        => new(ExternalMemoryHandleType.DmaBuf, fd) { DrmFormatModifier = drmFormatModifier, Planes = planes };

    /// <summary>
    /// Describes a dma-buf with a linear image, whose producer has no modifier. The import fails when the device does not lay out the image in the same way.
    /// </summary>
    /// <param name="fd">The file descriptor of the dma-buf.</param>
    /// <param name="plane">The texels.</param>
    /// <returns>The description.</returns>
    public static TextureImportDescription FromLinearDmaBuf(nint fd, TexturePlaneLayout plane)
        => new(ExternalMemoryHandleType.DmaBuf, fd) { Planes = [plane] };

    /// <summary>
    /// Describes the opaque file descriptor exported by a texture with the same description, of a device with the same <see cref="GraphicsAdapter.DeviceUuid"/> and
    /// <see cref="GraphicsAdapter.DriverUuid"/>.
    /// </summary>
    /// <param name="fd">The file descriptor.</param>
    /// <param name="memoryInfo">What the export gave with the handle.</param>
    /// <returns>The description.</returns>
    public static TextureImportDescription FromOpaqueFd(nint fd, in ExternalMemoryInfo memoryInfo) => new(ExternalMemoryHandleType.OpaqueFd, fd) { MemoryInfo = memoryInfo };

    /// <summary>
    /// Describes the opaque Windows handle exported by a texture with the same description, of a device with the same <see cref="GraphicsAdapter.DeviceUuid"/> and
    /// <see cref="GraphicsAdapter.DriverUuid"/>.
    /// </summary>
    /// <param name="handle">The NT handle.</param>
    /// <param name="memoryInfo">What the export gave with the handle.</param>
    /// <returns>The description.</returns>
    public static TextureImportDescription FromOpaqueWin32(nint handle, in ExternalMemoryInfo memoryInfo) => new(ExternalMemoryHandleType.OpaqueWin32, handle) { MemoryInfo = memoryInfo };

    /// <summary>
    /// Describes the Windows NT handle of a Direct3D 11 shared texture (created with <c>D3D11_RESOURCE_MISC_SHARED_NTHANDLE</c>).
    /// </summary>
    /// <param name="ntHandle">The NT handle. It still belongs to the caller, who can close it after the import.</param>
    /// <returns>The description.</returns>
    public static TextureImportDescription FromD3D11Texture(nint ntHandle) => new(ExternalMemoryHandleType.D3D11Texture, ntHandle);

    /// <summary>
    /// Describes a macOS IOSurface. This can be called from any thread.
    /// </summary>
    /// <param name="ioSurface">A live IOSurfaceRef. The caller owns it and may release it after <see cref="GraphicsDevice.ImportTexture"/> returns.</param>
    /// <returns>The description, which borrows the reference until import.</returns>
    public static TextureImportDescription FromIOSurface(nint ioSurface) => new(ExternalMemoryHandleType.IOSurface, ioSurface);
}
