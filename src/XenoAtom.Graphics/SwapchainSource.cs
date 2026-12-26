using System;
using System.Runtime.InteropServices;

namespace XenoAtom.Graphics
{
    /// <summary>
    /// A platform-specific object representing a renderable surface.
    /// A SwapchainSource can be created with one of several static factory methods.
    /// A SwapchainSource is used to describe a Swapchain (see <see cref="SwapchainDescription"/>).
    /// </summary>
    public abstract class SwapchainSource
    {
        internal SwapchainSource() { }

        /// <summary>
        /// Creates a new SwapchainSource for a Win32 window.
        /// </summary>
        /// <param name="hwnd">The Win32 window handle.</param>
        /// <param name="hinstance">The Win32 instance handle, for example <see cref="NativeLibrary.GetMainProgramHandle"/>.</param>
        /// <returns>A new SwapchainSource which can be used to create a <see cref="Swapchain"/> for the given Win32 window.
        /// </returns>
        /// <exception cref="ArgumentException">A handle is 0.</exception>
        public static SwapchainSource CreateWin32(IntPtr hwnd, IntPtr hinstance)
        {
            if (hwnd == 0) throw new ArgumentException("The window handle cannot be 0.", nameof(hwnd));
            if (hinstance == 0) throw new ArgumentException("The instance handle cannot be 0.", nameof(hinstance));
            return new Win32SwapchainSource(hwnd, hinstance);
        }

        /// <summary>
        /// Creates a new SwapchainSource from the given Xlib information.
        /// </summary>
        /// <param name="display">An Xlib Display. It must stay open as long as the swapchain, and as the device when <see cref="SurfaceSwapchain.IsWindowInUse"/> stays <c>true</c>.</param>
        /// <param name="window">An Xlib Window, with the same lifetime.</param>
        /// <returns>A new SwapchainSource which can be used to create a <see cref="Swapchain"/> for the given Xlib window.
        /// </returns>
        /// <remarks>The driver uses the display in the threads that use the swapchain, and can use it in threads of its own: call <c>XInitThreads</c> before any other function of Xlib.</remarks>
        /// <exception cref="ArgumentException">A handle is 0.</exception>
        public static SwapchainSource CreateXlib(IntPtr display, IntPtr window)
        {
            if (display == 0) throw new ArgumentException("The display cannot be 0.", nameof(display));
            if (window == 0) throw new ArgumentException("The window cannot be 0.", nameof(window));
            return new XlibSwapchainSource(display, window);
        }

        /// <summary>
        /// Creates a new SwapchainSource from the given Wayland information.
        /// </summary>
        /// <param name="display">The Wayland display proxy. It must stay connected as long as the swapchain, and as the device when <see cref="SurfaceSwapchain.IsWindowInUse"/> stays <c>true</c>.</param>
        /// <param name="surface">The Wayland surface proxy to map, with the same lifetime.</param>
        /// <returns>A new SwapchainSource which can be used to create a <see cref="Swapchain"/> for the given Wayland surface.
        /// </returns>
        /// <remarks>A Wayland surface has no size of its own: the swapchain gives it the size of its images.</remarks>
        /// <exception cref="ArgumentException">A handle is 0.</exception>
        public static SwapchainSource CreateWayland(IntPtr display, IntPtr surface)
        {
            if (display == 0) throw new ArgumentException("The display cannot be 0.", nameof(display));
            if (surface == 0) throw new ArgumentException("The surface cannot be 0.", nameof(surface));
            return new WaylandSwapchainSource(display, surface);
        }

        /// <summary>Creates a source for a macOS CAMetalLayer using <c>VK_EXT_metal_surface</c>.</summary>
        /// <param name="layer">A CAMetalLayer pointer, not a view or a window. The caller owns it until the swapchain is disposed and <see cref="SurfaceSwapchain.IsWindowInUse"/> is false.</param>
        /// <returns>A source for the layer. Use it and its swapchain on the window thread.</returns>
        /// <exception cref="ArgumentException">The pointer is zero.</exception>
        public static SwapchainSource CreateMetalLayer(nint layer)
        {
            if (layer == 0) throw new ArgumentException("The layer cannot be null.", nameof(layer));
            return new MetalLayerSwapchainSource(layer);
        }

        /// <summary>
        /// Creates a new SwapchainSource that is not shown anywhere (<c>VK_EXT_headless_surface</c>), to test the presentation without a window system.
        /// </summary>
        /// <returns>A new SwapchainSource which can be used to create a <see cref="Swapchain"/> without a window.</returns>
        public static SwapchainSource CreateHeadless() => new HeadlessSwapchainSource();
    }

    internal sealed class HeadlessSwapchainSource : SwapchainSource;

    internal sealed partial class MetalLayerSwapchainSource(nint layer) : SwapchainSource
    {
        public nint Layer { get; } = layer;

        // KosmicKrisp leaves the metadata on the layer when it replaces the swapchain.
        internal void ClearHdrMetadata() => SetMetadata(Layer, sel_registerName("setEDRMetadata:"), 0);

        [LibraryImport("/usr/lib/libobjc.A.dylib", StringMarshalling = StringMarshalling.Utf8)]
        private static partial nint sel_registerName(string name);

        [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
        private static partial void SetMetadata(nint layer, nint selector, nint value);
    }

    internal sealed class Win32SwapchainSource : SwapchainSource
    {
        public IntPtr Hwnd { get; }
        public IntPtr Hinstance { get; }

        public Win32SwapchainSource(IntPtr hwnd, IntPtr hinstance)
        {
            Hwnd = hwnd;
            Hinstance = hinstance;
        }
    }

    internal sealed class XlibSwapchainSource : SwapchainSource
    {
        public IntPtr Display { get; }
        public IntPtr Window { get; }

        public XlibSwapchainSource(IntPtr display, IntPtr window)
        {
            Display = display;
            Window = window;
        }
    }

    internal sealed class WaylandSwapchainSource : SwapchainSource
    {
        public IntPtr Display { get; }
        public IntPtr Surface { get; }

        public WaylandSwapchainSource(IntPtr display, IntPtr surface)
        {
            Display = display;
            Surface = surface;
        }
    }
}
