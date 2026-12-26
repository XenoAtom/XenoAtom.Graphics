using System;

namespace XenoAtom.Graphics
{
    internal static class FormatHelpers
    {
        internal static uint GetSampleCountUInt32(TextureSampleCount sampleCount)
        {
            switch (sampleCount)
            {
                case TextureSampleCount.Count1:
                    return 1;
                case TextureSampleCount.Count2:
                    return 2;
                case TextureSampleCount.Count4:
                    return 4;
                case TextureSampleCount.Count8:
                    return 8;
                case TextureSampleCount.Count16:
                    return 16;
                case TextureSampleCount.Count32:
                    return 32;
                default:
                    throw Illegal.Value<TextureSampleCount>();
            }
        }

        internal static bool IsStencilFormat(PixelFormat format)
        {
            return format == PixelFormat.D24_UNorm_S8_UInt || format == PixelFormat.D32_Float_S8_UInt;
        }

        internal static bool IsDepthStencilFormat(PixelFormat format)
        {
            return format == PixelFormat.D32_Float_S8_UInt
                || format == PixelFormat.D24_UNorm_S8_UInt
                || format == PixelFormat.R16_UNorm
                || format == PixelFormat.R32_Float;
        }

        // The formats that a shader reads and writes as unsigned integers
        internal static bool IsUnsignedIntegerFormat(PixelFormat format) => format
            is PixelFormat.R8_UInt or PixelFormat.R8_G8_UInt or PixelFormat.R8_G8_B8_A8_UInt
            or PixelFormat.R16_UInt or PixelFormat.R16_G16_UInt or PixelFormat.R16_G16_B16_A16_UInt
            or PixelFormat.R32_UInt or PixelFormat.R32_G32_UInt or PixelFormat.R32_G32_B32_A32_UInt
            or PixelFormat.R10_G10_B10_A2_UInt;

        // The formats that a shader reads and writes as signed integers
        internal static bool IsSignedIntegerFormat(PixelFormat format) => format
            is PixelFormat.R8_SInt or PixelFormat.R8_G8_SInt or PixelFormat.R8_G8_B8_A8_SInt
            or PixelFormat.R16_SInt or PixelFormat.R16_G16_SInt or PixelFormat.R16_G16_B16_A16_SInt
            or PixelFormat.R32_SInt or PixelFormat.R32_G32_SInt or PixelFormat.R32_G32_B32_A32_SInt;

        internal static bool IsPlanarFormat(PixelFormat format)
            => format is PixelFormat.NV12 or PixelFormat.P010;

        internal static int GetPlaneCount(PixelFormat format) => format switch
        {
            PixelFormat.NV12 or PixelFormat.P010 => 2,
            _ => 1
        };

        internal static PixelFormat GetPlaneFormat(PixelFormat format, int plane) => (format, plane) switch
        {
            (PixelFormat.NV12, 0) => PixelFormat.R8_UNorm,
            (PixelFormat.NV12, 1) => PixelFormat.R8_G8_UNorm,
            (PixelFormat.P010, 0) => PixelFormat.R16_UNorm,
            (PixelFormat.P010, 1) => PixelFormat.R16_G16_UNorm,
            _ => throw Illegal.Value<PixelFormat>()
        };

        internal static bool IsCompressedFormat(PixelFormat format)
        {
            return format == PixelFormat.BC1_Rgb_UNorm
                || format == PixelFormat.BC1_Rgb_UNorm_SRgb
                || format == PixelFormat.BC1_Rgba_UNorm
                || format == PixelFormat.BC1_Rgba_UNorm_SRgb
                || format == PixelFormat.BC2_UNorm
                || format == PixelFormat.BC2_UNorm_SRgb
                || format == PixelFormat.BC3_UNorm
                || format == PixelFormat.BC3_UNorm_SRgb
                || format == PixelFormat.BC4_UNorm
                || format == PixelFormat.BC4_SNorm
                || format == PixelFormat.BC5_UNorm
                || format == PixelFormat.BC5_SNorm
                || format == PixelFormat.BC7_UNorm
                || format == PixelFormat.BC7_UNorm_SRgb
                || format == PixelFormat.ETC2_R8_G8_B8_UNorm
                || format == PixelFormat.ETC2_R8_G8_B8_A1_UNorm
                || format == PixelFormat.ETC2_R8_G8_B8_A8_UNorm;
        }

        /// <summary>
        /// Gets the size of a row of texels, or of blocks of texels, without padding.
        /// </summary>
        /// <exception cref="OverflowException">The size does not fit in 32 bits.</exception>
        internal static uint GetRowPitch(uint width, PixelFormat format) => checked((uint)GetRegionSize(width, 1, 1, format));

        public static uint GetBlockSizeInBytes(PixelFormat format)
        {
            switch (format)
            {
                case PixelFormat.BC1_Rgb_UNorm:
                case PixelFormat.BC1_Rgb_UNorm_SRgb:
                case PixelFormat.BC1_Rgba_UNorm:
                case PixelFormat.BC1_Rgba_UNorm_SRgb:
                case PixelFormat.BC4_UNorm:
                case PixelFormat.BC4_SNorm:
                case PixelFormat.ETC2_R8_G8_B8_UNorm:
                case PixelFormat.ETC2_R8_G8_B8_A1_UNorm:
                    return 8;
                case PixelFormat.BC2_UNorm:
                case PixelFormat.BC2_UNorm_SRgb:
                case PixelFormat.BC3_UNorm:
                case PixelFormat.BC3_UNorm_SRgb:
                case PixelFormat.BC5_UNorm:
                case PixelFormat.BC5_SNorm:
                case PixelFormat.BC7_UNorm:
                case PixelFormat.BC7_UNorm_SRgb:
                case PixelFormat.ETC2_R8_G8_B8_A8_UNorm:
                    return 16;
                default:
                    throw Illegal.Value<PixelFormat>();
            }
        }

        internal static bool IsFormatViewCompatible(PixelFormat viewFormat, PixelFormat realFormat)
        {
            if (IsPlanarFormat(viewFormat) || IsPlanarFormat(realFormat))
            {
                return false;
            }
            if (IsCompressedFormat(realFormat))
            {
                return viewFormat == realFormat || viewFormat == GetSrgbCounterpart(realFormat);
            }
            else
            {
                return GetViewFamilyFormat(viewFormat) == GetViewFamilyFormat(realFormat);
            }
        }

        /// <summary>
        /// Gets the same format with sRGB when it is linear, and without it when it is sRGB. Null when there is none.
        /// </summary>
        internal static PixelFormat? GetSrgbCounterpart(PixelFormat format) => format switch
        {
            PixelFormat.R8_G8_B8_A8_UNorm => PixelFormat.R8_G8_B8_A8_UNorm_SRgb,
            PixelFormat.R8_G8_B8_A8_UNorm_SRgb => PixelFormat.R8_G8_B8_A8_UNorm,
            PixelFormat.B8_G8_R8_A8_UNorm => PixelFormat.B8_G8_R8_A8_UNorm_SRgb,
            PixelFormat.B8_G8_R8_A8_UNorm_SRgb => PixelFormat.B8_G8_R8_A8_UNorm,
            PixelFormat.BC1_Rgb_UNorm => PixelFormat.BC1_Rgb_UNorm_SRgb,
            PixelFormat.BC1_Rgb_UNorm_SRgb => PixelFormat.BC1_Rgb_UNorm,
            PixelFormat.BC1_Rgba_UNorm => PixelFormat.BC1_Rgba_UNorm_SRgb,
            PixelFormat.BC1_Rgba_UNorm_SRgb => PixelFormat.BC1_Rgba_UNorm,
            PixelFormat.BC2_UNorm => PixelFormat.BC2_UNorm_SRgb,
            PixelFormat.BC2_UNorm_SRgb => PixelFormat.BC2_UNorm,
            PixelFormat.BC3_UNorm => PixelFormat.BC3_UNorm_SRgb,
            PixelFormat.BC3_UNorm_SRgb => PixelFormat.BC3_UNorm,
            PixelFormat.BC7_UNorm => PixelFormat.BC7_UNorm_SRgb,
            PixelFormat.BC7_UNorm_SRgb => PixelFormat.BC7_UNorm,
            _ => null
        };

        internal static uint GetNumRows(uint height, PixelFormat format)
        {
            var blockSize = GetBlockSize(format);
            return (uint)(((ulong)height + blockSize - 1) / blockSize);
        }

        internal static uint GetDepthPitch(uint rowPitch, uint height, PixelFormat format) => checked(rowPitch * GetNumRows(height, format));

        /// <summary>
        /// Gets the size of a region without padding.
        /// </summary>
        /// <exception cref="OverflowException">The size does not fit in 64 bits.</exception>
        internal static ulong GetRegionSize(uint width, uint height, uint depth, PixelFormat format)
        {
            if (IsPlanarFormat(format))
            {
                var plane0 = checked((ulong)width * height * FormatSizeHelpers.GetSizeInBytes(GetPlaneFormat(format, 0)));
                var plane1 = checked((ulong)(width / 2) * (height / 2) * FormatSizeHelpers.GetSizeInBytes(GetPlaneFormat(format, 1)));
                return checked((plane0 + plane1) * depth);
            }
            var blockSize = GetBlockSize(format);
            return checked(((ulong)width + blockSize - 1) / blockSize * GetTexelBlockSizeInBytes(format) * GetNumRows(height, format) * depth);
        }

        /// <summary>
        /// Gets the width and the height of a block of texels: 1 when the format is not compressed.
        /// </summary>
        internal static uint GetBlockSize(PixelFormat format) => IsCompressedFormat(format) ? 4u : 1u;

        /// <summary>
        /// Gets the size of a texel, or of a block of texels when the format is compressed, in the memory that the CPU gives or gets. It does not have the stencil.
        /// </summary>
        internal static uint GetTexelBlockSizeInBytes(PixelFormat format)
            => IsCompressedFormat(format) ? GetBlockSizeInBytes(format) : IsStencilFormat(format) ? 4 : FormatSizeHelpers.GetSizeInBytes(format);

        internal static TextureSampleCount GetSampleCount(uint samples)
        {
            switch (samples)
            {
                case 1: return TextureSampleCount.Count1;
                case 2: return TextureSampleCount.Count2;
                case 4: return TextureSampleCount.Count4;
                case 8: return TextureSampleCount.Count8;
                case 16: return TextureSampleCount.Count16;
                case 32: return TextureSampleCount.Count32;
                default: throw new GraphicsException("Unsupported multisample count: " + samples);
            }
        }

        internal static PixelFormat GetViewFamilyFormat(PixelFormat format)
        {
            switch (format)
            {
                case PixelFormat.R32_G32_B32_A32_Float:
                case PixelFormat.R32_G32_B32_A32_UInt:
                case PixelFormat.R32_G32_B32_A32_SInt:
                    return PixelFormat.R32_G32_B32_A32_Float;
                case PixelFormat.R16_G16_B16_A16_Float:
                case PixelFormat.R16_G16_B16_A16_UNorm:
                case PixelFormat.R16_G16_B16_A16_UInt:
                case PixelFormat.R16_G16_B16_A16_SNorm:
                case PixelFormat.R16_G16_B16_A16_SInt:
                    return PixelFormat.R16_G16_B16_A16_Float;
                case PixelFormat.R32_G32_Float:
                case PixelFormat.R32_G32_UInt:
                case PixelFormat.R32_G32_SInt:
                    return PixelFormat.R32_G32_Float;
                case PixelFormat.R10_G10_B10_A2_UNorm:
                case PixelFormat.R10_G10_B10_A2_UInt:
                    return PixelFormat.R10_G10_B10_A2_UNorm;
                case PixelFormat.R8_G8_B8_A8_UNorm:
                case PixelFormat.R8_G8_B8_A8_UNorm_SRgb:
                case PixelFormat.R8_G8_B8_A8_UInt:
                case PixelFormat.R8_G8_B8_A8_SNorm:
                case PixelFormat.R8_G8_B8_A8_SInt:
                    return PixelFormat.R8_G8_B8_A8_UNorm;
                case PixelFormat.R16_G16_Float:
                case PixelFormat.R16_G16_UNorm:
                case PixelFormat.R16_G16_UInt:
                case PixelFormat.R16_G16_SNorm:
                case PixelFormat.R16_G16_SInt:
                    return PixelFormat.R16_G16_Float;
                case PixelFormat.R32_Float:
                case PixelFormat.R32_UInt:
                case PixelFormat.R32_SInt:
                    return PixelFormat.R32_Float;
                case PixelFormat.R8_G8_UNorm:
                case PixelFormat.R8_G8_UInt:
                case PixelFormat.R8_G8_SNorm:
                case PixelFormat.R8_G8_SInt:
                    return PixelFormat.R8_G8_UNorm;
                case PixelFormat.R16_Float:
                case PixelFormat.R16_UNorm:
                case PixelFormat.R16_UInt:
                case PixelFormat.R16_SNorm:
                case PixelFormat.R16_SInt:
                    return PixelFormat.R16_Float;
                case PixelFormat.R8_UNorm:
                case PixelFormat.R8_UInt:
                case PixelFormat.R8_SNorm:
                case PixelFormat.R8_SInt:
                    return PixelFormat.R8_UNorm;
                case PixelFormat.B8_G8_R8_A8_UNorm:
                case PixelFormat.B8_G8_R8_A8_UNorm_SRgb:
                    return PixelFormat.B8_G8_R8_A8_UNorm;
                default:
                    return format;
            }
        }
    }
}
