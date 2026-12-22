// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Runtime.InteropServices;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// The resources given to the shaders of a <see cref="Pipeline"/>. It never changes. See <see cref="ResourceSetDescription"/>.
/// </summary>
/// <remarks>
/// It keeps its layout and its resources alive.
/// </remarks>
public sealed unsafe class ResourceSet : GraphicsDeviceObject
{
    private readonly BindableResource[] _resources;

    // What has a reference: less than everything only when the constructor fails
    private readonly bool _hasLayout;
    private readonly int _retainedCount;

    internal readonly ResourceLayout Layout;
    internal readonly VkDescriptorSet VkDescriptorSet;

    /// <summary>
    /// How the shaders use the resources.
    /// </summary>
    internal readonly ResourceUses Uses;

    internal ResourceSet(GraphicsDevice device, in ResourceSetDescription description) : base(device)
    {
        Layout = description.Layout;
        _resources = [.. description.BoundResources];

        var maximumUseCount = 0;
        foreach (var element in Layout.Elements)
        {
            if (element.Kind != ResourceKind.Sampler) maximumUseCount++;
        }
        var uses = maximumUseCount == 0 ? [] : new ResourceUse[maximumUseCount];
        var data = stackalloc DescriptorData[_resources.Length];
        try
        {
            Layout.AddReference();
            _hasLayout = true;
            for (; _retainedCount < _resources.Length; _retainedCount++) _resources[_retainedCount].Resource!.AddReference();

            ResourceUse.Collect(Layout, _resources, data, uses, out var readCount, out var useCount);
            Uses = new ResourceUses(uses, readCount, useCount);
            VkDescriptorSet = Layout.AllocateSet();
        }
        catch
        {
            Dispose();
            throw;
        }
        Layout.UpdateSet(VkDescriptorSet, data);
    }

    internal BindableResource GetResource(int element) => _resources[element];

    private protected override void SetNativeName(string name) => Device.SetNativeName(VK_OBJECT_TYPE_DESCRIPTOR_SET, VkDescriptorSet.Value.Handle, name);

    internal override void DestroyNative()
    {
        if (VkDescriptorSet != default) Layout.FreeSet(VkDescriptorSet);
        for (var i = 0; i < _retainedCount; i++) _resources[i].Resource!.ReleaseReference();
        if (_hasLayout) Layout.ReleaseReference();
    }
}

/// <summary>
/// How the shaders use the resources bound together: the reads, then the writes. A command must declare them in this order.
/// </summary>
internal readonly struct ResourceUses(ResourceUse[] uses, int readCount, int useCount)
{
    public ReadOnlySpan<ResourceUse> Reads => uses.AsSpan(0, readCount);

    public ReadOnlySpan<ResourceUse> Writes => uses.AsSpan(readCount, useCount - readCount);
}

/// <summary>
/// How the shaders use a resource of a set. The image is null for a buffer.
/// </summary>
internal readonly record struct ResourceUse(GraphicsDeviceObject Resource, TrackedImage? Image, SubresourceRange Range, ResourceAccess Access)
{
    /// <summary>
    /// Gets what a descriptor set needs, and how the shaders use its resources.
    /// </summary>
    /// <param name="layout">The layout of the set.</param>
    /// <param name="resources">The resources, which match the layout.</param>
    /// <param name="data">Receives the data of the descriptors.</param>
    /// <param name="uses">Receives the uses, the reads first. A resource bound several times has one for the reads and one for the writes, except for the different parts of an image.</param>
    /// <param name="readCount">The count of the resources that are only read.</param>
    /// <param name="useCount">The count of all the uses.</param>
    public static unsafe void Collect(ResourceLayout layout, ReadOnlySpan<BindableResource> resources, DescriptorData* data, Span<ResourceUse> uses, out int readCount, out int useCount)
    {
        useCount = 0;
        for (var i = 0; i < resources.Length; i++)
        {
            ref readonly var resource = ref resources[i];
            ref readonly var element = ref layout.Elements[i];
            var stages = VkFormats.VdToVkPipelineStages(element.Stages, layout.Device.Features);
            ResourceUse use;
            switch (element.Kind)
            {
                case ResourceKind.Sampler:
                    data[i].Image = new VkDescriptorImageInfo { sampler = ((Sampler)resource.Resource!).VkSampler };
                    continue;

                case ResourceKind.TextureReadOnly:
                case ResourceKind.TextureReadWrite:
                {
                    var texture = resource.Texture!;
                    var view = resource.Resource as TextureView;
                    var isWrite = element.Kind == ResourceKind.TextureReadWrite;
                    var tracking = texture.Tracking!;
                    use = new ResourceUse(texture, tracking, view?.Range ?? new SubresourceRange(0, tracking.MipLevels, 0, tracking.Layers), isWrite
                        ? new ResourceAccess(stages, VK_ACCESS_2_SHADER_STORAGE_READ_BIT | VK_ACCESS_2_SHADER_STORAGE_WRITE_BIT, tracking.RestingLayout, PassUse.StorageWrite)
                        : new ResourceAccess(stages, VK_ACCESS_2_SHADER_SAMPLED_READ_BIT, tracking.RestingLayout, PassUse.Read));
                    data[i].Image = new VkDescriptorImageInfo { imageView = view?.VkImageView ?? texture.GetFullView(), imageLayout = tracking.RestingLayout };
                    break;
                }

                default:
                {
                    var buffer = (DeviceBuffer)resource.Resource!;
                    use = new ResourceUse(buffer, null, default, element.Kind switch
                    {
                        ResourceKind.UniformBuffer => new ResourceAccess(stages, VK_ACCESS_2_UNIFORM_READ_BIT, PassUse: PassUse.Read),
                        ResourceKind.StructuredBufferReadOnly => new ResourceAccess(stages, VK_ACCESS_2_SHADER_STORAGE_READ_BIT, PassUse: PassUse.Read),
                        _ => new ResourceAccess(stages, VK_ACCESS_2_SHADER_STORAGE_READ_BIT | VK_ACCESS_2_SHADER_STORAGE_WRITE_BIT, PassUse: PassUse.StorageWrite)
                    });
                    data[i].Buffer = new VkDescriptorBufferInfo { buffer = buffer.VkBuffer, offset = resource.Offset, range = resource.SizeInBytes };
                    break;
                }
            }

            Add(uses, ref useCount, use);
        }

        readCount = 0;
        for (var i = 0; i < useCount; i++)
        {
            if (uses[i].Access.IsWrite) continue;
            (uses[readCount], uses[i]) = (uses[i], uses[readCount]);
            readCount++;
        }
    }

    // A buffer bound several times is used once, in all these ways. So is a part of an image: the other parts keep their own use, and the ones between them have none.
    // A read stays apart from a write: the tracker must see the read, to order it after a write of an earlier draw.
    private static void Add(Span<ResourceUse> uses, ref int count, in ResourceUse use)
    {
        for (var i = 0; i < count; i++)
        {
            ref var other = ref uses[i];
            if (other.Resource != use.Resource || other.Access.IsWrite != use.Access.IsWrite) continue;

            var range = other.Range;
            if (range != use.Range && (other.Access != use.Access || !range.TryUnion(use.Range, out range))) continue;

            other = other with
            {
                Range = range,
                Access = other.Access with
                {
                    Stages = other.Access.Stages | use.Access.Stages,
                    Access = other.Access.Access | use.Access.Access
                }
            };
            return;
        }
        uses[count++] = use;
    }
}

/// <summary>
/// What the update template of a layout reads for an element.
/// </summary>
[StructLayout(LayoutKind.Explicit)]
internal struct DescriptorData
{
    [FieldOffset(0)] public VkDescriptorImageInfo Image;
    [FieldOffset(0)] public VkDescriptorBufferInfo Buffer;
}
