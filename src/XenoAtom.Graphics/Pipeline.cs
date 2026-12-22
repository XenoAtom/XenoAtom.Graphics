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
    internal readonly vulkan.VkPipeline VkPipeline;
    internal readonly VkPipelineLayout VkPipelineLayout;
    internal readonly ResourceLayout[] ResourceLayouts;
    internal readonly PushConstantRangeDescription[] PushConstantRanges;
    internal readonly OutputDescription Outputs;
    internal readonly bool ScissorTestEnabled;
    internal readonly int VertexBufferCount;

    internal Pipeline(GraphicsDevice device, in GraphicsPipelineDescription description)
        : this(device, description.ResourceLayouts, description.PushConstantRanges)
    {
        Outputs = description.Outputs;
        ScissorTestEnabled = description.RasterizerState.ScissorTestEnabled;
        VertexBufferCount = description.ShaderSet.VertexLayouts.Length;

        // Blending
        var blendAttachments = description.BlendState.AttachmentStates;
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

        var inputAssemblyState = new VkPipelineInputAssemblyStateCreateInfo { topology = VkFormats.VdToVkPrimitiveTopology(description.PrimitiveTopology) };

        // The locations of the attributes are consecutive through all the buffers
        var vertexLayouts = description.ShaderSet.VertexLayouts;
        var attributeCount = 0;
        foreach (var vertexLayout in vertexLayouts) attributeCount += vertexLayout.Elements.Length;
        var bindings = stackalloc VkVertexInputBindingDescription[vertexLayouts.Length];
        var attributes = stackalloc VkVertexInputAttributeDescription[attributeCount];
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

            var offset = 0u;
            foreach (var element in vertexLayout.Elements)
            {
                attributes[location] = new VkVertexInputAttributeDescription
                {
                    format = VkFormats.VdToVkVertexElementFormat(element.Format),
                    binding = binding,
                    location = location,
                    offset = element.Offset != 0 ? element.Offset : offset
                };
                offset += FormatSizeHelpers.GetSizeInBytes(element.Format);
                location++;
            }
        }
        var vertexInputState = new VkPipelineVertexInputStateCreateInfo
        {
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
        CheckCreated(vkCreateGraphicsPipelines(device.VkDevice, device.VkPipelineCache, 1, &info, null, &pipeline));
        VkPipeline = pipeline;
    }

    internal Pipeline(GraphicsDevice device, in ComputePipelineDescription description)
        : this(device, description.ResourceLayouts, description.PushConstantRanges)
    {
        IsComputePipeline = true;

        var constants = description.Specializations ?? [];
        var constantData = stackalloc ulong[constants.Length];
        var constantEntries = stackalloc VkSpecializationMapEntry[constants.Length];
        var specialization = GetSpecialization(constants, constantData, constantEntries);

        var info = new VkComputePipelineCreateInfo { stage = GetStage(description.ComputeShader, &specialization), layout = VkPipelineLayout };
        var subgroupSize = new VkPipelineShaderStageRequiredSubgroupSizeCreateInfo { requiredSubgroupSize = description.RequestedSubgroupSize };
        if (description.RequestedSubgroupSize != 0) info.stage.pNext = &subgroupSize;

        vulkan.VkPipeline pipeline;
        CheckCreated(vkCreateComputePipelines(device.VkDevice, device.VkPipelineCache, 1, &info, null, &pipeline));
        VkPipeline = pipeline;
    }

    private Pipeline(GraphicsDevice device, ResourceLayout[] resourceLayouts, PushConstantRangeDescription[]? pushConstantRanges) : base(device)
    {
        ResourceLayouts = [.. resourceLayouts];
        PushConstantRanges = [.. pushConstantRanges ?? []];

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
        vkCreatePipelineLayout(device.VkDevice, info, null, out VkPipelineLayout).VkCheck("Unable to create the layout of a pipeline.");
        foreach (var layout in ResourceLayouts) layout.AddReference();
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
        if (VkPipeline != default) vkDestroyPipeline(Device.VkDevice, VkPipeline, null);
        vkDestroyPipelineLayout(Device.VkDevice, VkPipelineLayout, null);
        foreach (var layout in ResourceLayouts) layout.ReleaseReference();
    }

    private void CheckCreated(VkResult result)
    {
        if (result == VK_SUCCESS) return;
        Dispose();
        result.VkCheck("Unable to create a pipeline.");
    }

    private static VkPipelineShaderStageCreateInfo GetStage(Shader shader, VkSpecializationInfo* specialization) => new()
    {
        module = shader.VkShaderModule,
        stage = VkFormats.VdToVkShaderStages(shader.Stage),
        pName = (byte*)shader.EntryPoint,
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
