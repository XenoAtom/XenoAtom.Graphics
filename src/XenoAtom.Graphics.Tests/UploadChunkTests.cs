// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Vk;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Tests how long the device keeps the memory of the updates and of the transient data for the next submissions.
/// </summary>
[TestClass]
public class UploadChunkTests : GraphicsDeviceTestBase
{
    private const uint SmallSize = 1024;
    private const uint PieceSize = 64 * 1024;
    private const uint ChunkSize = 256 * 1024;
    private const uint LargeSize = 16 * 1024 * 1024;

    // A chunk that so many submissions have not used is released
    private const int UnusedSubmissionCount = 120;

    private ulong UsedBytes => GD.GetMemoryStatistics().UsedBytes;

    [TestMethod]
    [DataRow(false, LargeSize, 0u)]
    [DataRow(false, LargeSize, SmallSize)]
    [DataRow(false, PieceSize, SmallSize)]
    [DataRow(true, LargeSize, 0u)]
    [DataRow(true, LargeSize, SmallSize)]
    [DataRow(true, PieceSize, SmallSize)]
    public void UnusedChunks_AreReleased(bool isTransient, uint pieceSize, uint nextSize)
    {
        var writer = new FrameWriter(GD, isTransient);
        writer.Submit(1, SmallSize).Wait();
        var before = UsedBytes;
        writer.Submit(2, LargeSize, pieceSize).Wait();
        writer.AssertValue(2);

        for (var i = 1; i < UnusedSubmissionCount; i++) writer.Submit(3, nextSize).Wait();
        Assert.IsTrue(UsedBytes >= before + LargeSize - ChunkSize, $"Released too early: {UsedBytes} bytes, {before} before");
        writer.Submit(3, nextSize).Wait();
        Assert.IsTrue(UsedBytes <= before, $"Not released: {UsedBytes} bytes, {before} before");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ChunksOfEveryTenthFrame_AreNotCreatedAgain(bool isTransient)
    {
        var pool = isTransient ? GD.TransientChunks : GD.UploadChunks;
        var chunk = pool.Rent(LargeSize);
        pool.Return(chunk);
        var writer = new FrameWriter(GD, isTransient);
        for (var i = 1u; i <= UnusedSubmissionCount * 3; i++)
        {
            writer.Submit(i, i % 10 == 0 ? LargeSize : SmallSize).Wait();
            writer.AssertValue(i);
        }

        // If the frames had used another one, this one would be released
        writer.Reset();
        var last = pool.Rent(LargeSize);
        pool.Return(last);
        Assert.AreSame(chunk, last);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ChunkOfAPendingSubmission_IsNotReleased(bool isTransient)
    {
        var large = new FrameWriter(GD, isTransient);
        var other = new FrameWriter(GD, isTransient);
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        var token = large.Submit(1, LargeSize, LargeSize, semaphore);
        try
        {
            // Only the submission keeps the recording now
            large.Reset();
            var used = UsedBytes;
            for (var i = 0; i < UnusedSubmissionCount * 2; i++) other.Submit(2, 0);
            Assert.IsFalse(token.IsCompleted);
            Assert.AreEqual(used, UsedBytes);
        }
        finally
        {
            semaphore.Signal(1);
        }
        token.Wait();
        large.AssertValue(1);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SpaceLeftInALargeChunk_IsUsedByTheNextData(bool isTransient)
    {
        // The pool is full: another chunk would be created and destroyed in each frame
        const uint pieceSize = 8 * 1024 * 1024;
        var pool = isTransient ? GD.TransientChunks : GD.UploadChunks;
        UploadChunk[] chunks = [pool.Rent(pieceSize * 4), pool.Rent(pieceSize * 4)];
        foreach (var chunk in chunks) pool.Return(chunk);

        var list = new UploadChunkList(pool);
        for (var frame = 0; frame < 3; frame++)
        {
            var full = list.Allocate(pieceSize * 4, 16, out _);
            var shared = list.Allocate(pieceSize, 16, out var firstOffset);
            Assert.AreSame(shared, list.Allocate(pieceSize, 16, out var secondOffset));
            Assert.AreEqual((0u, pieceSize), (firstOffset, secondOffset));
            CollectionAssert.AreEquivalent(chunks, new[] { full, shared });
            list.Release();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FullLargeChunk_DoesNotReplaceTheCurrentOne(bool isTransient)
    {
        var list = new UploadChunkList(isTransient ? GD.TransientChunks : GD.UploadChunks);
        var current = list.Allocate(SmallSize, 16, out _);
        Assert.AreNotSame(current, list.Allocate(LargeSize, 16, out _));
        Assert.AreSame(current, list.Allocate(SmallSize, 16, out _));
        list.Release();
    }

    [TestMethod]
    public void OldTransientRange_IsRefusedInTheSameWayWithoutItsChunk()
    {
        var destination = GD.CreateBuffer(new BufferDescription(256, BufferUsage.StructuredBufferReadWrite));
        var pipeline = CreateCopyPipeline(GD);
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        var range = cb.WriteTransient(1u);
        cb.End();
        cb.Begin();
        cb.SetPipeline(pipeline);
        AssertIsRefused();
        for (var i = 0; i < UnusedSubmissionCount; i++) GD.WaitForIdle();
        Assert.IsTrue(range.Buffer!.IsDisposed);
        AssertIsRefused();

        void AssertIsRefused() => StringAssert.Contains(Assert.Throws<GraphicsException>(() => cb.SetComputeResources(0, range, destination)).Message, "only by the recording that allocated it");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SubmissionsOfSeveralThreads_KeepTheirData(bool isTransient)
    {
        const int threadCount = 4;
        var writers = new FrameWriter[threadCount];
        for (var i = 0; i < threadCount; i++) writers[i] = new FrameWriter(GD, isTransient);
        writers[0].Submit(1, SmallSize).Wait();
        var before = UsedBytes;

        // The threads release and create large chunks while the other ones submit
        Parallel.For(0, threadCount, new ParallelOptions { MaxDegreeOfParallelism = threadCount }, thread =>
        {
            for (var i = 0u; i < 300; i++)
            {
                var value = (uint)thread * 1000 + i;
                writers[thread].Submit(value, i % 75 == 0 ? LargeSize : SmallSize).Wait();
                writers[thread].AssertValue(value);
            }
        });

        for (var i = 0; i <= UnusedSubmissionCount; i++) writers[0].Submit(1, SmallSize).Wait();
        Assert.IsTrue(UsedBytes <= before + (threadCount - 1) * ChunkSize, $"Not released: {UsedBytes} bytes, {before} before");
    }

    private static Pipeline CreateCopyPipeline(GraphicsDevice device)
    {
        var layout = device.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("CopySrc", ResourceKind.StructuredBufferReadOnly, ShaderStages.Compute),
            new ResourceLayoutElementDescription("CopyDst", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute)));
        return device.CreateComputePipeline(new ComputePipelineDescription(TestShaders.LoadCompute(device, "FillBuffer"), layout));
    }

    /// <summary>
    /// Submits frames that give data to the GPU: with a copy, or directly to a shader when it is transient.
    /// </summary>
    private sealed class FrameWriter
    {
        private const uint ReadSize = 256;

        private readonly GraphicsDevice _device;
        private readonly CommandBuffer _commands;
        private readonly DeviceBuffer _destination;
        private readonly DeviceBuffer _readback;
        private readonly Pipeline? _copyPipeline;
        private readonly uint[] _values = [];

        public FrameWriter(GraphicsDevice device, bool isTransient)
        {
            _device = device;
            _commands = device.CreateCommandBuffer();
            _destination = device.CreateBuffer(new BufferDescription(LargeSize, BufferUsage.StructuredBufferReadWrite));
            _readback = device.CreateBuffer(new BufferDescription(ReadSize, BufferUsage.Staging));
            if (!isTransient)
            {
                _values = new uint[LargeSize / sizeof(uint)];
                return;
            }
            _copyPipeline = CreateCopyPipeline(device);
        }

        public SubmissionToken Submit(uint value, uint size) => Submit(value, size, size);

        public SubmissionToken Submit(uint value, uint size, uint pieceSize, GraphicsSemaphore? semaphore = null)
        {
            _commands.Begin();
            for (var written = 0u; written < size; written += pieceSize) Write(value, pieceSize);
            _commands.CopyBuffer(_destination, 0, _readback, 0, ReadSize);
            _commands.End();
            return semaphore is null ? _device.Submit(_commands) : _device.Submit(new SubmitDescription { CommandBuffers = [_commands], WaitSemaphores = [new(semaphore, 1)] });
        }

        public void Reset() => _commands.Reset();

        public void AssertValue(uint expected)
        {
            var view = _device.Map<uint>(_readback, MapMode.Read);
            for (var i = 0; i < view.Count; i++) Assert.AreEqual(expected, view[i]);
            _device.Unmap(_readback);
        }

        private void Write(uint value, uint size)
        {
            if (_copyPipeline is null)
            {
                var values = _values.AsSpan(0, (int)(size / sizeof(uint)));
                values.Fill(value);
                _commands.UpdateBuffer<uint>(_destination, 0, values);
                return;
            }

            var range = _commands.AllocateTransient(size, out var data);
            MemoryMarshal.Cast<byte, uint>(data).Fill(value);
            _commands.SetPipeline(_copyPipeline);
            _commands.SetComputeResources(0, range, _destination);
            _commands.Dispatch(ReadSize / sizeof(uint), 1, 1);
        }
    }
}
