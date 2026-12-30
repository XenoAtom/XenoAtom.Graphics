// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Runtime.InteropServices;
using System.Threading;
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
    private const uint PoolSize = 64 * 1024 * 1024;

    // A chunk is released when so many submissions and so much time have not used it
    private const int UnusedSubmissionCount = 120;
    private static readonly TimeSpan UnusedTime = TimeSpan.FromSeconds(10);

    private readonly ManualTime _time = new();

    public UploadChunkTests() => GD.TimeProvider = _time;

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
        writer.Reset();

        // All the time has passed, but one submission is missing
        _time.Advance(UnusedTime);
        for (var i = 1; i < UnusedSubmissionCount; i++) writer.Submit(3, nextSize).Wait();
        Assert.IsTrue(UsedBytes >= before + LargeSize - ChunkSize, $"Released too early: {UsedBytes} bytes, {before} before");
        writer.Submit(3, nextSize).Wait();
        Assert.IsTrue(UsedBytes <= before, $"Not released: {UsedBytes} bytes, {before} before");
    }

    [TestMethod]
    [DataRow(false, LargeSize, 0u)]
    [DataRow(false, LargeSize, SmallSize)]
    [DataRow(false, PieceSize, SmallSize)]
    [DataRow(true, LargeSize, 0u)]
    [DataRow(true, LargeSize, SmallSize)]
    [DataRow(true, PieceSize, SmallSize)]
    public void UnusedChunks_AreKeptUntilTheTimeHasPassed(bool isTransient, uint pieceSize, uint nextSize)
    {
        var writer = new FrameWriter(GD, isTransient);
        writer.Submit(1, SmallSize).Wait();
        var before = UsedBytes;
        writer.Submit(2, LargeSize, pieceSize).Wait();
        writer.Reset();

        // More submissions than needed, but the last moment of the time is missing
        _time.Advance(UnusedTime - TimeSpan.FromTicks(1));
        for (var i = 0; i < UnusedSubmissionCount * 2; i++) writer.Submit(3, nextSize).Wait();
        Assert.IsTrue(UsedBytes >= before + LargeSize - ChunkSize, $"Released too early: {UsedBytes} bytes, {before} before");
        _time.Advance(TimeSpan.FromTicks(1));
        writer.Submit(3, nextSize).Wait();
        Assert.IsTrue(UsedBytes <= before, $"Not released: {UsedBytes} bytes, {before} before");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void UnusedChunkThatFillsThePool_IsReleasedWithoutTheTime(bool isTransient)
    {
        // As long as this chunk is there, the one of each frame finds no space in the pool and is created again
        var pool = isTransient ? GD.TransientChunks : GD.UploadChunks;
        var before = UsedBytes;
        pool.Return(pool.Rent(PoolSize));
        for (var i = 0; i < UnusedSubmissionCount; i++) SubmitFrame();
        Assert.IsTrue(UsedBytes >= before + PoolSize, $"Released too early: {UsedBytes} bytes, {before} before");
        SubmitFrame();
        Assert.AreEqual(before, UsedBytes);

        var chunk = pool.Rent(ChunkSize);
        pool.Return(chunk);
        SubmitFrame();
        Assert.AreSame(chunk, pool.Rent(ChunkSize));
        pool.Return(chunk);

        void SubmitFrame()
        {
            pool.Return(pool.Rent(ChunkSize));
            GD.WaitForIdle();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ChunkAboveTheLimitOfThePool_DoesNotReleaseTheOthers(bool isTransient)
    {
        // It never finds space, however many chunks are released
        var pool = isTransient ? GD.TransientChunks : GD.UploadChunks;
        var chunk = pool.Rent(LargeSize);
        pool.Return(chunk);
        for (var i = 0; i < UnusedSubmissionCount; i++) GD.WaitForIdle();
        pool.Return(pool.Rent(PoolSize + 1));
        GD.WaitForIdle();
        Assert.AreSame(chunk, pool.Rent(LargeSize));
        pool.Return(chunk);
    }

    [TestMethod]
    [DataRow(false, ChunkSize)]
    [DataRow(false, LargeSize)]
    [DataRow(false, PoolSize)]
    [DataRow(true, ChunkSize)]
    [DataRow(true, LargeSize)]
    [DataRow(true, PoolSize)]
    public void ReleaseOfUnusedChunks_DoesNotAllocate(bool isTransient, uint size)
    {
        // The largest chunk has a memory block of its own, the other ones share theirs. Run alone, this test also checks the first release of the process.
        var pool = isTransient ? GD.TransientChunks : GD.UploadChunks;
        var before = UsedBytes;
        Assert.AreEqual(0, Release(1));
        Assert.AreEqual(0, Release((int)(PoolSize / size)));

        long Release(int count)
        {
            var chunks = new UploadChunk[count];
            for (var i = 0; i < count; i++) chunks[i] = pool.Rent(size);
            foreach (var chunk in chunks) pool.Return(chunk);
            for (var i = 0; i < UnusedSubmissionCount; i++) GD.WaitForIdle();
            _time.Advance(UnusedTime);
            Assert.IsTrue(UsedBytes >= before + (ulong)size * (uint)count, $"Released too early: {UsedBytes} bytes, {before} before");

            var allocated = GC.GetAllocatedBytesForCurrentThread();
            pool.Trim();
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Assert.AreEqual(before, UsedBytes);
            return allocated;
        }
    }

    [TestMethod]
    [DataRow(ChunkSize)]
    [DataRow(ChunkSize * 2)]
    public void ReturnOfTheLastChunk_DoesNotAllocate(uint size)
    {
        // The common chunks and the larger ones have a list each. With 32 chunks, a list that grows by doubling is full.
        var pool = GD.UploadChunks;
        var chunks = new UploadChunk[33];
        foreach (ref var chunk in chunks.AsSpan()) chunk = pool.Rent(size);
        foreach (var chunk in chunks.AsSpan(1)) pool.Return(chunk);
        var before = GC.GetAllocatedBytesForCurrentThread();
        pool.Return(chunks[0]);
        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LivingCount_GoesDownWhenAChunkIsDestroyed(bool isTransient)
    {
        var pool = isTransient ? GD.TransientChunks : GD.UploadChunks;
        var before = pool.LivingCount;
        UploadChunk[] chunks = [pool.Rent(PoolSize), pool.Rent(ChunkSize)];
        Assert.AreEqual(before + 2, pool.LivingCount);

        // The first one fills the pool, so the second one finds no space
        foreach (var chunk in chunks) pool.Return(chunk);
        Assert.AreEqual(before + 1, pool.LivingCount);

        for (var i = 0; i < UnusedSubmissionCount; i++) GD.WaitForIdle();
        _time.Advance(UnusedTime);
        pool.Trim();
        Assert.AreEqual(before, pool.LivingCount);
    }

    [TestMethod]
    public void ChunkThatCannotBeCreated_IsNotCounted()
    {
        var pool = GD.UploadChunks;
        var before = pool.LivingCount;
        GD.FailingCall = NativeCall.CreateUploadBuffer;
        Assert.Throws<GraphicsException>(() => pool.Rent(ChunkSize));
        Assert.AreEqual(NativeCall.None, GD.FailingCall);
        Assert.AreEqual(before, pool.LivingCount);
        pool.Return(pool.Rent(ChunkSize));
        Assert.AreEqual(before + 1, pool.LivingCount);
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
            _time.Advance(UnusedTime / 100);
        }

        // If the frames had used another one, this one would be released: more than enough submissions and time have passed for that
        writer.Reset();
        var last = pool.Rent(LargeSize);
        pool.Return(last);
        Assert.AreSame(chunk, last);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ChunkThatOnlyALateGpuNeeds_IsNotCreatedAgain(bool isTransient)
    {
        // A frame has three submissions. Usually the last one uses the chunk of the first one again. In every 50th frame, the GPU is not done with that yet: this is every 2.5 seconds here.
        var pool = isTransient ? GD.TransientChunks : GD.UploadChunks;
        UploadChunk[] chunks = [pool.Rent(ChunkSize), pool.Rent(ChunkSize)];
        foreach (var chunk in chunks) pool.Return(chunk);
        var created = 0;
        for (var frame = 1; frame <= 500; frame++)
        {
            var first = pool.Rent(ChunkSize);
            if (frame % 50 == 0)
            {
                var second = pool.Rent(ChunkSize);
                if (Array.IndexOf(chunks, second) < 0)
                {
                    created++;
                    chunks = [first, second];
                }
                pool.Return(second);
            }
            pool.Return(first);
            for (var i = 0; i < 3; i++) GD.WaitForIdle(); // Each one is a submission
            _time.Advance(TimeSpan.FromMilliseconds(50));
        }
        Assert.AreEqual(0, created);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ChunkOfAPendingSubmission_IsNotReleased(bool isTransient)
    {
        var large = new FrameWriter(GD, isTransient);
        var pool = isTransient ? GD.TransientChunks : GD.UploadChunks;
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        var token = large.Submit(1, LargeSize, LargeSize, semaphore);
        try
        {
            // Fill the pool so a premature return destroys the chunk immediately. Queuing hundreds of
            // submissions behind this wait can fill a Metal command queue before the CPU can signal it.
            pool.Return(pool.Rent(PoolSize));
            var used = UsedBytes;
            large.Reset();
            GD.Refresh();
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
        _time.Advance(UnusedTime - TimeSpan.FromTicks(1));
        for (var i = 0; i < UnusedSubmissionCount; i++) GD.WaitForIdle();
        Assert.IsFalse(range.Buffer!.IsDisposed);
        _time.Advance(TimeSpan.FromTicks(1));
        GD.Refresh();
        Assert.IsTrue(range.Buffer.IsDisposed);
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

        // The threads release and create large chunks while the other ones submit. The time is always long enough: 12 seconds for 120 submissions.
        Parallel.For(0, threadCount, new ParallelOptions { MaxDegreeOfParallelism = threadCount }, thread =>
        {
            for (var i = 0u; i < 300; i++)
            {
                var value = (uint)thread * 1000 + i;
                writers[thread].Submit(value, i % 75 == 0 ? LargeSize : SmallSize).Wait();
                writers[thread].AssertValue(value);
                _time.Advance(UnusedTime * 1.2 / UnusedSubmissionCount);
            }
        });

        _time.Advance(UnusedTime);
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
    /// A clock that only the tests advance, from any thread.
    /// </summary>
    private sealed class ManualTime : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);

        public void Advance(TimeSpan time) => Interlocked.Add(ref _timestamp, time.Ticks);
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
