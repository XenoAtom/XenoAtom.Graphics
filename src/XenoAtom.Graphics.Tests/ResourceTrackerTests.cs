// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Tests the barriers found by <see cref="ResourceTracker"/>, without a GPU.
/// </summary>
[TestClass]
public class ResourceTrackerTests
{
    private const VkPipelineStageFlags2 AllCommands = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
    private const VkPipelineStageFlags2 Compute = VK_PIPELINE_STAGE_2_COMPUTE_SHADER_BIT;
    private const VkPipelineStageFlags2 Fragment = VK_PIPELINE_STAGE_2_FRAGMENT_SHADER_BIT;
    private const VkPipelineStageFlags2 Vertex = VK_PIPELINE_STAGE_2_VERTEX_SHADER_BIT;
    private const VkPipelineStageFlags2 Transfer = VK_PIPELINE_STAGE_2_ALL_TRANSFER_BIT;
    private const VkAccessFlags2 ShaderRead = VK_ACCESS_2_SHADER_STORAGE_READ_BIT;
    private const VkAccessFlags2 ShaderWrite = VK_ACCESS_2_SHADER_STORAGE_WRITE_BIT;

    private static readonly ResourceAccess ComputeRead = new(Compute, ShaderRead);
    private static readonly ResourceAccess ComputeWrite = new(Compute, ShaderRead | ShaderWrite);
    private static readonly ResourceAccess DrawRead = new(Fragment, ShaderRead, PassUse: PassUse.Read);
    private static readonly ResourceAccess DrawWrite = new(Fragment, ShaderRead | ShaderWrite, PassUse: PassUse.StorageWrite);
    private static readonly ResourceAccess VertexWrite = new(Vertex, ShaderRead | ShaderWrite, PassUse: PassUse.StorageWrite);
    private static readonly ResourceAccess Sample = new(Fragment, VK_ACCESS_2_SHADER_SAMPLED_READ_BIT, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, PassUse.Read);

    private static readonly SubresourceRange OneSubresource = new(0, 1, 0, 1);

    private readonly ResourceTracker _tracker = new();

    private static TrackedImage CreateImage(int id = 1, uint mipLevels = 1, uint layers = 1)
        => new(id, default, VK_IMAGE_ASPECT_COLOR_BIT, mipLevels, layers, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL);

    private void Record() => _tracker.ClearBarriers();

    [TestMethod]
    public void OnlyReads_NeedNoBarrier()
    {
        _tracker.UseBuffer(0, null, ComputeRead);
        _tracker.UseImage(CreateImage(), null, OneSubresource, Sample);
        _tracker.UseBuffer(0, null, DrawRead);
        _tracker.Finish();
        Assert.IsTrue(_tracker.Barriers.IsEmpty);
    }

    [TestMethod]
    public void FirstWrite_WaitsForAllEarlierCommands_OncePerRecording()
    {
        // Another recording may have read the buffer at any stage, even when this one read it before in a single stage
        _tracker.UseBuffer(0, null, ComputeRead);
        _tracker.UseBuffer(0, null, ResourceAccess.CopyDestination);
        Assert.AreEqual(AllCommands, _tracker.Barriers.SourceStages);
        Assert.AreEqual(AllCommands, _tracker.Barriers.DestinationStages & AllCommands);
        Record();

        _tracker.UseBuffer(1, null, ResourceAccess.CopyDestination);
        Assert.IsTrue(_tracker.Barriers.IsEmpty, "The first barrier covers all the resources");
    }

    [TestMethod]
    public void WriteThenRead_MakesTheWriteVisible_OncePerStage()
    {
        _tracker.UseBuffer(0, null, ResourceAccess.CopyDestination);
        Record();

        _tracker.UseBuffer(0, null, ComputeRead);
        Assert.AreEqual(Transfer, _tracker.Barriers.SourceStages);
        Assert.AreEqual(VK_ACCESS_2_TRANSFER_WRITE_BIT, _tracker.Barriers.SourceAccess);
        Assert.AreEqual(Compute, _tracker.Barriers.DestinationStages);
        Record();

        _tracker.UseBuffer(0, null, ComputeRead);
        Assert.IsTrue(_tracker.Barriers.IsEmpty);

        _tracker.UseBuffer(0, null, DrawRead);
        Assert.AreEqual(Transfer, _tracker.Barriers.SourceStages);
        Assert.AreEqual(Fragment, _tracker.Barriers.DestinationStages);
    }

    [TestMethod]
    public void ReadThenWrite_WaitsForTheReads()
    {
        _tracker.UseBuffer(0, null, ResourceAccess.CopyDestination);
        Record();
        _tracker.UseBuffer(0, null, ComputeRead);
        Record();
        _tracker.UseBuffer(0, null, ResourceAccess.CopyDestination);
        Assert.AreEqual(Transfer | Compute, _tracker.Barriers.SourceStages);
    }

    [TestMethod]
    public void WritesOfDispatches_AreOrdered()
    {
        _tracker.UseBuffer(0, null, ComputeWrite);
        Record();
        _tracker.UseBuffer(0, null, ComputeWrite);
        Assert.AreEqual(Compute, _tracker.Barriers.SourceStages);
        Assert.AreEqual(ShaderWrite, _tracker.Barriers.SourceAccess);
        Assert.AreEqual(Compute, _tracker.Barriers.DestinationStages);
        Assert.AreEqual(VK_ACCESS_2_MEMORY_READ_BIT | ShaderWrite, _tracker.Barriers.DestinationAccess);
    }

    [TestMethod]
    public void WritesOfDrawsInAPass_AreNotOrdered_ButTheNextPassIs()
    {
        _tracker.UseBuffer(0, null, DrawWrite);
        Record();
        _tracker.BeginPass();
        _tracker.UseBuffer(0, null, DrawWrite);
        Assert.IsTrue(_tracker.IsInPass);
        Assert.IsTrue(_tracker.Barriers.IsEmpty);
        _tracker.EndPass();

        _tracker.UseBuffer(0, null, DrawWrite);
        Assert.AreEqual(Fragment, _tracker.Barriers.SourceStages);
    }

    [TestMethod]
    public void TwoWritesOfOneDraw_BothWaitForTheEarlierWrite()
    {
        _tracker.UseBuffer(1, null, ResourceAccess.CopyDestination);
        Record();

        // Two sets with the same buffer, for different stages
        _tracker.UseBuffer(1, null, DrawWrite);
        _tracker.UseBuffer(1, null, VertexWrite);
        Assert.AreEqual(Transfer, _tracker.Barriers.SourceStages & Transfer);
        Assert.AreEqual(Fragment | Vertex, _tracker.Barriers.DestinationStages);
        Record();
        _tracker.BeginPass();

        // The next draws of the pass with the same stages need nothing
        _tracker.UseBuffer(1, null, DrawWrite);
        _tracker.UseBuffer(1, null, VertexWrite);
        Assert.IsTrue(_tracker.IsInPass);
        _tracker.EndPass();

        // What follows waits for both
        _tracker.UseBuffer(1, null, ResourceAccess.CopySource);
        Assert.AreEqual(Fragment | Vertex, _tracker.Barriers.SourceStages);
    }

    [TestMethod]
    public void TwoWritesOfOneDraw_SeeTheEarlierWrite_ThroughAllTheirAccesses()
    {
        _tracker.UseBuffer(1, null, ResourceAccess.CopyDestination);
        Record();

        // The second set also has a uniform range of the buffer, for the same stage
        _tracker.UseBuffer(1, null, DrawWrite);
        _tracker.UseBuffer(1, null, new ResourceAccess(Fragment, ShaderRead | ShaderWrite | VK_ACCESS_2_UNIFORM_READ_BIT, PassUse: PassUse.StorageWrite));
        Assert.AreEqual(Fragment, _tracker.Barriers.DestinationStages);
        Assert.AreNotEqual(default, _tracker.Barriers.DestinationAccess & (VK_ACCESS_2_UNIFORM_READ_BIT | VK_ACCESS_2_MEMORY_READ_BIT));
    }

    [TestMethod]
    public void IdOfADestroyedResource_IsNotTakenForTheNewOne()
    {
        var first = new TestResource();
        var second = new TestResource();
        _tracker.UseBuffer(1, first, ResourceAccess.CopyDestination);
        Assert.Throws<ObjectDisposedException>(() => _tracker.UseBuffer(1, second, ResourceAccess.CopyDestination));
        _tracker.UseBuffer(1, first, ResourceAccess.CopyDestination);
        _tracker.Reset();
        _tracker.UseBuffer(1, second, ResourceAccess.CopyDestination);
        _tracker.Reset();
    }

    private sealed class TestResource : GraphicsObject
    {
        internal override void Destroy()
        {
        }
    }

    [TestMethod]
    public void WriteOfAPassInANewStage_WaitsForWhatWasBeforeThePass()
    {
        _tracker.UseBuffer(1, null, ResourceAccess.CopyDestination);
        Record();
        _tracker.UseBuffer(1, null, DrawWrite);
        Record();
        _tracker.BeginPass();

        // The barrier before the pass was only for the fragments
        _tracker.UseBuffer(1, null, VertexWrite);
        Assert.IsFalse(_tracker.IsInPass);
        Assert.AreEqual(Fragment, _tracker.Barriers.SourceStages);
        Assert.AreEqual(Vertex, _tracker.Barriers.DestinationStages);
    }

    [TestMethod]
    public void ReadAndWriteOfOneDraw_AreBothFollowed()
    {
        _tracker.UseBuffer(1, null, DrawRead);
        _tracker.UseBuffer(1, null, VertexWrite);
        Record();
        _tracker.BeginPass();
        _tracker.EndPass();

        _tracker.UseBuffer(1, null, ResourceAccess.CopyDestination);
        Assert.AreEqual(Fragment | Vertex, _tracker.Barriers.SourceStages);
    }

    [TestMethod]
    public void ReadOfAWriteOfTheSamePass_EndsThePass()
    {
        _tracker.UseBuffer(0, null, DrawWrite);
        Record();
        _tracker.BeginPass();
        var pass = _tracker.Pass;
        _tracker.UseBuffer(0, null, DrawRead);
        Assert.IsFalse(_tracker.IsInPass);
        Assert.AreEqual(pass + 1, _tracker.Pass);
        Assert.IsFalse(_tracker.Barriers.IsEmpty);
    }

    [TestMethod]
    public void SampleOfATargetOfThePass_Throws()
    {
        var image = CreateImage();
        _tracker.UseImage(image, null, OneSubresource, ResourceAccess.ColorAttachment);
        Record();
        _tracker.BeginPass();
        Assert.Throws<GraphicsException>(() => _tracker.UseImage(image, null, OneSubresource, Sample));
    }

    [TestMethod]
    public void Image_LeavesAndComesBackToItsRestingLayout()
    {
        _tracker.UseImage(CreateImage(), null, OneSubresource, ResourceAccess.ColorAttachment);
        var barrier = _tracker.Barriers.Images[0];
        Assert.AreEqual(1, _tracker.Barriers.Images.Length);
        Assert.AreEqual(VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, barrier.oldLayout);
        Assert.AreEqual(VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, barrier.newLayout);
        Assert.AreEqual(AllCommands, barrier.srcStageMask);
        Record();

        _tracker.Finish();
        barrier = _tracker.Barriers.Images[0];
        Assert.AreEqual(VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, barrier.oldLayout);
        Assert.AreEqual(VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, barrier.newLayout);
        Assert.AreEqual(VK_PIPELINE_STAGE_2_COLOR_ATTACHMENT_OUTPUT_BIT, barrier.srcStageMask);
        Assert.AreEqual(AllCommands, barrier.dstStageMask);
    }

    [TestMethod]
    public void NewImage_StartsUndefined_AndGetsItsRestingLayout()
    {
        _tracker.AddNewImage(CreateImage(mipLevels: 3, layers: 2), null);
        _tracker.Finish();
        var barrier = _tracker.Barriers.Images[0];
        Assert.AreEqual(1, _tracker.Barriers.Images.Length);
        Assert.AreEqual(VK_IMAGE_LAYOUT_UNDEFINED, barrier.oldLayout);
        Assert.AreEqual(VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, barrier.newLayout);
        Assert.AreEqual(3u, barrier.subresourceRange.levelCount);
        Assert.AreEqual(2u, barrier.subresourceRange.layerCount);
    }

    [TestMethod]
    public void Subresources_AreTrackedAlone_AndNeighborsShareABarrier()
    {
        var image = CreateImage(mipLevels: 2, layers: 4);
        _tracker.UseImage(image, null, new SubresourceRange(1, 1, 1, 2), ResourceAccess.CopyDestination);
        Assert.AreEqual(1, _tracker.Barriers.Images.Length);
        var range = _tracker.Barriers.Images[0].subresourceRange;
        Assert.AreEqual((1u, 1u, 1u, 2u), (range.baseMipLevel, range.levelCount, range.baseArrayLayer, range.layerCount));
        Record();

        // The other subresources did not move
        _tracker.UseImage(image, null, new SubresourceRange(0, 1, 0, 4), Sample);
        Assert.IsTrue(_tracker.Barriers.IsEmpty);

        _tracker.UseImage(image, null, new SubresourceRange(0, 2, 0, 4), Sample);
        Assert.AreEqual(1, _tracker.Barriers.Images.Length);
        Record();

        _tracker.Finish();
        Assert.AreEqual(0, _tracker.Barriers.Images.Length, "Everything is already in the resting layout");
    }

    [TestMethod]
    public void PreparePass_MakesAllTheEarlierWritesVisibleToTheDraws()
    {
        var rendered = CreateImage(10);
        var image = CreateImage(11, mipLevels: 2);
        for (var i = 0; i < 5; i++) _tracker.UseBuffer(i, null, ResourceAccess.CopyDestination);
        _tracker.UseImage(rendered, null, OneSubresource, ResourceAccess.ColorAttachment);
        _tracker.UseImage(image, null, OneSubresource, ResourceAccess.CopyDestination);
        Record();
        _tracker.BeginPass();
        _tracker.EndPass();

        _tracker.UseBuffer(0, null, DrawRead);
        _tracker.PreparePass();
        Assert.AreEqual(Transfer, _tracker.Barriers.SourceStages);
        Assert.AreEqual(2, _tracker.Barriers.Images.Length);
        Record();
        _tracker.BeginPass();

        for (var i = 0; i < 5; i++) _tracker.UseBuffer(i, null, DrawRead);
        _tracker.UseBuffer(1, null, ResourceAccess.VertexInput);
        _tracker.UseImage(rendered, null, OneSubresource, Sample);
        _tracker.UseImage(image, null, new SubresourceRange(0, 2, 0, 1), Sample);
        Assert.IsTrue(_tracker.IsInPass);
        Assert.IsTrue(_tracker.Barriers.IsEmpty);
        _tracker.EndPass();

        // Nothing is left to do for the next pass, nor at the end
        _tracker.PreparePass();
        Assert.IsTrue(_tracker.Barriers.IsEmpty);
        _tracker.Finish();
        Assert.AreEqual(0, _tracker.Barriers.Images.Length);
    }

    [TestMethod]
    public void PreparePass_LeavesWhatThePassItselfWrites()
    {
        var target = CreateImage();
        _tracker.UseImage(target, null, OneSubresource, ResourceAccess.ColorAttachment);
        _tracker.UseBuffer(0, null, DrawWrite);
        _tracker.PreparePass();
        Assert.AreEqual(1, _tracker.Barriers.Images.Length);
        Assert.AreEqual(VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, _tracker.Barriers.Images[0].newLayout);
        Record();
        _tracker.BeginPass();
        _tracker.UseBuffer(0, null, DrawWrite);
        Assert.IsTrue(_tracker.IsInPass);
        _tracker.EndPass();

        // The next pass can read it
        _tracker.UseBuffer(2, null, DrawRead);
        _tracker.PreparePass();
        Assert.AreEqual(Fragment, _tracker.Barriers.SourceStages);
        Assert.AreEqual(ShaderWrite, _tracker.Barriers.SourceAccess);
    }

    [TestMethod]
    public void PreparePass_IgnoresTargetsThatNoShaderReads()
    {
        var target = new TrackedImage(1, default, VK_IMAGE_ASPECT_COLOR_BIT, 1, 1, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL);
        _tracker.UseImage(target, null, OneSubresource, ResourceAccess.ColorAttachment);
        Record();
        _tracker.BeginPass();
        _tracker.EndPass();
        _tracker.PreparePass();
        Assert.IsTrue(_tracker.Barriers.IsEmpty);
    }

    [TestMethod]
    public void TwoUsesOfAnImageByOneCommand_ShareItsTransition()
    {
        // The barriers recorded together are not ordered between them: the second use cannot follow the first one
        var image = CreateImage();
        _tracker.UseImage(image, null, OneSubresource, ResourceAccess.CopyDestination);
        Record();
        _tracker.UseImage(image, null, OneSubresource, Sample);
        _tracker.UseImage(image, null, OneSubresource, Sample with { Stages = VK_PIPELINE_STAGE_2_VERTEX_SHADER_BIT });
        Assert.IsFalse(_tracker.Barriers.HasMemoryBarrier);
        Assert.AreEqual(1, _tracker.Barriers.Images.Length);
        Assert.AreEqual(Transfer, _tracker.Barriers.Images[0].srcStageMask);
        Assert.AreEqual(Fragment | VK_PIPELINE_STAGE_2_VERTEX_SHADER_BIT, _tracker.Barriers.Images[0].dstStageMask);
        Record();

        // A read and a write of a storage image
        var storage = new TrackedImage(2, default, VK_IMAGE_ASPECT_COLOR_BIT, 1, 1, VK_IMAGE_LAYOUT_GENERAL);
        _tracker.UseImage(storage, null, OneSubresource, ResourceAccess.CopyDestination);
        Record();
        _tracker.UseImage(storage, null, OneSubresource, ComputeRead with { Layout = VK_IMAGE_LAYOUT_GENERAL });
        _tracker.UseImage(storage, null, OneSubresource, ComputeWrite with { Layout = VK_IMAGE_LAYOUT_GENERAL });
        Assert.IsFalse(_tracker.Barriers.HasMemoryBarrier);
        Assert.AreEqual(1, _tracker.Barriers.Images.Length);
        Assert.AreEqual(ShaderWrite, _tracker.Barriers.Images[0].dstAccessMask & ShaderWrite);
        Record();

        // The write is not forgotten
        _tracker.UseImage(storage, null, OneSubresource, ComputeRead with { Layout = VK_IMAGE_LAYOUT_GENERAL });
        Assert.AreEqual(Compute, _tracker.Barriers.SourceStages);
        Assert.AreEqual(ShaderWrite, _tracker.Barriers.SourceAccess);
    }

    [TestMethod]
    public void WrittenBuffer_IsVisibleToTheNextRecordings_AndToTheHostWhenItReadsIt()
    {
        _tracker.UseBuffer(0, null, ResourceAccess.CopyDestination);
        Record();
        _tracker.Finish();
        Assert.AreEqual(AllCommands, _tracker.Barriers.DestinationStages);

        _tracker.Reset();
        _tracker.UseBuffer(0, null, ResourceAccess.CopyDestination);
        _tracker.SetReadByHost(0, null);
        Record();
        _tracker.Finish();
        Assert.AreEqual(VK_PIPELINE_STAGE_2_HOST_BIT, _tracker.Barriers.DestinationStages & VK_PIPELINE_STAGE_2_HOST_BIT);
        Assert.AreEqual(VK_ACCESS_2_HOST_READ_BIT, _tracker.Barriers.DestinationAccess & VK_ACCESS_2_HOST_READ_BIT);
    }

    [TestMethod]
    public void Reset_ForgetsEverything()
    {
        _tracker.UseBuffer(0, null, ResourceAccess.CopyDestination);
        Record();
        _tracker.Reset();
        Assert.AreEqual(0, _tracker.ResourceCount);

        _tracker.UseBuffer(0, null, ComputeRead);
        Assert.IsTrue(_tracker.Barriers.IsEmpty);
        _tracker.UseBuffer(0, null, ComputeWrite);
        Assert.AreEqual(AllCommands, _tracker.Barriers.SourceStages, "Each recording waits for the earlier ones");
    }

    [TestMethod]
    public void ObjectIds_AreReusedLowestFirst()
    {
        var ids = new ObjectIdAllocator();
        for (var i = 0; i < 4; i++) Assert.AreEqual(i, ids.Allocate());
        ids.Free(2);
        ids.Free(0);
        Assert.AreEqual(0, ids.Allocate());
        Assert.AreEqual(2, ids.Allocate());
        Assert.AreEqual(4, ids.Allocate());
    }

    [TestMethod]
    public void WriteOfTheSamePass_HidesTheEarlierRead()
    {
        // A draw that reads and writes the buffer, declared twice because it had to end the pass
        _tracker.UseBuffer(1, null, DrawRead);
        _tracker.UseBuffer(1, null, DrawWrite);
        _tracker.UseBuffer(1, null, DrawRead);
        var version = _tracker.Version;
        _tracker.UseBuffer(1, null, DrawWrite);
        Assert.AreNotEqual(version, _tracker.Version, "What was checked before must be checked again");
        Record();
        _tracker.BeginPass();

        _tracker.UseBuffer(1, null, DrawRead);
        Assert.IsFalse(_tracker.IsInPass);
        Assert.AreEqual(Fragment, _tracker.Barriers.SourceStages);
    }

    [TestMethod]
    [DataRow(0u, 1u, 0u, 1u, 1u, 1u, 0u, 1u, true, DisplayName = "Mip levels that follow each other")]
    [DataRow(0u, 1u, 0u, 2u, 0u, 1u, 2u, 4u, true, DisplayName = "Layers that follow each other")]
    [DataRow(0u, 3u, 0u, 1u, 2u, 2u, 0u, 1u, true, DisplayName = "Mip levels with a common one")]
    [DataRow(0u, 4u, 0u, 4u, 1u, 2u, 1u, 2u, true, DisplayName = "One inside of the other")]
    [DataRow(0u, 1u, 0u, 1u, 1u, 1u, 1u, 1u, false, DisplayName = "Diagonal")]
    [DataRow(0u, 1u, 0u, 1u, 2u, 1u, 0u, 1u, false, DisplayName = "Mip levels with a hole")]
    [DataRow(0u, 1u, 0u, 1u, 0u, 1u, 5u, 1u, false, DisplayName = "Layers with a hole")]
    [DataRow(0u, 2u, 0u, 1u, 0u, 1u, 0u, 2u, false, DisplayName = "Corner")]
    public void Ranges_AreMergedWhenNothingIsAdded(uint mipLevel, uint mipLevels, uint layer, uint layers, uint otherMipLevel, uint otherMipLevels, uint otherLayer, uint otherLayers, bool isMerged)
    {
        var range = new SubresourceRange(mipLevel, mipLevels, layer, layers);
        var other = new SubresourceRange(otherMipLevel, otherMipLevels, otherLayer, otherLayers);
        Assert.AreEqual(isMerged, range.TryUnion(other, out var union));
        Assert.AreEqual(isMerged, other.TryUnion(range, out var sameUnion));
        Assert.AreEqual(union, sameUnion);
    }
}
