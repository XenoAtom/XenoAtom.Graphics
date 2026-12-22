// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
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

    private void RequireExport(SemaphoreKind kind, ExternalSemaphoreHandleType handleType)
    {
        if (!GD.Adapter.GetExternalSemaphoreProperties(kind, handleType).IsExportable) Assert.Inconclusive($"{handleType} is not supported by the adapter.");
    }
}
