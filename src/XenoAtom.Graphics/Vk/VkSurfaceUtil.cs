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
