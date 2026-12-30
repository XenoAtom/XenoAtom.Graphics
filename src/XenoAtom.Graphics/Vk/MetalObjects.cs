// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Runtime.InteropServices;

namespace XenoAtom.Graphics.Vk;

// VK_EXT_metal_objects leaves the compatibility of the IOSurface to the application.
internal static partial class MetalObjects
{
    private const string IOSurface = "/System/Library/Frameworks/IOSurface.framework/IOSurface";

    public static bool Supports(in TextureDescription description)
        => description.Kind == TextureKind.Texture2D && description.Depth == 1 && description.MipLevels == 1
           && description.ArrayLayers == 1 && description.SampleCount == TextureSampleCount.Count1
           && (description.Usage & (TextureUsage.Staging | TextureUsage.Cubemap | TextureUsage.DepthStencil)) == 0
           && GetPixelFormat(description.Format) != 0;

    private static uint GetPixelFormat(PixelFormat format) => format switch
    {
        PixelFormat.B8_G8_R8_A8_UNorm or PixelFormat.B8_G8_R8_A8_UNorm_SRgb => 0x42475241, // BGRA
        PixelFormat.R8_G8_B8_A8_UNorm or PixelFormat.R8_G8_B8_A8_UNorm_SRgb => 0x52474241, // RGBA
        PixelFormat.R16_G16_B16_A16_Float => 0x52476841, // RGhA
        PixelFormat.NV12 => 0x34323076, // 420v
        _ => 0
    };

    public static void ValidateSurface(nint surface, in TextureDescription description)
    {
        if (surface is 0 or -1) throw new GraphicsException("The IOSurfaceRef is invalid.");
        var width = IOSurfaceGetWidth(surface);
        var height = IOSurfaceGetHeight(surface);
        if (width != description.Width || height != description.Height)
        {
            throw new GraphicsException($"The IOSurface size is {width}x{height}, but the texture is {description.Width}x{description.Height}.");
        }

        // MoltenVK creates surfaces with no FourCC. In that case the caller supplies the channel order.
        var format = IOSurfaceGetPixelFormat(surface);
        var fullRange = description.Format == PixelFormat.NV12 && format == 0x34323066; // 420f
        if (format != 0 && !fullRange && format != GetPixelFormat(description.Format))
        {
            throw new GraphicsException($"IOSurface pixel format 0x{format:x8} does not match {description.Format}.");
        }

        if (description.Format == PixelFormat.NV12)
        {
            // MVKImage::useIOSurface checks both the 2x2 block and the subsampling of the UV plane.
            if (IOSurfaceGetPlaneCount(surface) != 2 || IOSurfaceGetBytesPerElement(surface) != 6
                || IOSurfaceGetElementWidth(surface) != 2 || IOSurfaceGetElementHeight(surface) != 2)
            {
                throw new GraphicsException("MoltenVK requires an NV12 IOSurface with two planes and six bytes per 2x2 element.");
            }
            for (nuint plane = 0; plane < 2; plane++)
            {
                var scale = plane + 1;
                if (IOSurfaceGetWidthOfPlane(surface, plane) != width / scale || IOSurfaceGetHeightOfPlane(surface, plane) != height / scale
                    || IOSurfaceGetBytesPerElementOfPlane(surface, plane) != scale || IOSurfaceGetElementWidthOfPlane(surface, plane) != scale
                    || IOSurfaceGetElementHeightOfPlane(surface, plane) != scale)
                {
                    throw new GraphicsException($"IOSurface plane {plane} does not match the NV12 layout of MoltenVK.");
                }
                ValidatePitch(IOSurfaceGetBytesPerRowOfPlane(surface, plane), width / scale, scale);
            }
            return;
        }

        var bytes = FormatSizeHelpers.GetSizeInBytes(description.Format);
        if (IOSurfaceGetPlaneCount(surface) != 0 || IOSurfaceGetBytesPerElement(surface) != bytes
            || IOSurfaceGetElementWidth(surface) != 1 || IOSurfaceGetElementHeight(surface) != 1)
        {
            throw new GraphicsException($"The IOSurface must have a single packed image with {bytes} bytes per pixel for {description.Format}.");
        }
        var pitch = IOSurfaceGetBytesPerRow(surface);
        ValidatePitch(pitch, width, bytes);
        if (IOSurfaceGetAllocSize(surface) / pitch < height) throw new GraphicsException("The IOSurface allocation is too small for its row pitch and height.");
    }

    private static void ValidatePitch(nuint pitch, nuint width, nuint bytes)
    {
        if (pitch < width * bytes || pitch % bytes != 0)
        {
            throw new GraphicsException($"The IOSurface row pitch of {pitch} bytes cannot hold {width} pixels of {bytes} bytes each with whole-pixel padding.");
        }
    }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    public static ulong GetSignaledValue(nint sharedEvent) => objc_msgSend(sharedEvent, sel_registerName("signaledValue"));

    [LibraryImport(ObjC)]
    public static partial nint objc_retain(nint value);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(ObjC)]
    private static partial ulong objc_msgSend(nint receiver, nint selector);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    public static partial nint CFRetain(nint value);

    [LibraryImport(IOSurface)]
    private static partial nuint IOSurfaceGetWidth(nint surface);

    [LibraryImport(IOSurface)]
    private static partial nuint IOSurfaceGetHeight(nint surface);

    [LibraryImport(IOSurface)]
    private static partial uint IOSurfaceGetPixelFormat(nint surface);

    [LibraryImport(IOSurface)]
    private static partial nuint IOSurfaceGetBytesPerElement(nint surface);

    [LibraryImport(IOSurface)]
    private static partial nuint IOSurfaceGetElementWidth(nint surface);

    [LibraryImport(IOSurface)]
    private static partial nuint IOSurfaceGetElementHeight(nint surface);

    [LibraryImport(IOSurface)]
    private static partial nuint IOSurfaceGetBytesPerRow(nint surface);

    [LibraryImport(IOSurface)]
    private static partial nuint IOSurfaceGetAllocSize(nint surface);

    [LibraryImport(IOSurface)]
    private static partial nuint IOSurfaceGetPlaneCount(nint surface);

    [LibraryImport(IOSurface)]
    private static partial nuint IOSurfaceGetWidthOfPlane(nint surface, nuint plane);

    [LibraryImport(IOSurface)]
    private static partial nuint IOSurfaceGetHeightOfPlane(nint surface, nuint plane);

    [LibraryImport(IOSurface)]
    private static partial nuint IOSurfaceGetBytesPerElementOfPlane(nint surface, nuint plane);

    [LibraryImport(IOSurface)]
    private static partial nuint IOSurfaceGetElementWidthOfPlane(nint surface, nuint plane);

    [LibraryImport(IOSurface)]
    private static partial nuint IOSurfaceGetElementHeightOfPlane(nint surface, nuint plane);

    [LibraryImport(IOSurface)]
    private static partial nuint IOSurfaceGetBytesPerRowOfPlane(nint surface, nuint plane);
}
