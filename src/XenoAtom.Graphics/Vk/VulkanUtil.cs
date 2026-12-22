// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Vk;

internal static unsafe class VulkanUtil
{
    public static VkPipelineStageFlags2 ToVkPipelineStage(GraphicsPipelineStage stage) => stage switch
    {
        GraphicsPipelineStage.None => 0,
        GraphicsPipelineStage.TopOfPipe => VK_PIPELINE_STAGE_2_TOP_OF_PIPE_BIT,
        GraphicsPipelineStage.BottomOfPipe => VK_PIPELINE_STAGE_2_BOTTOM_OF_PIPE_BIT,
        GraphicsPipelineStage.VertexShader => VK_PIPELINE_STAGE_2_VERTEX_SHADER_BIT,
        GraphicsPipelineStage.TessellationControlShader => VK_PIPELINE_STAGE_2_TESSELLATION_CONTROL_SHADER_BIT,
        GraphicsPipelineStage.TessellationEvaluationShader => VK_PIPELINE_STAGE_2_TESSELLATION_EVALUATION_SHADER_BIT,
        GraphicsPipelineStage.GeometryShader => VK_PIPELINE_STAGE_2_GEOMETRY_SHADER_BIT,
        GraphicsPipelineStage.FragmentShader => VK_PIPELINE_STAGE_2_FRAGMENT_SHADER_BIT,
        GraphicsPipelineStage.EarlyFragmentTests => VK_PIPELINE_STAGE_2_EARLY_FRAGMENT_TESTS_BIT,
        GraphicsPipelineStage.LateFragmentTests => VK_PIPELINE_STAGE_2_LATE_FRAGMENT_TESTS_BIT,
        GraphicsPipelineStage.ColorAttachmentOutput => VK_PIPELINE_STAGE_2_COLOR_ATTACHMENT_OUTPUT_BIT,
        GraphicsPipelineStage.ComputeShader => VK_PIPELINE_STAGE_2_COMPUTE_SHADER_BIT,
        GraphicsPipelineStage.Transfer => VK_PIPELINE_STAGE_2_ALL_TRANSFER_BIT,
        GraphicsPipelineStage.AllGraphics => VK_PIPELINE_STAGE_2_ALL_GRAPHICS_BIT,
        GraphicsPipelineStage.AllCommands => VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT,
        _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, null)
    };

    public static VkMemoryType GetMemoryType(this VkPhysicalDeviceMemoryProperties memoryProperties, uint index) => (&memoryProperties.memoryTypes[0])[index];
}
