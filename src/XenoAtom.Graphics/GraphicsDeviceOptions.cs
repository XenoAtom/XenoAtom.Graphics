using System;

namespace XenoAtom.Graphics
{
    /// <summary>
    /// A structure describing several common properties of a GraphicsDevice.
    /// </summary>
    public struct GraphicsDeviceOptions
    {
        /// <summary>
        /// Indicates whether a bottom-to-top-increasing clip space Y direction is preferred, instead of the top-to-bottom one of
        /// Vulkan. The viewports are then flipped by the command buffers.
        /// </summary>
        public bool PreferStandardClipSpaceYDirection;

        /// <summary>
        /// A callback that receive objects that have been created. This can be used to track the lifetime of objects created by <see cref="GraphicsDevice"/>.
        /// </summary>
        public Action<GraphicsObject>? OnResourceCreated;

        /// <summary>
        /// Gets or sets Vulkan device specific options.
        /// </summary>
        public VulkanDeviceOptions VulkanDeviceOptions;

        /// <summary>
        /// Default GraphicsDeviceOptions.
        /// </summary>
        public GraphicsDeviceOptions()
        {
            VulkanDeviceOptions = new();
        }
    }
}
