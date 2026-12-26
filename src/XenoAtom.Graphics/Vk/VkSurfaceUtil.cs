using System;
using System.Collections.Generic;
using static XenoAtom.Interop.vulkan;
using XenoAtom.Interop;

namespace XenoAtom.Graphics.Vk
{
    internal static unsafe class VkSurfaceUtil
    {
        internal static VkSurfaceKHR CreateSurface(GraphicsManager manager, SwapchainSource swapchainSource)
        {
            if (!manager.EnabledInstanceExtensions.Contains(GraphicsManager.SurfaceExtensionName))
                throw new GraphicsException($"The required instance extension was not available: {GraphicsManager.SurfaceExtensionName}");

            switch (swapchainSource)
            {
                case XlibSwapchainSource xlibSource:
                    if (!manager.EnabledInstanceExtensions.Contains(GraphicsManager.XlibSurfaceExtensionName))
                    {
                        throw new GraphicsException($"The required instance extension was not available: {GraphicsManager.XlibSurfaceExtensionName}");
                    }
                    return CreateXlib(manager.VkInstance, xlibSource);
                case WaylandSwapchainSource waylandSource:
                    if (!manager.EnabledInstanceExtensions.Contains(GraphicsManager.WaylandSurfaceExtensionName))
                    {
                        throw new GraphicsException($"The required instance extension was not available: {GraphicsManager.WaylandSurfaceExtensionName}");
                    }
                    return CreateWayland(manager.VkInstance, waylandSource);
                case Win32SwapchainSource win32Source:
                    if (!manager.EnabledInstanceExtensions.Contains(GraphicsManager.Win32SurfaceExtensionName))
                    {
                        throw new GraphicsException($"The required instance extension was not available: {GraphicsManager.Win32SurfaceExtensionName}");
                    }
                    return CreateWin32(manager.VkInstance, win32Source);
                case MetalLayerSwapchainSource metal:
                    if (!manager.EnabledInstanceExtensions.Contains(GraphicsManager.MetalSurfaceExtensionName))
                    {
                        throw new GraphicsException($"The required instance extension was not available: {GraphicsManager.MetalSurfaceExtensionName}");
                    }
                    var info = new VkMetalSurfaceCreateInfoEXT { pLayer = (void*)metal.Layer };
                    vkGetInstanceProcAddr<PFN_vkCreateMetalSurfaceEXT>(manager.VkInstance).Invoke(manager.VkInstance, info, null, out var surface)
                        .VkCheck("Unable to create a Metal surface.");
                    return surface;
                case HeadlessSwapchainSource:
                    if (!manager.EnabledInstanceExtensions.Contains(GraphicsManager.HeadlessSurfaceExtensionName))
                    {
                        throw new GraphicsException($"The required instance extension was not available: {GraphicsManager.HeadlessSurfaceExtensionName}");
                    }
                    return CreateHeadless(manager.VkInstance);
                default:
                    throw new GraphicsException($"The provided SwapchainSource cannot be used to create a Vulkan surface.");
            }
        }

        internal static VkSurfaceFormatKHR[] GetFormats(GraphicsAdapter adapter, VkSurfaceKHR surface)
        {
            var getFormats = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceFormatsKHR>(adapter.Manager.VkInstance);
            while (true)
            {
                getFormats.Invoke(adapter.VkPhysicalDevice, surface, out var count).VkCheck("Unable to count the formats of a surface.");
                if (count == 0) return [];
                var formats = new VkSurfaceFormatKHR[count];
                fixed (VkSurfaceFormatKHR* pointer = formats)
                {
                    var result = getFormats.Invoke(adapter.VkPhysicalDevice, surface, &count, pointer);
                    if (result == VK_INCOMPLETE) continue;
                    result.VkCheck("Unable to get the formats of a surface.");
                }
                Array.Resize(ref formats, (int)count);
                return formats;
            }
        }

        // A driver can report all combinations, including 8-bit sRGB images for PQ or linear light.
        internal static SwapchainFormat? GetFormat(VkSurfaceFormatKHR native, IReadOnlySet<string> enabledExtensions)
        {
            if (native.colorSpace != VK_COLOR_SPACE_SRGB_NONLINEAR_KHR && !enabledExtensions.Contains(GraphicsManager.SwapchainColorSpaceExtensionName)) return null;

            PixelFormat? format = native.format switch
            {
                VK_FORMAT_R8G8B8A8_UNORM => PixelFormat.R8_G8_B8_A8_UNorm,
                VK_FORMAT_R8G8B8A8_SRGB => PixelFormat.R8_G8_B8_A8_UNorm_SRgb,
                VK_FORMAT_B8G8R8A8_UNORM => PixelFormat.B8_G8_R8_A8_UNorm,
                VK_FORMAT_B8G8R8A8_SRGB => PixelFormat.B8_G8_R8_A8_UNorm_SRgb,
                VK_FORMAT_A2B10G10R10_UNORM_PACK32 => PixelFormat.R10_G10_B10_A2_UNorm,
                VK_FORMAT_A2R10G10B10_UNORM_PACK32 => PixelFormat.B10_G10_R10_A2_UNorm,
                VK_FORMAT_R16G16B16A16_SFLOAT => PixelFormat.R16_G16_B16_A16_Float,
                _ => null
            };
            if (format is not { } pixel) return null;
            var isFloat = pixel == PixelFormat.R16_G16_B16_A16_Float;
            var isHdr = isFloat || pixel is PixelFormat.R10_G10_B10_A2_UNorm or PixelFormat.B10_G10_R10_A2_UNorm;
            return native.colorSpace switch
            {
                VK_COLOR_SPACE_SRGB_NONLINEAR_KHR => new(pixel, SwapchainColorSpace.Srgb),
                VK_COLOR_SPACE_DISPLAY_P3_NONLINEAR_EXT => new(pixel, SwapchainColorSpace.DisplayP3),
                VK_COLOR_SPACE_EXTENDED_SRGB_LINEAR_EXT when isFloat => new(pixel, SwapchainColorSpace.ScRgb),
                VK_COLOR_SPACE_HDR10_ST2084_EXT when isHdr => new(pixel, SwapchainColorSpace.Rec2020Pq),
                VK_COLOR_SPACE_HDR10_HLG_EXT when isHdr => new(pixel, SwapchainColorSpace.Rec2020Hlg),
                _ => null
            };
        }

        private static VkSurfaceKHR CreateWin32(VkInstance instance, Win32SwapchainSource win32Source)
        {
            VkWin32SurfaceCreateInfoKHR surfaceCI = new VkWin32SurfaceCreateInfoKHR();
            surfaceCI.hwnd = win32Source.Hwnd;
            surfaceCI.hinstance = win32Source.Hinstance;
            var vkCreateWin32SurfaceKHR = vkGetInstanceProcAddr<PFN_vkCreateWin32SurfaceKHR>(instance);
            VkResult result = vkCreateWin32SurfaceKHR.Invoke(instance, surfaceCI, null, out VkSurfaceKHR surface);
            result.VkCheck("Unable to create a surface.");
            return surface;
        }

        private static VkSurfaceKHR CreateHeadless(VkInstance instance)
        {
            var info = new VkHeadlessSurfaceCreateInfoEXT();
            VkSurfaceKHR surface;
            vkGetInstanceProcAddr<PFN_vkCreateHeadlessSurfaceEXT>(instance).Invoke(instance, &info, null, &surface).VkCheck("Unable to create a surface.");
            return surface;
        }

        private static VkSurfaceKHR CreateXlib(VkInstance instance, XlibSwapchainSource xlibSource)
        {
            VkXlibSurfaceCreateInfoKHR xsci = new VkXlibSurfaceCreateInfoKHR();
            xsci.dpy = (void*)xlibSource.Display;
            xsci.window = (nuint)xlibSource.Window;
            var vkCreateXlibSurfaceKHR = vkGetInstanceProcAddr<PFN_vkCreateXlibSurfaceKHR>(instance);
            VkResult result = vkCreateXlibSurfaceKHR.Invoke(instance, xsci, null, out VkSurfaceKHR surface);
            result.VkCheck("Unable to create a surface.");
            return surface;
        }

        private static VkSurfaceKHR CreateWayland(VkInstance instance, WaylandSwapchainSource waylandSource)
        {
            VkWaylandSurfaceCreateInfoKHR wsci = new ()
            {
                display = new(waylandSource.Display),
                surface = new(waylandSource.Surface)
            };
            var vkCreateWaylandSurfaceKHR = vkGetInstanceProcAddr<PFN_vkCreateWaylandSurfaceKHR>(instance);
            VkResult result = vkCreateWaylandSurfaceKHR.Invoke(instance, wsci, null, out VkSurfaceKHR surface);
            result.VkCheck("Unable to create a surface.");
            return surface;
        }
    }
}
