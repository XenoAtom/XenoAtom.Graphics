using System;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics
{
    /// <summary>
    /// Exposes the native Vulkan handles and information of a <see cref="GraphicsDevice"/>, for interoperation with other Vulkan code.
    /// The handles are owned by the device.
    /// </summary>
    public sealed class VulkanDeviceInfo
    {
        private readonly VkGraphicsDevice _gd;

        internal VulkanDeviceInfo(VkGraphicsDevice gd)
        {
            _gd = gd;
            GetInstanceProcAddr = (nint)gd._vkGetInstanceProcAddr.Pointer;
            GetDeviceProcAddr = (nint)gd._vkGetDeviceProcAddr.Pointer;
            ApiVersion = GraphicsManager.VkApiVersion;
        }

        /// <summary>
        /// Gets the underlying VkInstance used by the GraphicsDevice.
        /// </summary>
        public IntPtr Instance => _gd.VkInstance.Value.Handle;

        /// <summary>
        /// Gets the underlying VkDevice used by the GraphicsDevice.
        /// </summary>
        public IntPtr Device => _gd.VkDevice.Value.Handle;

        /// <summary>
        /// Gets the underlying VkPhysicalDevice used by the GraphicsDevice.
        /// </summary>
        public IntPtr PhysicalDevice => _gd.VkPhysicalDevice.Value.Handle;

        /// <summary>
        /// Gets the VkQueue which is used by the GraphicsDevice to submit graphics work.
        /// </summary>
        public IntPtr GraphicsQueue => _gd.VkGraphicsQueue.Value.Handle;

        /// <summary>
        /// Gets the queue family index of the graphics VkQueue.
        /// </summary>
        public uint MainQueueFamilyIndex => _gd.MainQueueFamilyIndex;

        /// <summary>
        /// Gets the VkInstanceProcAddr function pointer.
        /// </summary>
        public nint GetInstanceProcAddr { get; }

        /// <summary>
        /// Gets the VkDeviceProcAddr function pointer.
        /// </summary>
        public nint GetDeviceProcAddr { get; }
        
        /// <summary>
        /// Gets the Vulkan API version used by the device.
        /// </summary>
        public uint ApiVersion { get; }

        /// <summary>
        /// Overrides the current VkImageLayout tracked by the given Texture. This should be used when a VkImage is created by
        /// an external library to inform XenoAtom.Graphics about its initial layout.
        /// </summary>
        /// <param name="texture">The Texture whose currently-tracked VkImageLayout will be overridden.</param>
        /// <param name="layout">The new VkImageLayout value.</param>
        public void OverrideImageLayout(Texture texture, uint layout)
        {
            VkTexture vkTex = Util.AssertSubtype<Texture, VkTexture>(texture);
            for (uint layer = 0; layer < vkTex.ArrayLayers; layer++)
            {
                for (uint level = 0; level < vkTex.MipLevels; level++)
                {
                    vkTex.SetImageLayout(level, layer, (VkImageLayout)layout);
                }
            }
        }

        /// <summary>
        /// Gets the underlying VkImageLayout by the given XenoAtom.Graphics Texture.
        /// </summary>
        /// <param name="texture">The Texture whose underlying VkImageLayout will be returned.</param>
        /// <param name="mipLevel">The miplevel to query.</param>
        /// <param name="arrayLayer">The array layer to query.</param>
        /// <returns>The underlying VkImage for the given Texture.</returns>
        /// <exception cref="ArgumentException">If the texture is staging.</exception>
        public uint GetVkImageLayout(Texture texture, uint mipLevel = 0U, uint arrayLayer = 0U)
        {
            VkTexture vkTexture = Util.AssertSubtype<Texture, VkTexture>(texture);
            if ((vkTexture.Usage & TextureUsage.Staging) != 0) throw new ArgumentException("Invalid staging texture. The texture cannot be a staging texture", nameof(texture));
            return (uint)vkTexture.GetImageLayout(mipLevel, arrayLayer);
        }

        /// <summary>
        /// Gets the characteristics of the given Texture's underlying VkImage.
        /// </summary>
        /// <param name="texture">The texture to query.</param>
        /// <param name="vkFormat">The VkFormat of the texture.</param>
        /// <param name="vkImageUsageFlags">The VkImageUsageFlags of the texture.</param>
        /// <param name="vkImageTiling">The VkImageTiling of the texture</param>
        /// <exception cref="ArgumentException">If the texture is staging.</exception>
        public void GetVkImageCharacteristics(Texture texture, out uint vkFormat, out uint vkImageUsageFlags, out uint vkImageTiling)
        {
            VkTexture vkTexture = Util.AssertSubtype<Texture, VkTexture>(texture);
            if ((vkTexture.Usage & TextureUsage.Staging) != 0) throw new ArgumentException("Invalid staging texture. The texture cannot be a staging texture", nameof(texture));
            vkFormat = (uint)vkTexture.VkFormat;
            vkImageUsageFlags = (uint)vkTexture.VkImageUsageFlags;
            vkImageTiling = (uint)vkTexture.VkImageTiling;
        }

        /// <summary>
        /// Transitions the given Texture's underlying VkImage into a new layout.
        /// </summary>
        /// <param name="texture">The Texture whose underlying VkImage will be transitioned.</param>
        /// <param name="layout">The new VkImageLayout value.</param>
        public void TransitionImageLayout(Texture texture, uint layout)
        {
            _gd.TransitionImageLayout(Util.AssertSubtype<Texture, VkTexture>(texture), (VkImageLayout)layout);
        }
    }
}
