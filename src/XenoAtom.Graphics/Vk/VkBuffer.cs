using System;
using System.Runtime.CompilerServices;
using static XenoAtom.Interop.vulkan;
using static XenoAtom.Graphics.Vk.VulkanUtil;

namespace XenoAtom.Graphics.Vk
{
    internal unsafe class VkBuffer : DeviceBuffer
    {
        private new VkGraphicsDevice Device => Unsafe.As<GraphicsDevice, VkGraphicsDevice>(ref Unsafe.AsRef(in base.Device));

        private readonly XenoAtom.Interop.vulkan.VkBuffer _deviceBuffer;
        private readonly VkMemoryAllocation _memory;
        
        public override uint SizeInBytes { get; }
        public override BufferUsage Usage { get; }

        public XenoAtom.Interop.vulkan.VkBuffer DeviceBuffer => _deviceBuffer;
        public VkMemoryAllocation Memory => _memory;

        public VkBuffer(VkGraphicsDevice gd, uint sizeInBytes, BufferUsage usage) : base(gd)
        {
            SizeInBytes = sizeInBytes;
            Usage = usage;

            VkBufferUsageFlags vkUsage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT | VK_BUFFER_USAGE_TRANSFER_DST_BIT;
            if ((usage & BufferUsage.VertexBuffer) == BufferUsage.VertexBuffer)
            {
                vkUsage |= VK_BUFFER_USAGE_VERTEX_BUFFER_BIT;
            }
            if ((usage & BufferUsage.IndexBuffer) == BufferUsage.IndexBuffer)
            {
                vkUsage |= VK_BUFFER_USAGE_INDEX_BUFFER_BIT;
            }
            if ((usage & BufferUsage.UniformBuffer) == BufferUsage.UniformBuffer)
            {
                vkUsage |= VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT;
            }
            if ((usage & BufferUsage.StructuredBufferReadWrite) == BufferUsage.StructuredBufferReadWrite
                || (usage & BufferUsage.StructuredBufferReadOnly) == BufferUsage.StructuredBufferReadOnly)
            {
                vkUsage |= VK_BUFFER_USAGE_STORAGE_BUFFER_BIT;
            }
            if ((usage & BufferUsage.IndirectBuffer) == BufferUsage.IndirectBuffer)
            {
                vkUsage |= VK_BUFFER_USAGE_INDIRECT_BUFFER_BIT;
            }

            var bufferCI = new VkBufferCreateInfo
            {
                size = sizeInBytes,
                usage = vkUsage
            };
            
            vkCreateBuffer(gd.VkDevice, bufferCI, null, out _deviceBuffer)
                .VkCheck("Unable to create a buffer.");

            var kind = (usage & BufferUsage.Staging) != 0 ? VkMemoryKind.Staging
                : (usage & BufferUsage.Dynamic) != 0 ? VkMemoryKind.Dynamic
                : VkMemoryKind.Device;
            try
            {
                _memory = gd.MemoryAllocator.AllocateFor(_deviceBuffer, kind);
            }
            catch
            {
                vkDestroyBuffer(gd.VkDevice, _deviceBuffer, null);
                throw;
            }
        }

        internal override void Destroy()
        {
            vkDestroyBuffer(Device, _deviceBuffer, null);
            Device.MemoryAllocator.Free(Memory);
        }
    }
}
