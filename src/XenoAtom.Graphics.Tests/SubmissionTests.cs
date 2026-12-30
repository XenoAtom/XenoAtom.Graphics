// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Utilities;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Tests the life of the recordings, their submission and what they see of each other.
/// </summary>
[TestClass]
public class SubmissionTests : GraphicsDeviceTestBase
{
    private const int ValueCount = 64;

    private DeviceBuffer CreateStorage(uint value = 0)
    {
        var buffer = GD.CreateBuffer(new BufferDescription(ValueCount * sizeof(uint), BufferUsage.StructuredBufferReadWrite));
        GD.UpdateBuffer(buffer, 0, Enumerable.Repeat(value, ValueCount).ToArray());
        return buffer;
    }

    // Each dispatch does: value = value * 2 + 1
    private (Pipeline Pipeline, ResourceSet Set) CreateIncrement(DeviceBuffer buffer)
    {
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Data", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute)));
        var pipeline = GD.CreateComputePipeline(new ComputePipelineDescription(TestShaders.LoadCompute(GD, "Increment"), layout));
        return (pipeline, GD.CreateResourceSet(new ResourceSetDescription(layout, buffer)));
    }

    private uint[] Read(DeviceBuffer buffer)
    {
        var readback = GetReadback(buffer);
        var view = GD.Map<uint>(readback, MapMode.Read);
        var values = new uint[view.Count];
        for (var i = 0; i < values.Length; i++) values[i] = view[i];
        GD.Unmap(readback);
        return values;
    }

    private void AssertAll(uint expected, DeviceBuffer buffer) => CollectionAssert.AreEqual(Enumerable.Repeat(expected, ValueCount).ToArray(), Read(buffer));

    private void RecordIncrements(CommandBuffer cb, (Pipeline Pipeline, ResourceSet Set) increment, int count, CommandBufferBeginFlags flags = CommandBufferBeginFlags.None)
    {
        cb.Begin(flags);
        cb.SetPipeline(increment.Pipeline);
        cb.SetComputeResourceSet(0, increment.Set);
        for (var i = 0; i < count; i++) cb.Dispatch(ValueCount, 1, 1);
        cb.End();
    }

    [TestMethod]
    public void State_FollowsTheRecording()
    {
        using var cb = GD.CreateCommandBuffer();
        Assert.AreEqual(CommandBufferState.Ready, cb.State);
        Assert.Throws<GraphicsException>(() => cb.End());
        Assert.Throws<GraphicsException>(() => GD.Submit(cb));

        cb.Begin();
        Assert.AreEqual(CommandBufferState.Recording, cb.State);
        Assert.AreNotEqual(0, cb.Handle);
        Assert.Throws<GraphicsException>(() => cb.Begin());
        Assert.Throws<GraphicsException>(() => GD.Submit(cb));

        cb.End();
        Assert.AreEqual(CommandBufferState.Recorded, cb.State);
        GD.Submit(cb);
        Assert.AreEqual(CommandBufferState.Recorded, cb.State);

        cb.Reset();
        Assert.AreEqual(CommandBufferState.Ready, cb.State);
        Assert.AreEqual(0, cb.Handle);
    }

    [TestMethod]
    public void Dispose_CommandBuffer_WhileRecordingOrPending()
    {
        var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.Dispose();
        Assert.IsTrue(cb.IsDisposed);
        cb.Dispose();
        Assert.Throws<ObjectDisposedException>(() => cb.Begin());
        Assert.Throws<ObjectDisposedException>(() => GD.Submit(cb));

        var pending = GD.CreateCommandBuffer();
        var buffer = CreateStorage();
        RecordIncrements(pending, CreateIncrement(buffer), 1);
        GD.Submit(pending);
        pending.Dispose();
        AssertAll(1, buffer);
    }

    [TestMethod]
    public void Recordings_AreReused()
    {
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        var first = cb.Handle;
        cb.End();
        GD.Submit(cb).Wait();
        cb.Begin();
        Assert.AreEqual(first, cb.Handle);
        cb.End();

        // The recording is still pending or recorded: another one is needed
        using var other = GD.CreateCommandBuffer();
        other.Begin();
        Assert.AreNotEqual(first, other.Handle);
        other.End();
    }

    [TestMethod]
    public void Resources_DisposedAfterRecording_LiveUntilCompletion()
    {
        var buffer = CreateStorage(3);
        var destination = GD.CreateBuffer(new BufferDescription(buffer.SizeInBytes, BufferUsage.Staging));
        var increment = CreateIncrement(buffer);
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetPipeline(increment.Pipeline);
        cb.SetComputeResourceSet(0, increment.Set);
        cb.Dispatch(ValueCount, 1, 1);
        cb.CopyBuffer(buffer, 0, destination, 0, buffer.SizeInBytes);
        cb.End();

        increment.Set.Dispose();
        increment.Pipeline.Dispose();
        buffer.Dispose();
        Assert.IsTrue(buffer.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => GD.UpdateBuffer(buffer, 0, 1u));

        GD.Submit(cb).Wait();
        AssertAll(7, destination);
    }

    [TestMethod]
    public void Dispatches_SeeTheWritesOfThePreviousOnes()
    {
        var buffer = CreateStorage();
        using var cb = GD.CreateCommandBuffer();
        RecordIncrements(cb, CreateIncrement(buffer), 20);
        GD.Submit(cb);
        AssertAll((1u << 20) - 1, buffer);
    }

    [TestMethod]
    public void Submit_AgainAfterCompletion()
    {
        var buffer = CreateStorage();
        using var cb = GD.CreateCommandBuffer();
        RecordIncrements(cb, CreateIncrement(buffer), 1);
        for (var i = 0; i < 5; i++) GD.Submit(cb).Wait();
        AssertAll(31, buffer);
    }

    [TestMethod]
    public void Submit_SimultaneousRecording_SeveralTimes()
    {
        var buffer = CreateStorage();
        using var cb = GD.CreateCommandBuffer();
        RecordIncrements(cb, CreateIncrement(buffer), 1, CommandBufferBeginFlags.Simultaneous);
        for (var i = 0; i < 8; i++) GD.Submit(cb);
        GD.Submit(cb, cb);
        AssertAll(1023, buffer);
    }

    [TestMethod]
    public void Submit_TwiceInTheSameCall_NeedsSimultaneous()
    {
        var buffer = CreateStorage();
        using var cb = GD.CreateCommandBuffer();
        RecordIncrements(cb, CreateIncrement(buffer), 1);
        Assert.Throws<GraphicsException>(() => GD.Submit(cb, cb));

        // The refused submission did nothing, and the recording is still usable
        GD.Submit(cb);
        AssertAll(1, buffer);
    }

    [TestMethod]
    public void Submit_OneTimeRecording_Once()
    {
        using var cb = GD.CreateCommandBuffer();
        cb.Begin(CommandBufferBeginFlags.OneTime);
        cb.End();
        GD.Submit(cb).Wait();
        Assert.Throws<GraphicsException>(() => GD.Submit(cb));
        cb.Begin(CommandBufferBeginFlags.OneTime);
        cb.End();
        GD.Submit(cb);
    }

    [TestMethod]
    public void Submit_InAnotherOrderThanTheRecordings()
    {
        // The recordings know nothing of the order: each one leaves the resources as the others expect them
        var source = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget | TextureUsage.Sampled));
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, source));
        var destination = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Staging));

        using var copy = GD.CreateCommandBuffer();
        copy.Begin();
        copy.CopyTexture(source, destination);
        copy.End();

        using var clear = GD.CreateCommandBuffer();
        clear.Begin();
        clear.SetFramebuffer(framebuffer);
        clear.ClearColorTarget(0, RgbaFloat.Red);
        clear.End();

        GD.Submit(clear, copy).Wait();
        var view = GD.Map<RgbaByte>(destination, MapMode.Read);
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++) Assert.AreEqual(RgbaByte.Red, view[x, y]);
        }
        GD.Unmap(destination);
    }

    [TestMethod]
    public void Updates_AreOrderedWithTheSubmissions()
    {
        var buffer = CreateStorage(1);
        var increment = CreateIncrement(buffer);
        using var cb = GD.CreateCommandBuffer();
        RecordIncrements(cb, increment, 1);
        GD.Submit(cb);
        GD.UpdateBuffer(buffer, 0, new uint[] { 10 });
        GD.UpdateBuffer(buffer, 4, new uint[] { 20 });
        cb.Reset();
        RecordIncrements(cb, increment, 1);
        GD.Submit(cb);
        var values = Read(buffer);
        Assert.AreEqual(21u, values[0]);
        Assert.AreEqual(41u, values[1]);
        Assert.AreEqual(7u, values[2]);
    }

    [TestMethod]
    public void Token_SaysWhenTheWorkIsCompleted()
    {
        Assert.IsTrue(default(SubmissionToken).IsCompleted);
        default(SubmissionToken).Wait();

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.End();
        var first = GD.Submit(cb);
        cb.Begin();
        cb.End();
        var second = GD.Submit(cb);
        Assert.IsTrue(second.Value > first.Value);
        Assert.IsTrue(second.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsTrue(first.IsCompleted);
        Assert.IsTrue(second.IsCompleted);
        Assert.AreEqual(second, GD.Flush(), "There is nothing more to submit");
    }

    [TestMethod]
    public void RecordAndSubmit_FromSeveralThreads()
    {
        var buffers = Enumerable.Range(0, 8).Select(_ => CreateStorage()).ToArray();
        var increments = buffers.Select(CreateIncrement).ToArray();
        Parallel.For(0, buffers.Length, i =>
        {
            using var cb = GD.CreateCommandBuffer();
            for (var frame = 0; frame < 10; frame++)
            {
                RecordIncrements(cb, increments[i], 1);
                var token = GD.Submit(cb);
                if (frame % 3 == 0) token.Wait();
            }
        });
        foreach (var buffer in buffers) AssertAll(1023, buffer);
    }

    [TestMethod]
    public void RecordAndSubmit_DoNotAllocate()
    {
        var buffer = CreateStorage();
        var increment = CreateIncrement(buffer);
        var target = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, target));
        using var cb = GD.CreateCommandBuffer();

        void Frame()
        {
            cb.Begin();
            cb.UpdateBuffer(buffer, 0, 5u);
            cb.SetPipeline(increment.Pipeline);
            cb.SetComputeResourceSet(0, increment.Set);
            cb.Dispatch(ValueCount, 1, 1);
            cb.SetFramebuffer(framebuffer);
            cb.ClearColorTarget(0, RgbaFloat.Black);
            cb.End();
            GD.UpdateBuffer(buffer, 4, 6u);
            GD.Submit(cb).Wait();
        }

        for (var i = 0; i < 100; i++) Frame();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++) Frame();
        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [TestMethod]
    public void ManyDynamicOffsets_AreAllUsed()
    {
        const int SourceCount = 6;
        var alignment = Math.Max(GD.StructuredBufferMinOffsetAlignment, sizeof(uint));
        var source = GD.CreateBuffer(new BufferDescription(alignment * (SourceCount + 1), BufferUsage.StructuredBufferReadOnly));
        for (var i = 0u; i <= SourceCount; i++) GD.UpdateBuffer(source, i * alignment, 100 + i);
        var destination = CreateStorage();

        var elements = Enumerable.Range(0, SourceCount)
            .Select(i => new ResourceLayoutElementDescription($"Source{i}", ResourceKind.StructuredBufferReadOnly, ShaderStages.Compute, ResourceLayoutElementOptions.DynamicBinding))
            .Append(new ResourceLayoutElementDescription("Destination", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute))
            .ToArray();
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(elements));
        var resources = Enumerable.Range(0, SourceCount).Select(_ => (BindableResource)new DeviceBufferRange(source, 0, sizeof(uint))).Append(destination).ToArray();
        var set = GD.CreateResourceSet(new ResourceSetDescription(layout, resources));
        var pipeline = GD.CreateComputePipeline(new ComputePipelineDescription(TestShaders.LoadCompute(GD, "ManyDynamicOffsets"), layout));

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetPipeline(pipeline);
        cb.SetComputeResourceSet(0, set, Enumerable.Range(0, SourceCount).Select(i => (uint)(SourceCount - i) * alignment).ToArray());
        cb.Dispatch(1, 1, 1);
        cb.End();
        GD.Submit(cb);

        CollectionAssert.AreEqual(new uint[] { 106, 105, 104, 103, 102, 101 }, Read(destination)[..SourceCount]);
    }

    private (Pipeline Pipeline, ResourceLayout Layout) CreateFillPipeline(ResourceLayoutElementOptions options = ResourceLayoutElementOptions.None)
    {
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("CopySrc", ResourceKind.StructuredBufferReadOnly, ShaderStages.Compute, options),
            new ResourceLayoutElementDescription("CopyDst", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute, options)));
        return (GD.CreateComputePipeline(new ComputePipelineDescription(TestShaders.LoadCompute(GD, "FillBuffer"), layout)), layout);
    }

    [TestMethod]
    [DataRow(ResourceLayoutElementOptions.None)]
    [DataRow(ResourceLayoutElementOptions.DynamicBinding)]
    public void TransientResources_AreReadByDispatches(ResourceLayoutElementOptions options)
    {
        var (pipeline, _) = CreateFillPipeline(options);
        var destinations = Enumerable.Range(0, 600).Select(_ => CreateStorage()).ToArray();
        using var cb = GD.CreateCommandBuffer();

        // More sets than a descriptor pool has, and a second frame that reuses the pools
        for (var frame = 0u; frame < 2; frame++)
        {
            cb.Begin();
            cb.SetPipeline(pipeline);
            for (var i = 0u; i < destinations.Length; i++)
            {
                var source = cb.AllocateTransient(ValueCount * sizeof(uint), out var data);
                System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(data).Fill(frame * 1000 + i);
                cb.SetComputeResources(0, source, destinations[i]);
                cb.Dispatch(ValueCount, 1, 1);
            }
            cb.End();
            GD.Submit(cb).Wait();
            AssertAll(frame * 1000, destinations[0]);
            AssertAll(frame * 1000 + 599, destinations[599]);
        }
    }

    [TestMethod]
    public void TransientResources_AreTracked()
    {
        // The second dispatch reads what the first one writes, and the texture is released before the submission
        var (pipeline, _) = CreateFillPipeline();
        var middle = CreateStorage();
        var destination = CreateStorage();
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetPipeline(pipeline);
        cb.SetComputeResources(0, cb.WriteTransient<uint>(Enumerable.Repeat(42u, ValueCount).ToArray()), middle);
        cb.Dispatch(ValueCount, 1, 1);
        cb.SetComputeResources(0, middle, destination);
        middle.Dispose();
        cb.Dispatch(ValueCount, 1, 1);
        cb.End();
        GD.Submit(cb);
        AssertAll(42, destination);
    }

    [TestMethod]
    public void TransientRange_CannotLeaveItsRecording()
    {
        var (pipeline, layout) = CreateFillPipeline();
        var destination = CreateStorage();
        using var cb = GD.CreateCommandBuffer();
        using var other = GD.CreateCommandBuffer();
        cb.Begin();
        other.Begin();
        var range = cb.WriteTransient(1u);
        Assert.AreEqual(4u, range.SizeInBytes);
        cb.SetVertexBuffer(0, range);
        cb.SetIndexBuffer(range, IndexFormat.UInt16);
        Assert.Throws<GraphicsException>(() => other.SetVertexBuffer(0, range));
        Assert.Throws<GraphicsException>(() => other.SetIndexBuffer(range, IndexFormat.UInt16));
        other.SetPipeline(pipeline);
        Assert.Throws<GraphicsException>(() => other.SetComputeResources(0, range, destination));
        Assert.Throws<GraphicsException>(() => GD.CreateResourceSet(new ResourceSetDescription(layout, range, destination)));
        Assert.Throws<GraphicsException>(() => cb.SetVertexBuffer(0, default(TransientBufferRange)));
        Assert.Throws<ArgumentOutOfRangeException>(() => cb.AllocateTransient(0, out _));
        other.End();
        cb.End();

        // The same memory may be used again, but not with the old range
        cb.Begin();
        Assert.Throws<GraphicsException>(() => cb.SetVertexBuffer(0, range));
        cb.End();
        Assert.Throws<GraphicsException>(() => cb.WriteTransient(1u));
    }

    [TestMethod]
    public void TransientVertices_AndBindings_AreDrawn()
    {
        var image = GD.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
        GD.UpdateTexture(image, new[] { RgbaByte.Green }, 0, 0, 0, 1, 1, 1, 0, 0);
        var target = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, target));
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Tex", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("Smp", ResourceKind.Sampler, ShaderStages.Fragment)));
        var pipeline = GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone, PrimitiveTopology.TriangleList,
            new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "FullScreenTriSampleTexture2D")), layout, framebuffer.OutputDescription));

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetFramebuffer(framebuffer);
        cb.ClearColorTarget(0, RgbaFloat.Black);
        cb.SetPipeline(pipeline);
        cb.SetGraphicsResources(0, image, GD.PointSampler);
        cb.SetIndexBuffer(cb.WriteTransient<ushort>([0, 1, 2]), IndexFormat.UInt16);
        image.Dispose();
        cb.DrawIndexed(3);
        cb.End();
        GD.Submit(cb);

        var readback = GetReadback(target);
        Assert.AreEqual(RgbaByte.Green, GD.Map<RgbaByte>(readback, MapMode.Read)[2, 2]);
        GD.Unmap(readback);
    }

    [TestMethod]
    public void TransientData_DoesNotAllocate()
    {
        var (pipeline, _) = CreateFillPipeline();
        var destination = CreateStorage();
        using var cb = GD.CreateCommandBuffer();

        void Frame()
        {
            cb.Begin();
            cb.SetPipeline(pipeline);
            for (var i = 0; i < 10; i++)
            {
                var source = cb.AllocateTransient(ValueCount * sizeof(uint), out var data);
                data.Clear();
                cb.SetComputeResources(0, source, destination);
                cb.Dispatch(ValueCount, 1, 1);
            }
            cb.End();
            GD.Submit(cb).Wait();
        }

        for (var i = 0; i < 100; i++) Frame();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++) Frame();
        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bindings_InOtherSlots_DoNotAllocate(bool areTransient)
    {
        var bindings = new Bindings(GD, areTransient);

        // The recording of the device gets its size with another command buffer, and all the methods run once
        using (var other = GD.CreateCommandBuffer())
        {
            for (var i = 0; i < 100; i++) Frame(other, i);
        }

        // The first recording binds the large set in one slot only
        for (var first = 0; first < bindings.Pipelines.Length; first++)
        {
            using var cb = GD.CreateCommandBuffer();
            cb.Begin();
            bindings.Bind(cb, bindings.Pipelines[first], bindings.Pipelines[first].LargeSlot);
            foreach (var pipeline in bindings.Pipelines) cb.SetPipeline(pipeline.Pipeline);
            cb.End();
            GD.Submit(cb).Wait();

            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 2 * bindings.Pipelines.Length; i++) Frame(cb, i);
            Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before, $"After the pipeline {first}");
        }

        // Each frame begins with another pipeline, and every second one binds the slots in the reverse order
        void Frame(CommandBuffer cb, int index)
        {
            cb.Begin();
            for (var i = 0; i < bindings.Pipelines.Length; i++)
            {
                var pipeline = bindings.Pipelines[(index + i) % bindings.Pipelines.Length];
                for (var slot = 0; slot < pipeline.SlotCount; slot++) bindings.Bind(cb, pipeline, index % 2 == 0 ? slot : pipeline.SlotCount - 1 - slot);
                if (!pipeline.IsGraphics) cb.Dispatch(1, 1, 1);
            }
            cb.End();
            GD.Submit(cb).Wait();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Binding_WithMoreResources_KeepsTheOtherSlots(bool areTransient)
    {
        var bindings = new Bindings(GD, areTransient);
        var pipeline = bindings.Pipelines.First(p => p is { IsGraphics: false, LargeSlot: 1 });
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.UpdateBuffer(bindings.Source, bindings.SourceOffset, 42u);
        bindings.Bind(cb, pipeline, 0);
        bindings.Bind(cb, pipeline, 1);
        cb.Dispatch(1, 1, 1);
        cb.End();
        GD.Submit(cb);
        Assert.AreEqual(42u, Read(bindings.Destination)[0]);
    }

    /// <summary>
    /// A set of 10 resources and one of 3, for pipelines that expect the large one in one of their slots and the small one in the others. A dispatch copies a value of
    /// <see cref="Source"/> to <see cref="Destination"/> with the set of the slot 0.
    /// </summary>
    private sealed class Bindings
    {
        private readonly bool _areTransient;
        private readonly Set _large;
        private readonly Set _small;

        public Bindings(GraphicsDevice device, bool areTransient)
        {
            _areTransient = areTransient;
            SourceOffset = Math.Max(device.StructuredBufferMinOffsetAlignment, sizeof(uint));
            Source = device.CreateBuffer(new BufferDescription(2 * SourceOffset, BufferUsage.StructuredBufferReadOnly));
            Destination = device.CreateBuffer(new BufferDescription(sizeof(uint), BufferUsage.StructuredBufferReadWrite));
            _large = new Set(this, device, 10, 3);
            _small = new Set(this, device, 3, 1);

            var target = device.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
            var output = device.CreateFramebuffer(new FramebufferDescription(null, target)).OutputDescription;
            var compute = TestShaders.LoadCompute(device, "FillBuffer");
            var graphics = TestShaders.LoadVertexFragment(device, "FullScreenUInt", "FullScreenColor");

            // A command buffer has room for 4 slots at first
            (bool IsGraphics, int SlotCount, int LargeSlot)[] kinds = [(false, 2, 0), (false, 2, 1), (true, 2, 0), (true, 2, 1), (false, 5, 4), (true, 5, 2)];
            Pipelines = kinds.Select(kind =>
            {
                var layouts = Enumerable.Range(0, kind.SlotCount).Select(slot => (slot == kind.LargeSlot ? _large : _small).Layout).ToArray();
                var pipeline = kind.IsGraphics
                    ? device.CreateGraphicsPipeline(new GraphicsPipelineDescription(
                        BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone, PrimitiveTopology.TriangleList,
                        new ShaderSetDescription([], graphics), layouts, output) { PushConstantRanges = [new PushConstantRangeDescription(ShaderStages.Fragment, 0, 16)] })
                    : device.CreateComputePipeline(new ComputePipelineDescription(compute, layouts));
                return new SlotPipeline(pipeline, kind.IsGraphics, kind.SlotCount, kind.LargeSlot);
            }).ToArray();
        }

        public DeviceBuffer Source { get; }

        public uint SourceOffset { get; }

        public DeviceBuffer Destination { get; }

        public SlotPipeline[] Pipelines { get; }

        public void Bind(CommandBuffer cb, SlotPipeline pipeline, int slot)
        {
            var set = slot == pipeline.LargeSlot ? _large : _small;
            cb.SetPipeline(pipeline.Pipeline);
            if (_areTransient)
            {
                if (pipeline.IsGraphics) cb.SetGraphicsResources((uint)slot, set.TransientResources);
                else cb.SetComputeResources((uint)slot, set.TransientResources);
            }
            else
            {
                if (pipeline.IsGraphics) cb.SetGraphicsResourceSet((uint)slot, set.ResourceSet, set.DynamicOffsets);
                else cb.SetComputeResourceSet((uint)slot, set.ResourceSet, set.DynamicOffsets);
            }
        }

        public sealed record SlotPipeline(Pipeline Pipeline, bool IsGraphics, int SlotCount, int LargeSlot);

        // The resource 1 is the destination, and all the others are the source. The first ones of these have a dynamic offset.
        private sealed class Set
        {
            public readonly ResourceLayout Layout;
            public readonly ResourceSet ResourceSet;
            public readonly uint[] DynamicOffsets;
            public readonly BindableResource[] TransientResources;

            public Set(Bindings bindings, GraphicsDevice device, int count, int dynamicCount)
            {
                Layout = device.CreateResourceLayout(new ResourceLayoutDescription(Enumerable.Range(0, count).Select(i => new ResourceLayoutElementDescription(
                    $"Data{i}", i == 1 ? ResourceKind.StructuredBufferReadWrite : ResourceKind.StructuredBufferReadOnly, ShaderStages.Compute,
                    i != 1 && i <= dynamicCount ? ResourceLayoutElementOptions.DynamicBinding : ResourceLayoutElementOptions.None)).ToArray()));
                ResourceSet = device.CreateResourceSet(new ResourceSetDescription(Layout, GetResources(0)));
                DynamicOffsets = Enumerable.Repeat(bindings.SourceOffset, dynamicCount).ToArray();
                TransientResources = GetResources(bindings.SourceOffset);

                BindableResource[] GetResources(uint offset)
                    => Enumerable.Range(0, count).Select(i => i == 1 ? (BindableResource)bindings.Destination : new DeviceBufferRange(bindings.Source, offset, sizeof(uint))).ToArray();
            }
        }
    }

    [TestMethod]
    public void LargeRecording_InAnyPlaceOfThePool_DoesNotAllocate()
    {
        // With the first device, all the methods run once
        MeasureLargeRecordings(GD.Adapter);
        Assert.AreEqual(0, MeasureLargeRecordings(GD.Adapter));
    }

    // Three command buffers take a recording at the same time. Only the last one needs more than the first length of the arrays. Returns what is allocated after the first frame.
    private static long MeasureLargeRecordings(GraphicsAdapter adapter)
    {
        const uint ChunkSize = 256 * 1024;
        const int ChunkCount = 5;
        var resources = new DisposeCollector();
        using var device = adapter.CreateDevice(new GraphicsDeviceOptions { OnResourceCreated = resource => resources.Add(resource) });
        var layout = device.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("CopySrc", ResourceKind.StructuredBufferReadOnly, ShaderStages.Compute),
            new ResourceLayoutElementDescription("CopyDst", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute)));
        var pipeline = device.CreateComputePipeline(new ComputePipelineDescription(TestShaders.LoadCompute(device, "FillBuffer"), layout));
        var buffers = Enumerable.Range(0, 100).Select(_ => device.CreateBuffer(new BufferDescription(16, BufferUsage.StructuredBufferReadWrite))).ToArray();
        var textures = Enumerable.Range(0, 20)
            .Select(_ => device.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled))).ToArray();
        var destination = device.CreateBuffer(new BufferDescription(ChunkSize, BufferUsage.VertexBuffer));
        var data = new byte[ChunkSize];
        var commands = Enumerable.Range(0, 3).Select(_ => device.CreateCommandBuffer()).ToArray();

        Frame(0);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 9; i++) Frame(i % commands.Length);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        resources.DisposeAll();
        return allocated;

        // The pool gives the last recording that came back. The command buffers begin in another order each time, so that the last one does not always get the same recording.
        void Frame(int first)
        {
            for (var i = 0; i < commands.Length; i++) commands[(first + i) % commands.Length].Begin();
            foreach (var cb in commands)
            {
                if (cb == commands[^1]) RecordLarge(cb);
                else cb.UpdateBuffer(buffers[0], 0, 1u);
                cb.End();
                device.Submit(cb);
            }
            device.WaitForIdle();
            foreach (var cb in commands) cb.Reset();
        }

        void RecordLarge(CommandBuffer cb)
        {
            foreach (var buffer in buffers) cb.UpdateBuffer(buffer, 0, 1u);
            foreach (var texture in textures) cb.ClearTexture(texture);
            for (var i = 0; i < ChunkCount; i++)
            {
                cb.UpdateBuffer(destination, 0, data);
                cb.AllocateTransient(ChunkSize, out _);
            }
            cb.SetPipeline(pipeline);
            cb.SetComputeResources(0, buffers[0], buffers[1]);
            cb.Dispatch(1, 1, 1);
        }
    }

    [TestMethod]
    public void LastRecording_ThatComesBack_DoesNotAllocate()
    {
        var recordings = Enumerable.Range(0, 33).Select(_ => GD.RentRecording(CommandBufferBeginFlags.OneTime)).ToArray();
        foreach (var recording in recordings.AsSpan(1)) recording.Release();
        var before = GC.GetAllocatedBytesForCurrentThread();
        recordings[0].Release();
        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [TestMethod]
    public void Recordings_GetTheCapacityOfTheLargestOne()
    {
        var capacity = new RecordingCapacity(1000, 200, 8, 64, 16, 32, 128);
        var recordings = Enumerable.Range(0, 3).Select(_ => GD.RentRecording(CommandBufferBeginFlags.OneTime)).ToArray();

        // One comes back before the largest one, and one after it
        recordings[1].EnsureCapacity(capacity);
        foreach (var recording in recordings) recording.Release();
        foreach (var recording in recordings) Assert.AreEqual(capacity, recording.Capacity);

        // The last one is new
        var others = Enumerable.Range(0, recordings.Length + 1).Select(_ => GD.RentRecording(CommandBufferBeginFlags.OneTime)).ToArray();
        CollectionAssert.DoesNotContain(recordings, others[^1]);
        Assert.AreEqual(capacity, others[^1].Capacity);
        foreach (var recording in others) recording.Release();
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ScissorRectangle_IsUsedOnlyWhenThePipelineEnablesIt(bool isEnabled)
    {
        var image = GD.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
        GD.UpdateTexture(image, new[] { RgbaByte.White }, 0, 0, 0, 1, 1, 1, 0, 0);
        var target = GD.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, target));
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Tex", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("Smp", ResourceKind.Sampler, ShaderStages.Fragment)));
        var rasterizer = RasterizerStateDescription.CullNone;
        rasterizer.ScissorTestEnabled = isEnabled;
        var pipeline = GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled, rasterizer, PrimitiveTopology.TriangleList,
            new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "FullScreenTriSampleTexture2D")), layout, framebuffer.OutputDescription));

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetFramebuffer(framebuffer);
        cb.ClearColorTarget(0, RgbaFloat.Black);
        cb.SetScissorRect(0, 0, 0, 2, 2);
        cb.SetPipeline(pipeline);
        cb.SetGraphicsResourceSet(0, GD.CreateResourceSet(new ResourceSetDescription(layout, image, GD.PointSampler)));
        cb.Draw(3);
        cb.End();
        GD.Submit(cb);

        var readback = GetReadback(target);
        var view = GD.Map<RgbaByte>(readback, MapMode.Read);
        Assert.AreEqual(RgbaByte.White, view[1, 1]);
        Assert.AreEqual(isEnabled ? RgbaByte.Black : RgbaByte.White, view[3, 3]);
        GD.Unmap(readback);
    }

    [TestMethod]
    public void Timestamps_AreInOrder()
    {
        using var pool = GD.CreateTimestampQueryPool(2);
        Assert.IsFalse(pool.TryGetTimestamp(0, out _));

        var buffer = CreateStorage();
        var increment = CreateIncrement(buffer);
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.WriteTimestamp(pool, 0, GraphicsPipelineStage.TopOfPipe);
        cb.SetPipeline(increment.Pipeline);
        cb.SetComputeResourceSet(0, increment.Set);
        cb.Dispatch(ValueCount, 1, 1);
        cb.WriteTimestamp(pool, 1, GraphicsPipelineStage.BottomOfPipe);
        Assert.Throws<ArgumentOutOfRangeException>(() => cb.WriteTimestamp(pool, 2, GraphicsPipelineStage.BottomOfPipe));
        cb.End();
        GD.Submit(cb).Wait();

        // MoltenVK signals the timeline on the GPU and makes the queries available in a later Metal completion handler.
        if (GD.Adapter.IsMoltenVK)
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => pool.TryGetTimestamp(0, out _) && pool.TryGetTimestamp(1, out _), TimeSpan.FromSeconds(5)));
        }
        Assert.IsTrue(pool.TryGetTimestamp(0, out var start));
        Assert.IsTrue(pool.TryGetTimestamp(1, out var end));
        Assert.IsTrue(end >= start);
    }

    [TestMethod]
    public void CopyBetweenStagingTextures_WithSeveralMipsAndLayers()
    {
        var description = TextureDescription.Texture2D(8, 8, 4, 3, PixelFormat.R32_UInt, TextureUsage.Staging);
        var source = GD.CreateTexture(description);
        var destination = GD.CreateTexture(description);
        for (var layer = 0u; layer < 3; layer++)
        {
            for (var mip = 0u; mip < 4; mip++)
            {
                var size = 8u >> (int)mip;
                GD.UpdateTexture(source, Enumerable.Repeat(100 * layer + mip, (int)(size * size)).ToArray(), 0, 0, 0, size, size, 1, mip, layer);
            }
        }

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        for (var mip = 0u; mip < 4; mip++)
        {
            var size = 8u >> (int)mip;
            cb.CopyTexture(source, 0, 0, 0, mip, 0, destination, 0, 0, 0, mip, 0, size, size, 1, 3);
        }
        cb.End();
        GD.Submit(cb).Wait();

        for (var layer = 0u; layer < 3; layer++)
        {
            for (var mip = 0u; mip < 4; mip++)
            {
                var subresource = destination.CalculateSubresource(mip, layer);
                var view = GD.Map<uint>(destination, MapMode.Read, subresource);
                var size = 8 >> (int)mip;
                for (var y = 0; y < size; y++)
                {
                    for (var x = 0; x < size; x++) Assert.AreEqual(100 * layer + mip, view[x, y], $"mip {mip}, layer {layer}");
                }
                GD.Unmap(destination, subresource);
            }
        }
    }

    [TestMethod]
    public void Submit_FailsInTheDriverAndIsTriedAgain()
    {
        var timeline = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        var binary = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary));
        var buffer = GD.CreateBuffer(new BufferDescription(16, BufferUsage.VertexBuffer));
        var readback = GD.CreateBuffer(new BufferDescription(16, BufferUsage.Staging));
        GD.UpdateBuffer(buffer, 0, 42u);
        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.CopyBuffer(buffer, 0, readback, 0, 16);
        commands.End();

        GD.FailingCall = NativeCall.QueueSubmit;
        Assert.Throws<GraphicsException>(() => Submit());

        // The update, the commands and the semaphores are as before
        Submit().Wait();
        GD.Submit(new SubmitDescription { WaitSemaphores = [binary] }).Wait();
        Assert.AreEqual(1ul, timeline.Value);
        Assert.AreEqual(42u, GD.Map<uint>(readback, MapMode.Read)[0]);
        GD.Unmap(readback);

        SubmissionToken Submit() => GD.Submit(new SubmitDescription { CommandBuffers = [commands], SignalSemaphores = [new(timeline, 1), binary] });
    }

    [TestMethod]
    public void Marker_WaitLetsAnotherThreadSignal()
    {
        // As the disposal of a swapchain, when the driver cannot say that the presents are over
        var gate = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        GD.Submit(new SubmitDescription { WaitSemaphores = [new(gate, 1)] });
        var marker = GD.TrySubmitMarker();
        Assert.AreNotEqual(0ul, marker);
        Assert.IsFalse(GD.IsExecuted(marker));
        var wait = Task.Run(() => GD.Wait(marker, ulong.MaxValue));
        Assert.IsFalse(wait.Wait(50));
        var signal = Task.Run(() => gate.Signal(1));
        Assert.IsTrue(signal.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsTrue(wait.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsTrue(wait.Result);
        Assert.IsTrue(GD.IsExecuted(marker));
        GD.WaitForIdle();
    }

    [TestMethod]
    public void TextureView_WithAnotherFormat_NeedsMutableFormat()
    {
        var description = TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled);
        var texture = GD.CreateTexture(description);
        Assert.Throws<GraphicsException>(() => GD.CreateTextureView(new TextureViewDescription(texture, PixelFormat.R8_G8_B8_A8_UNorm_SRgb)));

        description.Usage |= TextureUsage.MutableFormat;
        using var view = GD.CreateTextureView(new TextureViewDescription(GD.CreateTexture(description), PixelFormat.R8_G8_B8_A8_UNorm_SRgb));
        Assert.AreEqual(PixelFormat.R8_G8_B8_A8_UNorm_SRgb, view.Format);
    }

    [TestMethod]
    public void BufferReadAndWrittenByADraw_IsReadByTheNextOne()
    {
        var target = GD.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, target));
        var source = GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Source", ResourceKind.StructuredBufferReadOnly, ShaderStages.Fragment)));
        var destination = GD.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("Destination", ResourceKind.StructuredBufferReadWrite, ShaderStages.Fragment)));
        var pipeline = GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone, PrimitiveTopology.TriangleList,
            new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "StorageCopy")), [source, destination], framebuffer.OutputDescription));
        var buffer = GD.CreateBuffer(new BufferDescription(ValueCount * sizeof(uint), BufferUsage.StructuredBufferReadOnly | BufferUsage.StructuredBufferReadWrite));
        GD.UpdateBuffer(buffer, 0, new uint[ValueCount]);
        var result = CreateStorage();
        var read = GD.CreateResourceSet(new ResourceSetDescription(source, buffer));
        var write = GD.CreateResourceSet(new ResourceSetDescription(destination, buffer));
        var writeResult = GD.CreateResourceSet(new ResourceSetDescription(destination, result));

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetFramebuffer(framebuffer);
        cb.SetPipeline(pipeline);
        cb.SetGraphicsResourceSet(0, read);
        cb.SetGraphicsResourceSet(1, writeResult);
        cb.Draw(3);
        cb.SetGraphicsResourceSet(1, write);
        cb.Draw(3);

        // It needs a barrier. The validation layers do not see when it is missing: ResourceTrackerTests checks it.
        cb.SetGraphicsResourceSet(1, writeResult);
        cb.Draw(3);
        cb.End();
        GD.Submit(cb);
        Assert.AreEqual(2u, Read(result)[0]);
    }

    [TestMethod]
    public void RefusedDraw_LeavesNothingBehind()
    {
        var description = TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget | TextureUsage.Sampled);
        var first = GD.CreateTexture(description);
        var second = GD.CreateTexture(description);
        var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, first));
        var layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Tex", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("Smp", ResourceKind.Sampler, ShaderStages.Fragment)));
        var pipeline = GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled, RasterizerStateDescription.CullNone, PrimitiveTopology.TriangleList,
            new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "FullScreenTriSampleTexture2D")), layout, framebuffer.OutputDescription));

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        cb.SetFramebuffer(framebuffer);
        cb.SetPipeline(pipeline);
        Assert.Throws<GraphicsException>(() => cb.Draw(3));
        Assert.AreEqual(CommandBufferState.Recording, cb.State);

        // The first texture is not a target of a pass: nothing was drawn
        cb.SetFramebuffer(GD.CreateFramebuffer(new FramebufferDescription(null, second)));
        cb.SetGraphicsResources(0, first, GD.PointSampler);
        cb.Draw(3);

        // This one is found too late to go on
        cb.SetGraphicsResources(0, second, GD.PointSampler);
        Assert.Throws<GraphicsException>(() => cb.Draw(3));
        Assert.AreEqual(CommandBufferState.Ready, cb.State);
        Assert.Throws<GraphicsException>(() => cb.Draw(3));
        cb.Begin();
        cb.End();
        GD.Submit(cb);
    }

    [TestMethod]
    public unsafe void WaitForIdle_WaitsForTheCommandsOfOtherCode()
    {
        var gate = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        var wait = new vulkan.VkSemaphoreSubmitInfo { semaphore = gate.VkSemaphore, value = 1, stageMask = vulkan.VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT };
        var submit = new vulkan.VkSubmitInfo2 { waitSemaphoreInfoCount = 1, pWaitSemaphoreInfos = &wait };
        Assert.AreEqual(vulkan.VkResult.VK_SUCCESS, vulkan.vkQueueSubmit2(GD.VkQueue, 1, &submit, default));
        var idle = Task.Run(GD.WaitForIdle);
        var isTooEarly = idle.Wait(50);
        gate.Signal(1);
        Assert.IsTrue(idle.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsFalse(isTooEarly);
    }

    [TestMethod]
    public void GraphicsQueue_IsLockedForOtherCode()
    {
        Task submission;
        using (GD.VulkanInfo.LockGraphicsQueue())
        {
            submission = Task.Run(() => GD.Submit(new SubmitDescription()));
            Assert.IsFalse(submission.Wait(50));
        }
        Assert.IsTrue(submission.Wait(TimeSpan.FromSeconds(10)));
    }

    [TestMethod]
    public void RestingImageLayout_IsTheOneOfTheUsage()
    {
        var description = TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled);
        var sampled = GD.CreateTexture(description);
        var storage = GD.CreateTexture(description with { Usage = TextureUsage.Storage });
        Assert.AreEqual((uint)vulkan.VkImageLayout.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, GD.VulkanInfo.GetRestingImageLayout(sampled));
        Assert.AreEqual((uint)vulkan.VkImageLayout.VK_IMAGE_LAYOUT_GENERAL, GD.VulkanInfo.GetRestingImageLayout(storage));

        var staging = GD.CreateTexture(description with { Usage = TextureUsage.Staging });
        Assert.Throws<ArgumentException>(() => GD.VulkanInfo.GetRestingImageLayout(staging));
        using var otherDevice = GD.Adapter.CreateDevice();
        Assert.Throws<GraphicsException>(() => otherDevice.VulkanInfo.GetRestingImageLayout(sampled));
    }
}
