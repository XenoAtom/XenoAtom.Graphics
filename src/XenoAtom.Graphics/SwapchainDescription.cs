using System;

namespace XenoAtom.Graphics
{
    /// <summary>
    /// Describes a <see cref="Swapchain"/>, for creation via a <see cref="GraphicsDevice"/>.
    /// </summary>
    public readonly record struct SwapchainDescription
    {
        /// <summary>
        /// The <see cref="SwapchainSource"/> which will be used as the target of rendering operations.
        /// This is a window-system-specific object which differs by platform.
        /// </summary>
        public SwapchainSource Source { get; init; }

        /// <summary>
        /// The initial width of the Swapchain surface.
        /// </summary>
        public uint Width { get; init; }

        /// <summary>
        /// The initial height of the Swapchain surface.
        /// </summary>
        public uint Height { get; init; }

        /// <summary>
        /// The optional format of the depth target of the Swapchain's Framebuffer.
        /// If non-null, this must be a valid depth Texture format.
        /// If null, then no depth target will be created.
        /// </summary>
        public PixelFormat? DepthFormat { get; init; }

        /// <summary>
        /// Indicates whether presentation of the Swapchain will be synchronized to the window system's vertical refresh rate.
        /// </summary>
        public bool SyncToVerticalBlank { get; init; }

        /// <summary>
        /// Indicates whether the default render view uses an sRGB pixel format. This controls encoding, not the color space.
        /// </summary>
        /// <remarks>
        /// When the surface has only the other kind of format, the framebuffers have this one through a view of the images, if the adapter supports <c>VK_KHR_swapchain_mutable_format</c>. The images
        /// then have <see cref="TextureUsage.MutableFormat"/>. The creation of the swapchain fails when neither is possible.
        /// </remarks>
        public bool ColorSrgb { get; init; }

        /// <summary>
        /// Indicates whether the default choice prefers BGRA over RGBA.
        /// </summary>
        public bool PreferBgraOrder { get; init; }

        /// <summary>
        /// Gets the exact image and render format to try first. When null or unavailable, use the sRGB color space with
        /// <see cref="ColorSrgb"/> and <see cref="PreferBgraOrder"/>. Check <see cref="SurfaceSwapchain.ActiveFormat"/> after acquisition.
        /// </summary>
        public SwapchainFormat? PreferredFormat { get; init; }

        /// <summary>
        /// Gets how the window system should read the alpha of the images. By default <see cref="SwapchainAlpha.Opaque"/>. When the surface cannot do it, another way is
        /// used: check <see cref="SurfaceSwapchain.ActiveAlpha"/>. The window itself must allow transparency too.
        /// </summary>
        public SwapchainAlpha Alpha { get; init; }

        /// <summary>
        /// Constructs a new SwapchainDescription. Color space will be set to sRGB.
        /// </summary>
        /// <param name="source">The <see cref="SwapchainSource"/> which will be used as the target of rendering operations.
        /// This is a window-system-specific object which differs by platform.</param>
        /// <param name="width">The initial width of the Swapchain surface.</param>
        /// <param name="height">The initial height of the Swapchain surface.</param>
        /// <param name="depthFormat">The optional format of the depth target of the Swapchain's Framebuffer.
        /// If non-null, this must be a valid depth Texture format.
        /// If null, then no depth target will be created.</param>
        /// <param name="syncToVerticalBlank">Indicates whether presentation of the Swapchain will be synchronized to the window
        /// system's vertical refresh rate.</param>
        public SwapchainDescription(
            SwapchainSource source,
            uint width,
            uint height,
            PixelFormat? depthFormat,
            bool syncToVerticalBlank)
        {
            Source = source;
            Width = width;
            Height = height;
            DepthFormat = depthFormat;
            SyncToVerticalBlank = syncToVerticalBlank;
            ColorSrgb = true;
        }

        /// <summary>
        /// Constructs a new SwapchainDescription.
        /// </summary>
        /// <param name="source">The <see cref="SwapchainSource"/> which will be used as the target of rendering operations.
        /// This is a window-system-specific object which differs by platform.</param>
        /// <param name="width">The initial width of the Swapchain surface.</param>
        /// <param name="height">The initial height of the Swapchain surface.</param>
        /// <param name="depthFormat">The optional format of the depth target of the Swapchain's Framebuffer.
        /// If non-null, this must be a valid depth Texture format.
        /// If null, then no depth target will be created.</param>
        /// <param name="syncToVerticalBlank">Indicates whether presentation of the Swapchain will be synchronized to the window
        /// system's vertical refresh rate.</param>
        /// <param name="colorSrgb">Indicates whether the color target of the Swapchain will use an sRGB PixelFormat.</param>
        public SwapchainDescription(
            SwapchainSource source,
            uint width,
            uint height,
            PixelFormat? depthFormat,
            bool syncToVerticalBlank,
            bool colorSrgb)
        {
            Source = source;
            Width = width;
            Height = height;
            DepthFormat = depthFormat;
            SyncToVerticalBlank = syncToVerticalBlank;
            ColorSrgb = colorSrgb;
        }
    }
}
