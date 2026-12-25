// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Vk;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Tests the token that says when nothing can execute a recording any more.
/// </summary>
[TestClass]
public class RecordingTokenTests : GraphicsDeviceTestBase
{
    private static void Record(CommandBuffer cb, CommandBufferBeginFlags flags = CommandBufferBeginFlags.None)
    {
        cb.Begin(flags);
        cb.End();
    }

    // The GPU waits for a value of the gate before the commands
    private SubmissionToken SubmitBehind(GraphicsSemaphore gate, ulong value, params CommandBuffer[] commandBuffers)
        => GD.Submit(new SubmitDescription { CommandBuffers = commandBuffers, WaitSemaphores = [new(gate, value)] });

    private GraphicsSemaphore CreateGate() => GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));

    [TestMethod]
    public void CurrentRecording_NeedsARecording()
    {
        Assert.IsTrue(default(RecordingToken).IsReleased);

        using var cb = GD.CreateCommandBuffer();
        Assert.Throws<GraphicsException>(() => cb.CurrentRecording);
        cb.Begin();
        var token = cb.CurrentRecording;
        Assert.AreNotEqual(default, token);
        cb.End();
        Assert.AreEqual(token, cb.CurrentRecording);
        GD.Submit(cb);
        Assert.AreEqual(token, cb.CurrentRecording);
        cb.Reset();
        Assert.Throws<GraphicsException>(() => cb.CurrentRecording);
    }

    [TestMethod]
    [DataRow("Begin")]
    [DataRow("Reset")]
    [DataRow("Dispose")]
    public void NeverSubmitted_IsReleasedWhenItIsDropped(string drop)
    {
        using var cb = GD.CreateCommandBuffer();
        Record(cb);
        var token = cb.CurrentRecording;

        // Whatever the others do, it can still be submitted
        using var other = GD.CreateCommandBuffer();
        Record(other);
        GD.Submit(other).Wait();
        GD.WaitForIdle();
        Assert.IsFalse(token.IsReleased);

        switch (drop)
        {
            case "Begin":
                cb.Begin();
                break;
            case "Reset":
                cb.Reset();
                break;
            default:
                cb.Dispose();
                break;
        }
        Assert.IsTrue(token.IsReleased);
    }

    [TestMethod]
    public void NeverEnded_IsReleasedWhenItIsLost()
    {
        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        var token = cb.CurrentRecording;
        Assert.IsFalse(token.IsReleased);
        GD.FailingCall = NativeCall.EndCommandBuffer;
        Assert.Throws<GraphicsException>(cb.End);
        Assert.IsTrue(token.IsReleased);

        cb.Begin();
        token = cb.CurrentRecording;
        cb.Reset();
        Assert.IsTrue(token.IsReleased);
    }

    [TestMethod]
    public void FailedReset_ReleasesTheRecording()
    {
        using var cb = GD.CreateCommandBuffer();
        Record(cb);
        var token = cb.CurrentRecording;
        GD.FailingCall = NativeCall.ResetCommandPool;
        cb.Reset();
        Assert.AreEqual(NativeCall.None, GD.FailingCall);
        Assert.IsTrue(token.IsReleased);
    }

    [TestMethod]
    public void SubmittedLate_IsReleasedAfterItsSubmission()
    {
        var gate = CreateGate();
        using var late = GD.CreateCommandBuffer();
        using var cb = GD.CreateCommandBuffer();
        Record(late);
        var token = late.CurrentRecording;

        // The recordings that began later end before
        for (var i = 0; i < 3; i++)
        {
            Record(cb);
            var other = cb.CurrentRecording;
            GD.Submit(cb).Wait();
            cb.Reset();
            Assert.IsTrue(other.IsReleased);
            Assert.IsFalse(token.IsReleased);
        }

        var submission = SubmitBehind(gate, 1, late);
        late.Reset();
        GD.Refresh();
        Assert.IsFalse(token.IsReleased, "The GPU has not executed it");
        gate.Signal(1);
        submission.Wait();
        Assert.IsTrue(token.IsReleased);
    }

    [TestMethod]
    [DataRow(CommandBufferBeginFlags.None)]
    [DataRow(CommandBufferBeginFlags.OneTime)]
    [DataRow(CommandBufferBeginFlags.Simultaneous)]
    public void Completed_IsKeptByItsCommandBuffer(CommandBufferBeginFlags flags)
    {
        using var cb = GD.CreateCommandBuffer();
        Record(cb, flags);
        var token = cb.CurrentRecording;
        for (var i = 0; i < (flags == CommandBufferBeginFlags.OneTime ? 1 : 3); i++)
        {
            GD.Submit(cb).Wait();
            Assert.IsFalse(token.IsReleased);
        }
        cb.Begin();
        Assert.IsTrue(token.IsReleased);
    }

    [TestMethod]
    public void SeveralSubmissions_AreAllCompleted()
    {
        var gate = CreateGate();
        using var cb = GD.CreateCommandBuffer();
        Record(cb, CommandBufferBeginFlags.Simultaneous);
        var token = cb.CurrentRecording;
        var submissions = Enumerable.Range(1, 3).Select(i => SubmitBehind(gate, (ulong)i, cb)).ToArray();
        cb.Begin();
        for (var i = 0; i < submissions.Length; i++)
        {
            Assert.IsFalse(token.IsReleased);
            gate.Signal((ulong)i + 1);
            submissions[i].Wait();
        }
        Assert.IsTrue(token.IsReleased);
    }

    [TestMethod]
    public void FailedSubmission_DoesNotReleaseTheRecording()
    {
        using var cb = GD.CreateCommandBuffer();
        Record(cb, CommandBufferBeginFlags.OneTime);
        var token = cb.CurrentRecording;
        GD.FailingCall = NativeCall.QueueSubmit;
        Assert.Throws<GraphicsException>(() => GD.Submit(cb));
        Assert.IsFalse(token.IsReleased);
        GD.Submit(cb).Wait();
        Assert.IsFalse(token.IsReleased);
        cb.Reset();
        Assert.IsTrue(token.IsReleased);
    }

    [TestMethod]
    public void Release_IsSeenAtTheNextRefreshOrSubmission()
    {
        using var cb = GD.CreateCommandBuffer();
        for (var i = 0; i < 2; i++)
        {
            Record(cb);
            var token = cb.CurrentRecording;
            var submission = GD.Submit(cb);
            cb.Reset();
            while (!submission.IsCompleted) Thread.Yield();
            Assert.IsFalse(token.IsReleased, "Only the driver knows that it is completed");
            if (i == 0)
            {
                GD.Refresh();
            }
            else
            {
                GD.Flush();
            }
            Assert.IsTrue(token.IsReleased);
        }
    }

    [TestMethod]
    public void ReleasedToken_IsNotTheOneOfTheNextRecording()
    {
        using var cb = GD.CreateCommandBuffer();
        Record(cb);
        var handle = cb.Handle;
        var first = cb.CurrentRecording;
        cb.Begin();
        Assert.AreEqual(handle, cb.Handle, "The native command buffer is reused");
        var second = cb.CurrentRecording;
        Assert.AreNotEqual(first, second);
        Assert.IsTrue(first.IsReleased);
        Assert.IsFalse(second.IsReleased);
    }

    [TestMethod]
    public void DisposedDevice_ReleasesThePendingRecordings()
    {
        var device = GD.Adapter.CreateDevice();
        var cb = device.CreateCommandBuffer();
        Record(cb);
        var token = cb.CurrentRecording;
        device.Submit(cb);
        cb.Dispose();
        Assert.IsFalse(token.IsReleased);
        device.Dispose();
        Assert.IsTrue(token.IsReleased);
    }

    [TestMethod]
    public void Token_DoesNotAllocate()
    {
        using var cb = GD.CreateCommandBuffer();
        var tokens = new RecordingToken[4];
        var releasedCount = 0;

        void Frame(int index)
        {
            cb.Begin();
            foreach (ref var token in tokens.AsSpan())
            {
                if (token.IsReleased) releasedCount++;
            }
            tokens[index % tokens.Length] = cb.CurrentRecording;
            cb.End();
            GD.Submit(cb).Wait();
        }

        for (var i = 0; i < 100; i++) Frame(i);
        releasedCount = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++) Frame(i);
        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.AreEqual(100 * tokens.Length, releasedCount);
    }

    // As a renderer that shares a buffer between its recordings: the CPU writes a place again as soon as its token is released. Some recordings are dropped, others are submitted late, or twice.
    [TestMethod]
    public void Places_AreWrittenAgainWhenTheirRecordingIsReleased()
    {
        const int placeCount = 12;
        const int recordingCount = 400;
        const uint placeSize = 1024;
        var places = GD.CreateBuffer(new BufferDescription(placeCount * placeSize, BufferUsage.VertexBuffer | BufferUsage.Dynamic));
        var results = GD.CreateBuffer(new BufferDescription(recordingCount * placeSize, BufferUsage.Staging));
        var tokens = new RecordingToken[placeCount];
        var waiting = new List<(CommandBuffer CommandBuffer, int Index)>();
        var submitted = new List<int>();
        var free = new Stack<CommandBuffer>(Enumerable.Range(0, 6).Select(_ => GD.CreateCommandBuffer()));
        var random = new Random(1234);
        var values = new uint[placeSize / sizeof(uint)];
        var reuseCount = 0;

        for (var i = 0; i < recordingCount; i++)
        {
            // One of the recordings goes at random, so that the others wait
            while (free.Count == 0 || (waiting.Count > 0 && random.Next(2) == 0)) SubmitOrDrop(random.Next(waiting.Count));

            int place;
            while ((place = Array.FindIndex(tokens, token => token.IsReleased)) < 0)
            {
                // A command buffer keeps its last recording until it is reset
                var isLast = waiting.Count == 0;
                if (!isLast) SubmitOrDrop(random.Next(waiting.Count));
                foreach (var commands in free) commands.Reset();
                GD.Refresh();
                if (!isLast) continue;
                GD.WaitForIdle();
                Assert.IsTrue(Array.TrueForAll(tokens, token => token.IsReleased), "Nothing uses the places any more");
            }
            if (tokens[place] != default) reuseCount++;

            // The memory that the GPU reads is written at once
            values.AsSpan().Fill((uint)i + 1);
            GD.UpdateBuffer(places, (uint)place * placeSize, values);
            var cb = free.Pop();
            cb.Begin();
            cb.CopyBuffer(places, (uint)place * placeSize, results, (uint)i * placeSize, placeSize);
            tokens[place] = cb.CurrentRecording;
            cb.End();
            waiting.Add((cb, i));
        }
        while (waiting.Count > 0) SubmitOrDrop(0);
        GD.WaitForIdle();

        Assert.IsTrue(submitted.Count is > recordingCount / 2 and < recordingCount, $"{submitted.Count} recordings are submitted");
        Assert.IsTrue(reuseCount > recordingCount / 2, $"{reuseCount} places are written again");
        var view = GD.Map<uint>(results, MapMode.Read);
        foreach (var index in submitted)
        {
            for (var j = 0; j < values.Length; j++) Assert.AreEqual((uint)index + 1, view[index * values.Length + j], $"Recording {index}");
        }
        GD.Unmap(results);

        void SubmitOrDrop(int index)
        {
            var (commands, recording) = waiting[index];
            waiting.RemoveAt(index);
            free.Push(commands);
            if (random.Next(4) == 0) return;
            GD.Submit(commands);
            submitted.Add(recording);
        }
    }

    [TestMethod]
    public void SeveralThreads_NeverSeeALiveRecordingAsReleased()
    {
        Parallel.For(0, 8, thread =>
        {
            var random = new Random(thread);
            using var cb = GD.CreateCommandBuffer();
            var released = new List<RecordingToken>();
            for (var i = 0; i < 500; i++)
            {
                // The native command buffers go from a thread to another, and any thread can complete the submission of another
                Record(cb);
                var token = cb.CurrentRecording;
                Assert.IsFalse(token.IsReleased);
                var submission = random.Next(3) == 0 ? default : GD.Submit(cb);
                Assert.IsFalse(token.IsReleased);
                cb.Reset();
                if (token.IsReleased) Assert.IsTrue(submission.IsCompleted);
                submission.Wait();

                // Another thread may be about to release it
                Assert.IsTrue(SpinWait.SpinUntil(() => token.IsReleased, TimeSpan.FromSeconds(10)));
                released.Add(token);
            }
            Assert.IsTrue(released.TrueForAll(token => token.IsReleased));
        });
    }
}
