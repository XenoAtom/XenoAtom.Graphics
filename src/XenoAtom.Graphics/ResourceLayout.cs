// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Threading;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// The kinds of the resources that a <see cref="ResourceSet"/> gives to the shaders of a <see cref="Pipeline"/>. See <see cref="ResourceLayoutDescription"/>.
/// </summary>
/// <remarks>
/// It owns the native descriptor pools of its sets, and stays alive as long as one of them.
/// </remarks>
public sealed unsafe class ResourceLayout : GraphicsDeviceObject
{
    private const int FirstPoolSize = 16;
    private const int MaxPoolSize = 256;

    private readonly Lock _lock = new();
    private readonly List<VkDescriptorPool> _pools = new();
    private readonly Stack<VkDescriptorSet> _freeSets = new();
    private readonly VkDescriptorUpdateTemplate _updateTemplate;
    private int _nextPoolSize = FirstPoolSize;

    internal readonly ResourceLayoutElementDescription[] Elements;
    internal readonly int DynamicBufferCount;
    internal readonly VkDescriptorSetLayout VkDescriptorSetLayout;

    internal ResourceLayout(GraphicsDevice device, in ResourceLayoutDescription description) : base(device)
    {
        Elements = [.. description.Elements];
        var count = Elements.Length;
        try
        {
            var bindings = stackalloc VkDescriptorSetLayoutBinding[count];
            var entries = stackalloc VkDescriptorUpdateTemplateEntry[count];
            for (var i = 0; i < count; i++)
            {
                ref readonly var element = ref Elements[i];
                var type = VkFormats.VdToVkDescriptorType(element.Kind, element.Options);
                bindings[i] = new VkDescriptorSetLayoutBinding
                {
                    binding = (uint)i,
                    descriptorCount = 1,
                    descriptorType = type,
                    stageFlags = VkFormats.VdToVkShaderStages(element.Stages)
                };
                entries[i] = new VkDescriptorUpdateTemplateEntry
                {
                    dstBinding = (uint)i,
                    descriptorCount = 1,
                    descriptorType = type,
                    offset = (nuint)(i * sizeof(DescriptorData))
                };
                if (IsDynamic(i)) DynamicBufferCount++;
            }

            var layoutInfo = new VkDescriptorSetLayoutCreateInfo { bindingCount = (uint)count, pBindings = bindings };
            vkCreateDescriptorSetLayout(device.VkDevice, layoutInfo, null, out var setLayout).VkCheck("Unable to create the layout of a descriptor set.");
            VkDescriptorSetLayout = setLayout;

            // A template must have an entry
            if (count == 0) return;

            var templateInfo = new VkDescriptorUpdateTemplateCreateInfo
            {
                descriptorUpdateEntryCount = (uint)count,
                pDescriptorUpdateEntries = entries,
                templateType = VK_DESCRIPTOR_UPDATE_TEMPLATE_TYPE_DESCRIPTOR_SET,
                descriptorSetLayout = VkDescriptorSetLayout
            };
            vkCreateDescriptorUpdateTemplate(device.VkDevice, templateInfo, null, out var updateTemplate).VkCheck("Unable to create the update template of a descriptor set.");
            _updateTemplate = updateTemplate;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal bool IsDynamic(int element) => (Elements[element].Options & ResourceLayoutElementOptions.DynamicBinding) != 0;

    /// <summary>
    /// Checks whether a set with another layout can be bound where this one is expected.
    /// </summary>
    internal bool IsCompatibleWith(ResourceLayout other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (Elements.Length != other.Elements.Length) return false;
        for (var i = 0; i < Elements.Length; i++)
        {
            ref readonly var left = ref Elements[i];
            ref readonly var right = ref other.Elements[i];
            if (left.Kind != right.Kind || left.Stages != right.Stages || left.Options != right.Options) return false;
        }
        return true;
    }

    /// <summary>
    /// Takes a descriptor set, whose content is undefined. It must be given back with <see cref="FreeSet"/>, once the GPU does not use it any more.
    /// </summary>
    internal VkDescriptorSet AllocateSet()
    {
        lock (_lock)
        {
            if (_freeSets.Count == 0) CreatePool();
            return _freeSets.Pop();
        }
    }

    internal void FreeSet(VkDescriptorSet set)
    {
        lock (_lock)
        {
            _freeSets.Push(set);
        }
    }

    internal void UpdateSet(VkDescriptorSet set, DescriptorData* data)
    {
        if (Elements.Length > 0) vkUpdateDescriptorSetWithTemplate(Device.VkDevice, set, _updateTemplate, data);
    }

    private protected override void SetNativeName(string name) => Device.SetNativeName(VK_OBJECT_TYPE_DESCRIPTOR_SET_LAYOUT, VkDescriptorSetLayout.Value.Handle, name);

    internal override void DestroyNative()
    {
        foreach (var pool in _pools) vkDestroyDescriptorPool(Device.VkDevice, pool, null);
        if (_updateTemplate != default) vkDestroyDescriptorUpdateTemplate(Device.VkDevice, _updateTemplate, null);
        vkDestroyDescriptorSetLayout(Device.VkDevice, VkDescriptorSetLayout, null);
    }

    // The sets of a pool all have this layout: they are allocated at once and then reused, so that a pool is never fragmented
    private void CreatePool()
    {
        var setCount = _nextPoolSize;
        var sizes = stackalloc VkDescriptorPoolSize[Elements.Length];
        var sizeCount = 0;
        foreach (ref readonly var element in Elements.AsSpan())
        {
            var type = VkFormats.VdToVkDescriptorType(element.Kind, element.Options);
            var index = 0;
            while (index < sizeCount && sizes[index].type != type) index++;
            if (index == sizeCount) sizes[sizeCount++] = new VkDescriptorPoolSize { type = type };
            sizes[index].descriptorCount += (uint)setCount;
        }

        var poolInfo = new VkDescriptorPoolCreateInfo { maxSets = (uint)setCount, poolSizeCount = (uint)sizeCount, pPoolSizes = sizes };
        vkCreateDescriptorPool(Device.VkDevice, poolInfo, null, out var pool).VkCheck("Unable to create a descriptor pool.");
        _pools.Add(pool);

        var layouts = stackalloc VkDescriptorSetLayout[setCount];
        new Span<VkDescriptorSetLayout>(layouts, setCount).Fill(VkDescriptorSetLayout);
        var sets = stackalloc VkDescriptorSet[setCount];
        var allocateInfo = new VkDescriptorSetAllocateInfo { descriptorPool = pool, descriptorSetCount = (uint)setCount, pSetLayouts = layouts };
        vkAllocateDescriptorSets(Device.VkDevice, allocateInfo, sets).VkCheck("Unable to allocate descriptor sets.");
        for (var i = setCount - 1; i >= 0; i--) _freeSets.Push(sets[i]);
        _nextPoolSize = Math.Min(setCount * 2, MaxPoolSize);
    }
}
