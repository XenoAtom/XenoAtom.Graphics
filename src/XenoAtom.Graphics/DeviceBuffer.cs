// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// A buffer of memory that the GPU can access. See <see cref="BufferDescription"/>.
/// </summary>
/// <remarks>
/// It owns its native buffer and its memory.
/// </remarks>
public sealed unsafe class DeviceBuffer : GraphicsDeviceObject, IMappableResource
{
    internal readonly VkBuffer VkBuffer;
    internal readonly VkMemoryAllocation Memory;

    internal DeviceBuffer(GraphicsDevice device, in BufferDescription description) : base(device)
    {
        SizeInBytes = description.SizeInBytes;
        Usage = description.Usage;

        var usage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT | VK_BUFFER_USAGE_TRANSFER_DST_BIT;
        if ((Usage & BufferUsage.VertexBuffer) != 0) usage |= VK_BUFFER_USAGE_VERTEX_BUFFER_BIT;
        if ((Usage & BufferUsage.IndexBuffer) != 0) usage |= VK_BUFFER_USAGE_INDEX_BUFFER_BIT;
        if ((Usage & BufferUsage.UniformBuffer) != 0) usage |= VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT;
        if ((Usage & (BufferUsage.StructuredBufferReadOnly | BufferUsage.StructuredBufferReadWrite)) != 0) usage |= VK_BUFFER_USAGE_STORAGE_BUFFER_BIT;
        if ((Usage & BufferUsage.IndirectBuffer) != 0) usage |= VK_BUFFER_USAGE_INDIRECT_BUFFER_BIT;

        var info = new VkBufferCreateInfo { size = SizeInBytes, usage = usage };
        vkCreateBuffer(device.VkDevice, info, null, out VkBuffer).VkCheck("Unable to create a buffer.");
        try
        {
            Memory = device.MemoryAllocator.AllocateFor(VkBuffer, IsStaging ? VkMemoryKind.Staging : (Usage & BufferUsage.Dynamic) != 0 ? VkMemoryKind.Dynamic : VkMemoryKind.Device);
        }
        catch
        {
            vkDestroyBuffer(device.VkDevice, VkBuffer, null);
            throw;
        }
    }

    /// <summary>
    /// Gets the size of the buffer.
    /// </summary>
    public uint SizeInBytes { get; }

    /// <summary>
    /// Gets the permitted uses of the buffer.
    /// </summary>
    public BufferUsage Usage { get; }

    /// <summary>
    /// Gets the native <c>VkBuffer</c>, owned by this object.
    /// </summary>
    public nint Handle => VkBuffer.Value.Handle;

    internal bool IsStaging => (Usage & BufferUsage.Staging) != 0;

    // A device buffer can be in mapped memory too (unified memory): only the usage says that the CPU may write it at any time
    internal bool IsHostVisible => (Usage & (BufferUsage.Staging | BufferUsage.Dynamic)) != 0;

    private protected override void SetNativeName(string name) => Device.SetNativeName(VK_OBJECT_TYPE_BUFFER, VkBuffer.Value.Handle, name);

    internal override void DestroyNative()
    {
        vkDestroyBuffer(Device.VkDevice, VkBuffer, null);
        Device.MemoryAllocator.Free(Memory);
    }
}
