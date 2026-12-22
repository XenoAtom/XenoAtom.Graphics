using System.Diagnostics;

namespace XenoAtom.Graphics
{
    internal static class ValidationHelpers
    {
        internal static void ValidateResourceSet(GraphicsDevice gd, in ResourceSetDescription description)
        {
            ResourceLayoutElementDescription[] elements = description.Layout.Elements;
            BindableResource[] resources = description.BoundResources;

            if (elements.Length != resources.Length)
            {
                throw new GraphicsException(
                    $"The number of resources specified ({resources.Length}) must be equal to the number of resources in the {nameof(ResourceLayout)} ({elements.Length}).");
            }

            for (uint i = 0; i < elements.Length; i++)
            {
                ValidateResourceKind(elements[i].Kind, resources[i], i);
            }

            for (int i = 0; i < description.Layout.Elements.Length; i++)
            {
                ResourceLayoutElementDescription element = description.Layout.Elements[i];
                if (element.Kind == ResourceKind.UniformBuffer
                    || element.Kind == ResourceKind.StructuredBufferReadOnly
                    || element.Kind == ResourceKind.StructuredBufferReadWrite)
                {
                    BindableResource range = description.BoundResources[i];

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
