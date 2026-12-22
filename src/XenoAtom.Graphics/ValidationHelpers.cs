using System;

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

            if (elements.Length != resources.Length)
            {
                throw new GraphicsException(
                    $"The number of resources specified ({resources.Length}) must be equal to the number of resources in the {nameof(ResourceLayout)} ({elements.Length}).");
            }

            for (int i = 0; i < elements.Length; i++)
            {
                ref readonly var element = ref elements[i];
                ref readonly var range = ref resources[i];
                ValidateResourceKind(element.Kind, range, (uint)i);
                if (range.Generation != 0 && range.Generation != generation)
                {
                    throw new GraphicsException($"The {nameof(TransientBufferRange)} in slot {i} can be used only by the recording that allocated it, and not in a {nameof(ResourceSet)}.");
                }

                if (element.Kind == ResourceKind.UniformBuffer
                    || element.Kind == ResourceKind.StructuredBufferReadOnly
                    || element.Kind == ResourceKind.StructuredBufferReadWrite)
                {
                    uint alignment = element.Kind == ResourceKind.UniformBuffer
                       ? gd.UniformBufferMinOffsetAlignment
                       : gd.StructuredBufferMinOffsetAlignment;

                    if ((range.Offset % alignment) != 0)
                    {
                       throw new GraphicsException($"The {nameof(DeviceBufferRange)} in slot {i} has an invalid offset: {range.Offset}. " +
                           $"The offset for this buffer must be a multiple of {alignment}.");
                    }
                }
            }
        }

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
