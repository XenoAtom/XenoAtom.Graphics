// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Numerics;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// The shaders and all the fixed state of the draws or of the dispatches. See <see cref="GraphicsPipelineDescription"/> and <see cref="ComputePipelineDescription"/>.
/// </summary>
/// <remarks>
/// It owns its native pipeline and its native layout, and keeps its resource layouts alive.
/// </remarks>
public sealed unsafe class Pipeline : GraphicsDeviceObject
{
    // The layouts with a reference: less than all of them only when the constructor fails
    private readonly int _layoutCount;

    internal readonly vulkan.VkPipeline VkPipeline;
    internal readonly VkPipelineLayout VkPipelineLayout;
    internal readonly ResourceLayout[] ResourceLayouts;
    internal readonly PushConstantRangeDescription[] PushConstantRanges;
    internal readonly OutputDescription Outputs;
    internal readonly bool ScissorTestEnabled;
    internal readonly int VertexBufferCount;
    internal readonly bool HasInstanceDivisor;

    internal Pipeline(GraphicsDevice device, in GraphicsPipelineDescription description)
        : this(device, description.ResourceLayouts, description.PushConstantRanges)
    {
        Outputs = description.Outputs;
        ScissorTestEnabled = description.RasterizerState.ScissorTestEnabled;
        VertexBufferCount = description.ShaderSet.VertexLayouts.Length;
        HasInstanceDivisor = Array.Exists(description.ShaderSet.VertexLayouts, static layout => layout.InstanceStepRate > 1);
        VkPipeline = CreateWithShaders(description.ShaderSet.Shaders, description, static (Pipeline pipeline, in GraphicsPipelineDescription description) => pipeline.Create(description));
    }

    internal Pipeline(GraphicsDevice device, in ComputePipelineDescription description)
        : this(device, description.ResourceLayouts, description.PushConstantRanges)
    {
        IsComputePipeline = true;
        VkPipeline = CreateWithShaders([description.ComputeShader], description, static (Pipeline pipeline, in ComputePipelineDescription description) => pipeline.Create(description));
    }

    /// <summary>
    /// Checks an update of the push constants: Vulkan wants a range that has each byte for each stage, and all the stages of the ranges that it changes.
    /// </summary>
    internal void ThrowIfInvalidPushConstants(ShaderStages stages, uint offset, uint size)
    {
        var end = (ulong)offset + size;
        var foundStages = ShaderStages.None;
        var isValid = stages != ShaderStages.None && size != 0 && size % 4 == 0 && offset % 4 == 0;
        foreach (ref readonly var range in PushConstantRanges.AsSpan())
        {
            var rangeEnd = (ulong)range.Offset + range.Size;
            if (offset >= rangeEnd || end <= range.Offset) continue;

            isValid &= (range.ShaderStage & ~stages) == 0 && offset >= range.Offset && end <= rangeEnd;
            foundStages |= range.ShaderStage;
        }
        if (!isValid || foundStages != stages)
        {
            throw new GraphicsException($"The {size} bytes of push constants at the offset {offset} for {stages} must be aligned to 4 bytes, and in the ranges of the {nameof(Pipeline)} with these stages.");
        }
    }

    private vulkan.VkPipeline Create(in GraphicsPipelineDescription description)
    {
        var device = Device;

        // Blending: there must be as many attachments as color targets, also when there is none
        var blendAttachments = description.BlendState.AttachmentStates.AsSpan(0, Outputs.ColorAttachments.Length);
        var vkBlendAttachments = stackalloc VkPipelineColorBlendAttachmentState[blendAttachments.Length];
        for (var i = 0; i < blendAttachments.Length; i++)
        {
            ref readonly var attachment = ref blendAttachments[i];
            vkBlendAttachments[i] = new VkPipelineColorBlendAttachmentState
            {
                srcColorBlendFactor = VkFormats.VdToVkBlendFactor(attachment.SourceColorFactor),
                dstColorBlendFactor = VkFormats.VdToVkBlendFactor(attachment.DestinationColorFactor),
                colorBlendOp = VkFormats.VdToVkBlendOp(attachment.ColorFunction),
                srcAlphaBlendFactor = VkFormats.VdToVkBlendFactor(attachment.SourceAlphaFactor),
                dstAlphaBlendFactor = VkFormats.VdToVkBlendFactor(attachment.DestinationAlphaFactor),
                alphaBlendOp = VkFormats.VdToVkBlendOp(attachment.AlphaFunction),
                colorWriteMask = VkFormats.VdToVkColorWriteMask(attachment.ColorWriteMask),
                blendEnable = attachment.BlendEnabled
            };
        }
        var blendState = new VkPipelineColorBlendStateCreateInfo { attachmentCount = (uint)blendAttachments.Length, pAttachments = vkBlendAttachments };
        blendState.blendConstants[0] = description.BlendState.BlendFactor.R;
        blendState.blendConstants[1] = description.BlendState.BlendFactor.G;
        blendState.blendConstants[2] = description.BlendState.BlendFactor.B;
        blendState.blendConstants[3] = description.BlendState.BlendFactor.A;

        var rasterizationState = new VkPipelineRasterizationStateCreateInfo
        {
            cullMode = VkFormats.VdToVkCullMode(description.RasterizerState.CullMode),
            polygonMode = VkFormats.VdToVkPolygonMode(description.RasterizerState.FillMode),
            depthClampEnable = !description.RasterizerState.DepthClipEnabled,
            frontFace = description.RasterizerState.FrontFace == FrontFace.Clockwise ? VK_FRONT_FACE_CLOCKWISE : VK_FRONT_FACE_COUNTER_CLOCKWISE,
            depthBiasEnable = description.RasterizerState.DepthBias != 0 || description.RasterizerState.SlopeScaledDepthBias != 0,
            depthBiasConstantFactor = description.RasterizerState.DepthBias,
            depthBiasSlopeFactor = description.RasterizerState.SlopeScaledDepthBias,
            depthBiasClamp = description.RasterizerState.DepthBiasClamp,
            lineWidth = 1f
        };

        ref readonly var depthStencil = ref description.DepthStencilState;
        var depthStencilState = new VkPipelineDepthStencilStateCreateInfo
        {
            depthWriteEnable = depthStencil.DepthWriteEnabled,
            depthTestEnable = depthStencil.DepthTestEnabled,
            depthCompareOp = VkFormats.VdToVkCompareOp(depthStencil.DepthComparison),
            stencilTestEnable = depthStencil.StencilTestEnabled,
            front = GetStencilState(depthStencil, depthStencil.StencilFront),
            back = GetStencilState(depthStencil, depthStencil.StencilBack)
        };

        var multisampleState = new VkPipelineMultisampleStateCreateInfo
        {
            rasterizationSamples = VkFormats.VdToVkSampleCount(Outputs.SampleCount),
            alphaToCoverageEnable = description.BlendState.AlphaToCoverageEnabled
        };

        var inputAssemblyState = new VkPipelineInputAssemblyStateCreateInfo
        {
            topology = VkFormats.VdToVkPrimitiveTopology(description.PrimitiveTopology),
            // Metal always restarts indexed strips at the maximum index. MoltenVK warns if asked to disable it.
            primitiveRestartEnable = Device.Adapter.IsMoltenVK && description.PrimitiveTopology is PrimitiveTopology.LineStrip or PrimitiveTopology.TriangleStrip
        };

        // The locations of the attributes are consecutive through all the buffers
        var vertexLayouts = description.ShaderSet.VertexLayouts;
        var attributeCount = 0;
        foreach (var vertexLayout in vertexLayouts) attributeCount += vertexLayout.Elements.Length;
        var bindings = stackalloc VkVertexInputBindingDescription[vertexLayouts.Length];
        var attributes = stackalloc VkVertexInputAttributeDescription[attributeCount];
        var divisors = stackalloc VkVertexInputBindingDivisorDescription[vertexLayouts.Length];
        var divisorCount = 0u;
        var location = 0u;
        for (var binding = 0u; binding < vertexLayouts.Length; binding++)
        {
            ref readonly var vertexLayout = ref vertexLayouts[binding];
            bindings[binding] = new VkVertexInputBindingDescription
            {
                binding = binding,
                inputRate = vertexLayout.InstanceStepRate != 0 ? VK_VERTEX_INPUT_RATE_INSTANCE : VK_VERTEX_INPUT_RATE_VERTEX,
                stride = vertexLayout.Stride
            };
            if (vertexLayout.InstanceStepRate > 1) divisors[divisorCount++] = new VkVertexInputBindingDivisorDescription { binding = binding, divisor = vertexLayout.InstanceStepRate };

            var end = 0u;
            foreach (ref readonly var element in vertexLayout.Elements.AsSpan())
            {
                attributes[location] = new VkVertexInputAttributeDescription
                {
                    format = VkFormats.VdToVkVertexElementFormat(element.Format),
                    binding = binding,
                    location = location,
                    offset = VertexLayoutDescription.GetOffset(element, ref end)
                };
                location++;
            }
        }
        var divisorState = new VkPipelineVertexInputDivisorStateCreateInfo { vertexBindingDivisorCount = divisorCount, pVertexBindingDivisors = divisors };
        var vertexInputState = new VkPipelineVertexInputStateCreateInfo
        {
            pNext = divisorCount > 0 ? &divisorState : null,
            vertexBindingDescriptionCount = (uint)vertexLayouts.Length,
            pVertexBindingDescriptions = bindings,
            vertexAttributeDescriptionCount = (uint)attributeCount,
            pVertexAttributeDescriptions = attributes
        };

        var constants = description.ShaderSet.Specializations ?? [];
        var constantData = stackalloc ulong[constants.Length];
        var constantEntries = stackalloc VkSpecializationMapEntry[constants.Length];
        var specialization = GetSpecialization(constants, constantData, constantEntries);

        var shaders = description.ShaderSet.Shaders;
        var stages = stackalloc VkPipelineShaderStageCreateInfo[shaders.Length];
        for (var i = 0; i < shaders.Length; i++) stages[i] = GetStage(shaders[i], &specialization);

        var dynamicStates = stackalloc VkDynamicState[2] { VK_DYNAMIC_STATE_VIEWPORT_WITH_COUNT, VK_DYNAMIC_STATE_SCISSOR_WITH_COUNT };
        var dynamicState = new VkPipelineDynamicStateCreateInfo { dynamicStateCount = 2, pDynamicStates = dynamicStates };
        var viewportState = new VkPipelineViewportStateCreateInfo();

        // The formats of the targets
        var colorFormats = stackalloc VkFormat[Outputs.ColorAttachments.Length];
        for (var i = 0; i < Outputs.ColorAttachments.Length; i++) colorFormats[i] = VkFormats.VdToVkPixelFormat(Outputs.ColorAttachments[i].Format);
        var rendering = new VkPipelineRenderingCreateInfo { colorAttachmentCount = (uint)Outputs.ColorAttachments.Length, pColorAttachmentFormats = colorFormats };
        if (Outputs.DepthAttachment is { } depth)
        {
            rendering.depthAttachmentFormat = VkFormats.VdToVkPixelFormat(depth.Format, toDepthFormat: true);
            if (FormatHelpers.IsStencilFormat(depth.Format)) rendering.stencilAttachmentFormat = rendering.depthAttachmentFormat;
        }

        var info = new VkGraphicsPipelineCreateInfo
        {
            pNext = &rendering,
            stageCount = (uint)shaders.Length,
            pStages = stages,
            pVertexInputState = &vertexInputState,
            pInputAssemblyState = &inputAssemblyState,
            pViewportState = &viewportState,
            pRasterizationState = &rasterizationState,
            pMultisampleState = &multisampleState,
            pDepthStencilState = &depthStencilState,
            pColorBlendState = &blendState,
            pDynamicState = &dynamicState,
            layout = VkPipelineLayout
        };
        vulkan.VkPipeline pipeline;
        vkCreateGraphicsPipelines(device.VkDevice, device.VkPipelineCache, 1, &info, null, &pipeline).VkCheck("Unable to create a pipeline.");
        return pipeline;
    }

    private vulkan.VkPipeline Create(in ComputePipelineDescription description)
    {
        var device = Device;
        var constants = description.Specializations ?? [];
        var constantData = stackalloc ulong[constants.Length];
        var constantEntries = stackalloc VkSpecializationMapEntry[constants.Length];
        var specialization = GetSpecialization(constants, constantData, constantEntries);

        var info = new VkComputePipelineCreateInfo { stage = GetStage(description.ComputeShader, &specialization), layout = VkPipelineLayout };
        var subgroupSize = new VkPipelineShaderStageRequiredSubgroupSizeCreateInfo { requiredSubgroupSize = description.RequestedSubgroupSize };
        if (description.RequestedSubgroupSize != 0) info.stage.pNext = &subgroupSize;

        vulkan.VkPipeline pipeline;
        vkCreateComputePipelines(device.VkDevice, device.VkPipelineCache, 1, &info, null, &pipeline).VkCheck("Unable to create a pipeline.");
        return pipeline;
    }

    private Pipeline(GraphicsDevice device, ResourceLayout[]? resourceLayouts, PushConstantRangeDescription[]? pushConstantRanges) : base(device)
    {
        ResourceLayouts = [.. resourceLayouts ?? []];
        PushConstantRanges = [.. pushConstantRanges ?? []];

        try
        {
            for (; _layoutCount < ResourceLayouts.Length; _layoutCount++) ResourceLayouts[_layoutCount].AddReference();

            var setLayouts = stackalloc VkDescriptorSetLayout[ResourceLayouts.Length];
            for (var i = 0; i < ResourceLayouts.Length; i++) setLayouts[i] = ResourceLayouts[i].VkDescriptorSetLayout;
            var ranges = stackalloc VkPushConstantRange[PushConstantRanges.Length];
            for (var i = 0; i < PushConstantRanges.Length; i++)
            {
                var range = PushConstantRanges[i];
                ranges[i] = new VkPushConstantRange { stageFlags = VkFormats.VdToVkShaderStages(range.ShaderStage), offset = range.Offset, size = range.Size };
            }
            var info = new VkPipelineLayoutCreateInfo
            {
                setLayoutCount = (uint)ResourceLayouts.Length,
                pSetLayouts = setLayouts,
                pushConstantRangeCount = (uint)PushConstantRanges.Length,
                pPushConstantRanges = ranges
            };
            vkCreatePipelineLayout(device.VkDevice, info, null, out var layout).VkCheck("Unable to create the layout of a pipeline.");
            VkPipelineLayout = layout;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the native <c>VkPipeline</c>, owned by this object.
    /// </summary>
    public nint Handle => VkPipeline.Value.Handle;

    /// <summary>
    /// Gets a value indicating whether this pipeline is for the dispatches, and not for the draws.
    /// </summary>
    public bool IsComputePipeline { get; }

    private protected override void SetNativeName(string name)
    {
        Device.SetNativeName(VK_OBJECT_TYPE_PIPELINE, VkPipeline.Value.Handle, name);
        Device.SetNativeName(VK_OBJECT_TYPE_PIPELINE_LAYOUT, VkPipelineLayout.Value.Handle, name);
    }

    internal override void DestroyNative()
    {
        vkDestroyPipeline(Device.VkDevice, VkPipeline, null);
        vkDestroyPipelineLayout(Device.VkDevice, VkPipelineLayout, null);
        for (var i = 0; i < _layoutCount; i++) ResourceLayouts[i].ReleaseReference();
    }

    private delegate vulkan.VkPipeline CreateDelegate<T>(Pipeline pipeline, in T description);

    // The shaders are needed only during the creation: another thread can dispose them meanwhile
    private vulkan.VkPipeline CreateWithShaders<T>(ReadOnlySpan<Shader> shaders, in T description, CreateDelegate<T> create)
    {
        var retainedCount = 0;
        try
        {
            for (; retainedCount < shaders.Length; retainedCount++) shaders[retainedCount].AddReference();
            return create(this, description);
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            for (var i = 0; i < retainedCount; i++) shaders[i].ReleaseReference();
        }
    }

    private static VkPipelineShaderStageCreateInfo GetStage(Shader shader, VkSpecializationInfo* specialization) => new()
    {
        module = shader.VkShaderModule,
        stage = VkFormats.VdToVkShaderStages(shader.Stage),
        pName = shader.NativeEntryPoint,
        pSpecializationInfo = specialization->mapEntryCount > 0 ? specialization : null
    };

    private static VkSpecializationInfo GetSpecialization(ReadOnlySpan<SpecializationConstant> constants, ulong* data, VkSpecializationMapEntry* entries)
    {
        for (var i = 0; i < constants.Length; i++)
        {
            data[i] = constants[i].Data;
            entries[i] = new VkSpecializationMapEntry
            {
                constantID = constants[i].ID,
                offset = (uint)(i * sizeof(ulong)),
                size = VkFormats.GetSpecializationConstantSize(constants[i].Type)
            };
        }
        return new VkSpecializationInfo { mapEntryCount = (uint)constants.Length, pMapEntries = entries, dataSize = (nuint)(constants.Length * sizeof(ulong)), pData = data };
    }

    private static VkStencilOpState GetStencilState(in DepthStencilStateDescription description, in StencilBehaviorDescription behavior) => new()
    {
        failOp = VkFormats.VdToVkStencilOp(behavior.Fail),
        passOp = VkFormats.VdToVkStencilOp(behavior.Pass),
        depthFailOp = VkFormats.VdToVkStencilOp(behavior.DepthFail),
        compareOp = VkFormats.VdToVkCompareOp(behavior.Comparison),
        compareMask = description.StencilReadMask,
        writeMask = description.StencilWriteMask,
        reference = description.StencilReference
    };
}
