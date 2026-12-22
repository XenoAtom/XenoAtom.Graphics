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

    internal readonly ResourceLayout Layout;
    internal readonly VkDescriptorSet VkDescriptorSet;

    // How the shaders use the resources: the reads, then the writes
    private readonly ResourceUse[] _uses;
    private readonly int _readCount;
    private readonly int _useCount;

    internal ResourceSet(GraphicsDevice device, in ResourceSetDescription description) : base(device)
    {
        Layout = description.Layout;
        _resources = [.. description.BoundResources];

        var data = stackalloc DescriptorData[_resources.Length];
        var maximumUseCount = 0;
        foreach (var element in Layout.Elements)
        {
            if (element.Kind != ResourceKind.Sampler) maximumUseCount++;
        }
        _uses = maximumUseCount == 0 ? [] : new ResourceUse[maximumUseCount];
        for (var i = 0; i < _resources.Length; i++)
        {
            ref readonly var resource = ref _resources[i];
            ref readonly var element = ref Layout.Elements[i];
            var stages = VkFormats.VdToVkPipelineStages(element.Stages, device.Features);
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

            AddUse(_uses, ref _useCount, use);
        }

        for (var i = 0; i < _useCount; i++)
        {
            if (_uses[i].Access.IsWrite) continue;
            (_uses[_readCount], _uses[i]) = (_uses[i], _uses[_readCount]);
            _readCount++;
        }

        // From here, only what destroys the set can fail
        Layout.AddReference();
        var retained = 0;
        try
        {
            for (; retained < _resources.Length; retained++) _resources[retained].Resource!.AddReference();
            VkDescriptorSet = Layout.AllocateSet();
        }
        catch
        {
            for (var i = 0; i < retained; i++) _resources[i].Resource!.ReleaseReference();
            Layout.ReleaseReference();
            throw;
        }
        Layout.UpdateSet(VkDescriptorSet, data);
    }

    /// <summary>
    /// Gets how the shaders use the resources that they only read. A command declares them before the <see cref="Writes"/>.
    /// </summary>
    internal ReadOnlySpan<ResourceUse> Reads => _uses.AsSpan(0, _readCount);

    /// <summary>
    /// Gets how the shaders use the resources that they write.
    /// </summary>
    internal ReadOnlySpan<ResourceUse> Writes => _uses.AsSpan(_readCount, _useCount - _readCount);

    internal uint GetOffset(int element) => _resources[element].Offset;

    private protected override void SetNativeName(string name) => Device.SetNativeName(VK_OBJECT_TYPE_DESCRIPTOR_SET, VkDescriptorSet.Value.Handle, name);

    internal override void DestroyNative()
    {
        Layout.FreeSet(VkDescriptorSet);
        foreach (var resource in _resources) resource.Resource!.ReleaseReference();
        Layout.ReleaseReference();
    }

    // A resource bound several times is used once, in all these ways
    private static void AddUse(ResourceUse[] uses, ref int count, in ResourceUse use)
    {
        for (var i = 0; i < count; i++)
        {
            ref var other = ref uses[i];
            if (other.Resource != use.Resource) continue;

            other = other with
            {
                Range = other.Range.Union(use.Range),
                Access = other.Access with
                {
                    Stages = other.Access.Stages | use.Access.Stages,
                    Access = other.Access.Access | use.Access.Access,
                    PassUse = other.Access.PassUse > use.Access.PassUse ? other.Access.PassUse : use.Access.PassUse
                }
            };
            return;
        }
        uses[count++] = use;
    }
}

/// <summary>
/// How the shaders use a resource of a set. The image is null for a buffer.
/// </summary>
internal readonly record struct ResourceUse(GraphicsDeviceObject Resource, TrackedImage? Image, SubresourceRange Range, ResourceAccess Access);

/// <summary>
/// What the update template of a layout reads for an element.
/// </summary>
[StructLayout(LayoutKind.Explicit)]
internal struct DescriptorData
{
    [FieldOffset(0)] public VkDescriptorImageInfo Image;
    [FieldOffset(0)] public VkDescriptorBufferInfo Buffer;
}
