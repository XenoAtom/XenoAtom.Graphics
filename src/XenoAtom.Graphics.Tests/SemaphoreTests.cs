// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XenoAtom.Graphics.Tests;

[TestClass]
public class SemaphoreTests : GraphicsDeviceTestBase
{
    private static readonly TimeSpan LongTime = TimeSpan.FromSeconds(10);

    private static ExternalSemaphoreHandleType OpaqueType => OperatingSystem.IsWindows() ? ExternalSemaphoreHandleType.OpaqueWin32 : ExternalSemaphoreHandleType.OpaqueFd;

    [TestMethod]
    public void Timeline_SubmissionWaitsForSignalOfCpu()
    {
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline) { InitialValue = 3 });
        Assert.AreEqual(3ul, semaphore.Value);

        var token = GD.Submit(new SubmitDescription { WaitSemaphores = [new(semaphore, 5)], SignalSemaphores = [new(semaphore, 6)] });
        Assert.IsFalse(token.Wait(TimeSpan.FromMilliseconds(20)));
        Assert.IsFalse(semaphore.Wait(6, TimeSpan.Zero));

        semaphore.Signal(5);
        Assert.IsTrue(token.Wait(LongTime));
        Assert.IsTrue(semaphore.Wait(6, LongTime));
        Assert.AreEqual(6ul, semaphore.Value);
    }

    [TestMethod]
    public void Timeline_CompletedTokenMeansSignaled()
    {
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        for (var value = 1ul; value <= 100; value++)
        {
            GD.Submit(new SubmitDescription { SignalSemaphores = [new(semaphore, value)] }).Wait();
            Assert.AreEqual(value, semaphore.Value);
        }
    }

    [TestMethod]
    public void Timeline_ValueMustIncrease()
    {
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline) { InitialValue = 1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => semaphore.Signal(1));
        GD.Submit(new SubmitDescription { SignalSemaphores = [new(semaphore, 5)] });
        Assert.Throws<ArgumentOutOfRangeException>(() => semaphore.Signal(5));
        Assert.Throws<ArgumentOutOfRangeException>(() => GD.Submit(new SubmitDescription { SignalSemaphores = [new(semaphore, 4)] }));

        // The refused submission changes nothing
        GD.Submit(new SubmitDescription { SignalSemaphores = [new(semaphore, 6)] }).Wait();
        Assert.AreEqual(6ul, semaphore.Value);
    }

    [TestMethod]
    public void Binary_IsSignaledThenWaited()
    {
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary));
        for (var i = 0; i < 3; i++)
        {
            GD.Submit(new SubmitDescription { SignalSemaphores = [semaphore] });
            GD.Submit(new SubmitDescription { WaitSemaphores = [semaphore] });
        }
        GD.WaitForIdle();
        Assert.Throws<InvalidOperationException>(() => semaphore.Value);
        Assert.Throws<InvalidOperationException>(() => semaphore.Signal(1));
        Assert.Throws<InvalidOperationException>(() => semaphore.Wait(1, TimeSpan.Zero));
    }

    [TestMethod]
    public void Binary_InvalidUse_FailsAndChangesNothing()
    {
        var signaled = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary));
        var unsignaled = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary));
        var last = GD.Submit(new SubmitDescription { SignalSemaphores = [signaled] });

        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { WaitSemaphores = [signaled, unsignaled] }));
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { SignalSemaphores = [unsignaled, signaled] }));
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { SignalSemaphores = [unsignaled, unsignaled] }));

        var token = GD.Submit(new SubmitDescription { WaitSemaphores = [signaled], SignalSemaphores = [unsignaled] });
        Assert.AreEqual(last.Value + 1, token.Value);
        GD.Submit(new SubmitDescription { WaitSemaphores = [unsignaled] }).Wait();
    }

    [TestMethod]
    public void Submit_InvalidSemaphore_Fails()
    {
        using var other = GD.Adapter.CreateDevice();
        using var otherSemaphore = other.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        var disposed = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        disposed.Dispose();

        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { SignalSemaphores = [new(otherSemaphore, 1)] }));
        Assert.Throws<ObjectDisposedException>(() => GD.Submit(new SubmitDescription { SignalSemaphores = [new(disposed, 1)] }));
        Assert.Throws<ArgumentException>(() => GD.Submit(new SubmitDescription { SignalSemaphores = [default] }));
    }

    [TestMethod]
    public void Dispose_WhileSubmissionIsPending()
    {
        var gate = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary));
        var token = GD.Submit(new SubmitDescription { WaitSemaphores = [new(gate, 1)], SignalSemaphores = [semaphore] });
        semaphore.Dispose();
        gate.Signal(1);
        Assert.IsTrue(token.Wait(LongTime));
    }

    [TestMethod]
    public void Submit_DoesNotAllocate()
    {
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        var value = 0ul;
        for (var i = 0; i < 50; i++) Submit();

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 50; i++) Submit();
        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);

        void Submit()
        {
            GD.Submit(new SubmitDescription { WaitSemaphores = [new(semaphore, value)], SignalSemaphores = [new(semaphore, value + 1)] }).Wait();
            value++;
        }
    }

    [TestMethod]
    [DataRow(SemaphoreKind.Timeline)]
    [DataRow(SemaphoreKind.Binary)]
    public void OpaqueHandle_IsSharedWithAnotherDevice(SemaphoreKind kind)
    {
        RequireExport(kind, OpaqueType);
        using var other = GD.Adapter.CreateDevice();
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(kind) { ExportType = OpaqueType });
        using var imported = other.CreateSemaphore(new SemaphoreDescription(kind));
        var handle = semaphore.ExportHandle();
        imported.ImportHandle(OpaqueType, handle);
        NativeHandle.Close(handle);
        if (OperatingSystem.IsWindows()) Assert.Throws<InvalidOperationException>(() => semaphore.ExportHandle());

        for (var value = 1ul; value <= 3; value++)
        {
            GD.Submit(new SubmitDescription { SignalSemaphores = [new(semaphore, value)] });
            Assert.IsTrue(other.Submit(new SubmitDescription { WaitSemaphores = [new(imported, value)] }).Wait(LongTime));
            if (kind == SemaphoreKind.Timeline) Assert.AreEqual(value, imported.Value);
        }
        GD.WaitForIdle();
    }

    [TestMethod]
    public void SyncFile_IsGivenToAnotherDevice()
    {
        RequireExport(SemaphoreKind.Binary, ExternalSemaphoreHandleType.SyncFd);
        using var other = GD.Adapter.CreateDevice();
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary) { ExportType = ExternalSemaphoreHandleType.SyncFd });
        using var imported = other.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary));

        for (var i = 0; i < 3; i++)
        {
            Assert.Throws<InvalidOperationException>(() => semaphore.ExportHandle());
            GD.Submit(new SubmitDescription { SignalSemaphores = [semaphore] });
            var file = semaphore.ExportHandle();
            imported.ImportHandle(ExternalSemaphoreHandleType.SyncFd, file);
            NativeHandle.Close(file);
            Assert.IsTrue(other.Submit(new SubmitDescription { WaitSemaphores = [imported] }).Wait(LongTime));
        }

        // Already signaled
        imported.ImportHandle(ExternalSemaphoreHandleType.SyncFd, -1);
        Assert.IsTrue(other.Submit(new SubmitDescription { WaitSemaphores = [imported] }).Wait(LongTime));
        Assert.Throws<GraphicsException>(() => other.Submit(new SubmitDescription { WaitSemaphores = [imported] }));
        GD.WaitForIdle();
    }

    [TestMethod]
    public void SyncFile_CannotBeExportedBeforeItsWaitsAreSubmitted()
    {
        RequireExport(SemaphoreKind.Binary, ExternalSemaphoreHandleType.SyncFd);
        var gate = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary) { ExportType = ExternalSemaphoreHandleType.SyncFd });
        GD.Submit(new SubmitDescription { WaitSemaphores = [new(gate, 1)] });
        GD.Submit(new SubmitDescription { SignalSemaphores = [semaphore] });
        Assert.Throws<InvalidOperationException>(() => semaphore.ExportHandle());

        gate.Signal(1);
        NativeHandle.Close(semaphore.ExportHandle());
        GD.WaitForIdle();
    }

    [TestMethod]
    public void Handle_InvalidUse_Fails()
    {
        var timeline = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        Assert.Throws<InvalidOperationException>(() => timeline.ExportHandle());

        var missing = OperatingSystem.IsWindows() ? ExternalSemaphoreHandleType.OpaqueFd : ExternalSemaphoreHandleType.OpaqueWin32;
        Assert.Throws<GraphicsException>(() => timeline.ImportHandle(missing, 0));
        Assert.Throws<GraphicsException>(() => GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary) { ExportType = missing }));

        if (!GD.Adapter.GetExternalSemaphoreProperties(SemaphoreKind.Binary, ExternalSemaphoreHandleType.SyncFd).IsImportable) return;
        Assert.Throws<InvalidOperationException>(() => timeline.ImportHandle(ExternalSemaphoreHandleType.SyncFd, -1));
        Assert.Throws<GraphicsException>(() => GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline) { ExportType = ExternalSemaphoreHandleType.SyncFd }));
    }

    [TestMethod]
    public void Timeline_CpuSignalIsBelowEachPendingOne()
    {
        var gate = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        GD.Submit(new SubmitDescription { WaitSemaphores = [new(gate, 1)], SignalSemaphores = [new(semaphore, 5)] });
        GD.Submit(new SubmitDescription { SignalSemaphores = [new(semaphore, 10)] });
        Assert.Throws<ArgumentOutOfRangeException>(() => semaphore.Signal(7));
        Assert.Throws<ArgumentOutOfRangeException>(() => semaphore.Signal(5));
        semaphore.Signal(4);

        gate.Signal(1);
        Assert.IsTrue(semaphore.Wait(10, LongTime));
        semaphore.Signal(11);
        Assert.AreEqual(11ul, semaphore.Value);
    }

    [TestMethod]
    public void Submit_InvalidSignals_FailsAndChangesNothing()
    {
        var timeline = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));

        // The signal comes after the wait of the same submission
        Assert.Throws<ArgumentOutOfRangeException>(() => GD.Submit(new SubmitDescription { WaitSemaphores = [new(timeline, 5)], SignalSemaphores = [new(timeline, 4)] }));

        // The signals of a submission have no order
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { SignalSemaphores = [new(timeline, 1), new(timeline, 2)] }));

        var maximum = GD.Adapter.MaxTimelineValueDifference;
        if (maximum < ulong.MaxValue)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => timeline.Signal(maximum + 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => GD.Submit(new SubmitDescription { WaitSemaphores = [new(timeline, maximum + 1)] }));
            Assert.Throws<ArgumentOutOfRangeException>(() => GD.Submit(new SubmitDescription { SignalSemaphores = [new(timeline, maximum + 1)] }));
        }

        GD.Submit(new SubmitDescription { SignalSemaphores = [new(timeline, 1)] }).Wait();
        timeline.Signal(2);
        Assert.AreEqual(2ul, timeline.Value);
    }

    [TestMethod]
    public void Timeline_DistanceBetweenValuesIsLimited()
    {
        // A small limit, that each driver supports
        var maximum = GD.Adapter.MaxTimelineValueDifference;
        GD.Adapter.MaxTimelineValueDifference = 100;
        try
        {
            // A value that is passed since a long time
            var gate = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
            var timeline = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline) { InitialValue = 1000 });
            Assert.IsTrue(GD.Submit(new SubmitDescription { WaitSemaphores = [new(timeline, 0)] }).Wait(LongTime));

            // From a pending wait, and not only from the current value
            var token = GD.Submit(new SubmitDescription { WaitSemaphores = [new(gate, 1), new(timeline, 1000)] });
            timeline.Signal(1050);
            Assert.Throws<ArgumentOutOfRangeException>(() => timeline.Signal(1101));
            Assert.Throws<ArgumentOutOfRangeException>(() => GD.Submit(new SubmitDescription { SignalSemaphores = [new(timeline, 1101)] }));
            Assert.Throws<ArgumentOutOfRangeException>(() => GD.Submit(new SubmitDescription { WaitSemaphores = [new(timeline, 1100), new(timeline, 1101)] }));
            timeline.Signal(1060);

            gate.Signal(1);
            Assert.IsTrue(token.Wait(LongTime));
            GD.Submit(new SubmitDescription { SignalSemaphores = [new(timeline, 1160)] }).Wait();
            Assert.AreEqual(1160ul, timeline.Value);
        }
        finally
        {
            GD.Adapter.MaxTimelineValueDifference = maximum;
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Binary_WaitIsRefusedUntilTheCpuSignals(bool signalsGate)
    {
        var gate = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        var binary = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary));
        if (signalsGate)
        {
            // The signal of the same submission comes too late for its wait
            GD.Submit(new SubmitDescription { WaitSemaphores = [new(gate, 5)], SignalSemaphores = [new(gate, 6), binary] });
        }
        else
        {
            GD.Submit(new SubmitDescription { WaitSemaphores = [new(gate, 5)] });
            GD.Submit(new SubmitDescription { SignalSemaphores = [binary] });
            GD.Submit(new SubmitDescription { SignalSemaphores = [new(gate, 6)] });
        }
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { WaitSemaphores = [binary] }));

        gate.Signal(5);
        Assert.IsTrue(GD.Submit(new SubmitDescription { WaitSemaphores = [binary] }).Wait(LongTime));
        Assert.AreEqual(6ul, gate.Value);
    }

    [TestMethod]
    public void Dispose_WhileAThreadWaits()
    {
        var gate = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        GD.Submit(new SubmitDescription { WaitSemaphores = [new(gate, 1)], SignalSemaphores = [new(semaphore, 1)] });

        var wait = Task.Run(() => semaphore.Wait(1, LongTime));
        Assert.IsTrue(SpinWait.SpinUntil(() => semaphore.HostWaitCount == 1, LongTime));
        semaphore.Dispose();
        gate.Signal(1);
        GD.WaitForIdle();
        Assert.IsTrue(wait.Result);
        Assert.Throws<ObjectDisposedException>(() => semaphore.Wait(1, TimeSpan.Zero));
    }

    [TestMethod]
    public void SyncFile_IsImportedOnlyInAnUnsignaledSemaphore()
    {
        if (!GD.Adapter.GetExternalSemaphoreProperties(SemaphoreKind.Binary, ExternalSemaphoreHandleType.SyncFd).IsImportable) Assert.Inconclusive("Sync files are not supported by the adapter.");
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary));
        GD.Submit(new SubmitDescription { SignalSemaphores = [semaphore] }).Wait();
        Assert.Throws<InvalidOperationException>(() => semaphore.ImportHandle(ExternalSemaphoreHandleType.SyncFd, -1));
        GD.Submit(new SubmitDescription { WaitSemaphores = [semaphore] }).Wait();
        semaphore.ImportHandle(ExternalSemaphoreHandleType.SyncFd, -1);
        Assert.Throws<InvalidOperationException>(() => semaphore.ImportHandle(ExternalSemaphoreHandleType.SyncFd, -1));
        GD.Submit(new SubmitDescription { WaitSemaphores = [semaphore] }).Wait();

        // The permanent signal can be used again
        GD.Submit(new SubmitDescription { SignalSemaphores = [semaphore] });
        GD.Submit(new SubmitDescription { WaitSemaphores = [semaphore] }).Wait();

        if (!GD.Adapter.GetExternalSemaphoreProperties(SemaphoreKind.Binary, OpaqueType).IsExportable) return;
        var shared = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary) { ExportType = OpaqueType });
        NativeHandle.Close(shared.ExportHandle());
        Assert.Throws<InvalidOperationException>(() => shared.ImportHandle(ExternalSemaphoreHandleType.SyncFd, -1));
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { SignalSemaphores = [shared, shared] }));
    }

    [TestMethod]
    public void OpaqueHandle_ReplacesAnotherTimeline()
    {
        RequireExport(SemaphoreKind.Timeline, OpaqueType);

        // Without the validation layer: it does not see that the import replaces the values too, and reports the signal of a lower one
        using var manager = GraphicsManager.Create(new GraphicsManagerOptions(false));
        using var device = manager.GetBestAdapter().CreateDevice();
        using var other = device.Adapter.CreateDevice();
        using var source = other.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline) { ExportType = OpaqueType, InitialValue = 2 });
        using var semaphore = device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline) { ExportType = OpaqueType });
        device.Submit(new SubmitDescription { SignalSemaphores = [new(semaphore, 100)] }).Wait();

        var handle = source.ExportHandle();
        var wait = Task.Run(() => semaphore.Wait(101, TimeSpan.FromMilliseconds(200)));
        while (!wait.IsCompleted)
        {
            try
            {
                semaphore.ImportHandle(OpaqueType, handle);
                break;
            }
            catch (InvalidOperationException)
            {
                // Not while a thread waits for the previous one
                Thread.Sleep(5);
            }
        }
        wait.Wait();
        if (semaphore.Value != 2) semaphore.ImportHandle(OpaqueType, handle);
        NativeHandle.Close(handle);

        // The values of the previous one are forgotten
        Assert.AreEqual(2ul, semaphore.Value);
        device.Submit(new SubmitDescription { SignalSemaphores = [new(semaphore, 3)] }).Wait();
        Assert.AreEqual(3ul, source.Value);
        Assert.Throws<InvalidOperationException>(() => semaphore.ExportHandle());
    }

    [TestMethod]
    public void Timeline_CpuCannotRaceWithThePendingSignal()
    {
        var gate = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        for (var i = 0; i < 20; i++)
        {
            // The wait that follows does not hold the signal. The GPU has executed it or not when the CPU signals.
            using var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
            GD.Submit(new SubmitDescription { SignalSemaphores = [new(semaphore, 5)] });
            GD.Submit(new SubmitDescription { WaitSemaphores = [new(gate, (ulong)i + 1)] });
            try
            {
                semaphore.Signal(4);
                Assert.Fail("The signal must be refused.");
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentOutOfRangeException)
            {
            }
            gate.Signal((ulong)i + 1);
        }
        GD.WaitForIdle();
    }

    [TestMethod]
    public void SharedBinary_WaitIsRefusedUntilTheCpuSignals()
    {
        RequireExport(SemaphoreKind.Binary, OpaqueType);
        var gate = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        var binary = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary) { ExportType = OpaqueType });
        NativeHandle.Close(binary.ExportHandle());
        GD.Submit(new SubmitDescription { WaitSemaphores = [new(gate, 1)], SignalSemaphores = [binary] });
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { WaitSemaphores = [binary] }));
        gate.Signal(1);
        Assert.IsTrue(GD.Submit(new SubmitDescription { WaitSemaphores = [binary] }).Wait(LongTime));
    }

    [TestMethod]
    public void ExportHandle_IsRefusedWhileAThreadWaits()
    {
        RequireExport(SemaphoreKind.Timeline, OpaqueType);
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline) { ExportType = OpaqueType });
        var wait = Task.Run(() => semaphore.Wait(1, LongTime));
        Assert.IsTrue(SpinWait.SpinUntil(() => semaphore.HostWaitCount == 1, LongTime));
        Assert.Throws<InvalidOperationException>(() => semaphore.ExportHandle());
        semaphore.Signal(1);
        Assert.IsTrue(wait.Result);
        NativeHandle.Close(semaphore.ExportHandle());
    }

    [TestMethod]
    public void OpaqueHandle_IsNotExportedWithAnImportedSyncFile()
    {
        RequireExport(SemaphoreKind.Binary, OpaqueType);
        RequireExport(SemaphoreKind.Binary, ExternalSemaphoreHandleType.SyncFd);
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary) { ExportType = OpaqueType });
        semaphore.ImportHandle(ExternalSemaphoreHandleType.SyncFd, -1);
        Assert.Throws<InvalidOperationException>(() => semaphore.ExportHandle());
        GD.Submit(new SubmitDescription { WaitSemaphores = [semaphore] }).Wait();
        NativeHandle.Close(semaphore.ExportHandle());
    }

    private void RequireExport(SemaphoreKind kind, ExternalSemaphoreHandleType handleType)
    {
        if (!GD.Adapter.GetExternalSemaphoreProperties(kind, handleType).IsExportable) Assert.Inconclusive($"{handleType} is not supported by the adapter.");
    }
}
