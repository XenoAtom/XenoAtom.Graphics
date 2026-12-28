using System;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics
{
    internal static class ValidationHelpers
    {
        /// <summary>
        /// Checks that resources match a layout.
        /// </summary>
        /// <param name="gd">The device.</param>
        /// <param name="layout">The layout.</param>
        /// <param name="resources">The resources.</param>
        /// <param name="generation">The recording that uses the resources, or 0 for a <see cref="ResourceSet"/>.</param>
        internal static void ValidateResources(GraphicsDevice gd, ResourceLayout layout, ReadOnlySpan<BindableResource> resources, ulong generation)
        {
            ResourceLayoutElementDescription[] elements = layout.Elements;

            // The last places can be omitted when they are in an array
            if (resources.Length != layout.ResourceCount
                && (resources.Length > layout.ResourceCount || !layout.IsPartiallyBound(elements.Length - 1) || resources.Length < layout.FirstResources[^1]))
            {
                throw new GraphicsException(
                    $"The number of resources specified ({resources.Length}) must be equal to the number of resources in the {nameof(ResourceLayout)} ({layout.ResourceCount}).");
            }

            var elementIndex = 0;
            var elementEnd = 0;
            for (int i = 0; i < resources.Length; i++)
            {
                if (i == elementEnd) elementEnd += (int)elements[elementIndex++].Count;
                ref readonly var element = ref elements[elementIndex - 1];
                ref readonly var range = ref resources[i];
                if (range.Resource is null && element.Count > 1)
                {
                    if (layout.IsPartiallyBound(elementIndex - 1)) continue;
                    throw new GraphicsException($"The slot {i}, in the array \"{element.Name}\", has no resource: this requires {nameof(GraphicsFeatures)}.{nameof(GraphicsFeatures.PartiallyBoundArrays)}.");
                }
                ValidateResourceKind(element.Kind, range, (uint)i);

                // Before the check of the buffer, which the device can have disposed since the end of the recording
                if (range.Generation != 0 && range.Generation != generation)
                {
                    throw new GraphicsException($"The {nameof(TransientBufferRange)} in slot {i} can be used only by the recording that allocated it, and not in a {nameof(ResourceSet)}.");
                }
                gd.ThrowIfCannotUse(range.Resource!);

                if (IsBuffer(element.Kind))
                {
                    uint alignment = element.Kind == ResourceKind.UniformBuffer
                       ? gd.UniformBufferMinOffsetAlignment
                       : gd.StructuredBufferMinOffsetAlignment;

                    if ((range.Offset % alignment) != 0)
                    {
                       throw new GraphicsException($"The {nameof(DeviceBufferRange)} in slot {i} has an invalid offset: {range.Offset}. " +
                           $"The offset for this buffer must be a multiple of {alignment}.");
                    }

                    var buffer = (DeviceBuffer)range.Resource;
                    if (range.SizeInBytes == 0 || (ulong)range.Offset + range.SizeInBytes > buffer.SizeInBytes)
                    {
                        throw new GraphicsException($"The {nameof(DeviceBufferRange)} in slot {i}, of {range.SizeInBytes} bytes at the offset {range.Offset}, is empty or not in its buffer of {buffer.SizeInBytes} bytes.");
                    }

                    var maxSize = element.Kind == ResourceKind.UniformBuffer ? gd.Adapter.VkLimits.maxUniformBufferRange : gd.Adapter.VkLimits.maxStorageBufferRange;
                    if (range.SizeInBytes > maxSize)
                    {
                        throw new GraphicsException($"The buffer in slot {i} has {range.SizeInBytes} bytes, but this device can bind only {maxSize} of them for a {element.Kind}: use a {nameof(DeviceBufferRange)}.");
                    }
                }
            }
        }

        internal static bool IsBuffer(ResourceKind kind)
            => kind is ResourceKind.UniformBuffer or ResourceKind.StructuredBufferReadOnly or ResourceKind.StructuredBufferReadWrite;

        private static void ValidateResourceKind(ResourceKind kind, in BindableResource resource, uint slot)
        {
            switch (kind)
            {
                case ResourceKind.UniformBuffer:
                {
                    if (resource.Resource is not DeviceBuffer b
                        || (b.Usage & BufferUsage.UniformBuffer) == 0)
                    {
                        throw new GraphicsException(
                            $"Resource in slot {slot} does not match {nameof(ResourceKind)}.{kind} specified in the {nameof(ResourceLayout)}. " +
                            $"It must be a {nameof(DeviceBuffer)} or {nameof(DeviceBufferRange)} with {nameof(BufferUsage)}.{nameof(BufferUsage.UniformBuffer)}.");
                    }
                    break;
                }
                case ResourceKind.StructuredBufferReadOnly:
                {
                    if (resource.Resource is not DeviceBuffer b
                        || (b.Usage & (BufferUsage.StructuredBufferReadOnly | BufferUsage.StructuredBufferReadWrite)) == 0)
                    {
                        throw new GraphicsException(
                            $"Resource in slot {slot} does not match {nameof(ResourceKind)}.{kind} specified in the {nameof(ResourceLayout)}. It must be a {nameof(DeviceBuffer)} with {nameof(BufferUsage)}.{nameof(BufferUsage.StructuredBufferReadOnly)}.");
                    }
                    break;
                }
                case ResourceKind.StructuredBufferReadWrite:
                {
                    if (resource.Resource is not DeviceBuffer b
                        || (b.Usage & BufferUsage.StructuredBufferReadWrite) == 0)
                    {
                        throw new GraphicsException(
                            $"Resource in slot {slot} does not match {nameof(ResourceKind)} specified in the {nameof(ResourceLayout)}. It must be a {nameof(DeviceBuffer)} with {nameof(BufferUsage)}.{nameof(BufferUsage.StructuredBufferReadWrite)}.");
                    }
                    break;
                }
                case ResourceKind.TextureReadOnly:
                {
                    if (resource.Texture is not { } texture || (texture.Usage & TextureUsage.Sampled) == 0)
                    {
                        throw new GraphicsException(
                            $"Resource in slot {slot} does not match {nameof(ResourceKind)}.{kind} specified in the " +
                            $"{nameof(ResourceLayout)}. It must be a {nameof(Texture)} or {nameof(TextureView)} whose target " +
                            $"has {nameof(TextureUsage)}.{nameof(TextureUsage.Sampled)}.");
                    }
                    if (resource.Resource is Texture rawTexture && FormatHelpers.IsPlanarFormat(rawTexture.Format))
                    {
                        throw new GraphicsException(
                            $"The planar texture in slot {slot} cannot be bound directly: create a view for each plane with {nameof(GraphicsDevice)}.{nameof(GraphicsDevice.CreatePlaneView)}.");
                    }
                    if (resource.Resource is TextureView view && (view.VkUsage & VK_IMAGE_USAGE_SAMPLED_BIT) == 0)
                    {
                        throw new GraphicsException($"The view in slot {slot} cannot be a {nameof(ResourceKind)}.{kind}: the adapter does not support it for the format {view.Format}.");
                    }
                    break;
                }
                case ResourceKind.TextureReadWrite:
                {
                    if (resource.Texture is not { } texture || (texture.Usage & TextureUsage.Storage) == 0)
                    {
                        throw new GraphicsException(
                            $"Resource in slot {slot} does not match {nameof(ResourceKind)}.{kind} specified in the " +
                            $"{nameof(ResourceLayout)}. It must be a {nameof(Texture)} or {nameof(TextureView)} whose target " +
                            $"has {nameof(TextureUsage)}.{nameof(TextureUsage.Storage)}.");
                    }
                    if (resource.Resource is Texture && Texture.NeedsStorageView(texture.Format, texture.Usage))
                    {
                        throw new GraphicsException($"The texture in slot {slot} needs a view without sRGB for {nameof(ResourceKind)}.{kind}.");
                    }
                    if (resource.Resource is TextureView view && (view.VkUsage & VK_IMAGE_USAGE_STORAGE_BIT) == 0)
                    {
                        throw new GraphicsException($"The view in slot {slot} cannot be a {nameof(ResourceKind)}.{kind}: "
                                                    + (view.Swizzle.IsIdentity ? $"the adapter does not support it for the format {view.Format}." : "a view with a swizzle can only be read."));
                    }
                    break;
                }
                case ResourceKind.Sampler:
                {
                    if (resource.Resource is not Sampler)
                    {
                        throw new GraphicsException(
                            $"Resource in slot {slot} does not match {nameof(ResourceKind)}.{kind} specified in the {nameof(ResourceLayout)}. It must be a {nameof(Sampler)}.");
                    }
                    break;
                }
                default:
                    throw Illegal.Value<ResourceKind>();
            }
        }
    }
}
