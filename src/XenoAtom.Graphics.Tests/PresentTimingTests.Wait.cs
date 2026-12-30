// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Vk;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Tests;

// The wait for a present, which shares its identifier with the timings
public sealed partial class PresentTimingTests
{
    private const string Id = "VK_KHR_present_id";
    private const string Wait = "VK_KHR_present_wait";
    private const string Id2 = "VK_KHR_present_id2";
    private const string Wait2 = "VK_KHR_present_wait2";

    [TestMethod]
    [DataRow(new[] { Id, Wait, Id2, Wait2 }, true, 0, (int)PresentWaitKind.PresentWait2)]
    [DataRow(new[] { Id, Wait, Id2, Wait2 }, true, 317, (int)PresentWaitKind.PresentWait2)]
    [DataRow(new[] { Id, Wait, Id2, Wait2 }, true, 316, (int)PresentWaitKind.PresentWait)]
    [DataRow(new[] { Id, Wait, Id2, Wait2 }, false, 0, (int)PresentWaitKind.PresentWait)]
    [DataRow(new[] { Id, Wait, Wait2 }, true, 0, (int)PresentWaitKind.PresentWait)]
    [DataRow(new[] { Id2, Wait2 }, true, 316, (int)PresentWaitKind.None)]
    [DataRow(new[] { Wait }, true, 0, (int)PresentWaitKind.None)]
    [DataRow(new string[0], true, 0, (int)PresentWaitKind.None)]
    public void PresentWait_IsChosenFromTheExtensions(string[] deviceExtensions, bool hasSurfaceCapabilities, int layerPatch, int expected)
    {
        var instanceExtensions = new HashSet<string>();
        if (hasSurfaceCapabilities) instanceExtensions.Add("VK_KHR_get_surface_capabilities2");
        VkVersion? layerVersion = layerPatch == 0 ? null : new VkVersion(1, 4, layerPatch);
        Assert.AreEqual((PresentWaitKind)expected, GraphicsDevice.GetPresentWait(new HashSet<string>(deviceExtensions), instanceExtensions, layerVersion));
    }

    [TestMethod]
    public void CreateDevice_WithEnablePresentWait_NeverFailsWithoutExtensions()
    {
        var messages = new List<string>();
        using var manager = CreateDebugManager(messages);
        var adapter = manager.GetBestAdapter();

        using (var device = adapter.CreateDevice()) AssertHasNoPresentWait(device);
        using (var device = adapter.CreateDevice(new GraphicsDeviceOptions { OptionalFeatures = GraphicsFeatures.None, EnablePresentWait = true })) AssertHasNoPresentWait(device);
        using (var device = adapter.CreateDevice(new GraphicsDeviceOptions { EnablePresentWait = true, IgnoresPresentWait2 = true }))
        {
            Assert.AreNotEqual(PresentWaitKind.PresentWait2, device.PresentWait);
            Assert.IsFalse(device.EnabledExtensions.Contains(Wait2));
        }
        if (adapter.IsMoltenVK)
        {
            // Its wait does not follow the display
            using var device = adapter.CreateDevice(new GraphicsDeviceOptions { EnablePresentWait = true });
            AssertHasNoPresentWait(device);
        }
        Assert.AreEqual(0, messages.Count, string.Join('\n', messages));

        static void AssertHasNoPresentWait(GraphicsDevice device)
        {
            Assert.AreEqual(PresentWaitKind.None, device.PresentWait);
            foreach (var extension in new[] { Id, Wait, Id2, Wait2 }) Assert.IsFalse(device.EnabledExtensions.Contains(extension), extension);
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void TryWaitForPresent_SaysWhenAPresentDoesNotWaitAnyMore(bool ignoresPresentWait2, bool hasTimings)
    {
        var messages = new List<string>();
        using var manager = CreateDebugManager(messages);
        using var device = CreateDeviceWithPresentWait(manager, ignoresPresentWait2, hasTimings);
        using var swapchain = CreateWaitableSwapchain(device);
        using var commands = device.CreateCommandBuffer();
        var second = TimeSpan.FromSeconds(1);

        // Nothing was presented yet
        Assert.IsTrue(swapchain.TryWaitForPresent(0, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => swapchain.TryWaitForPresent(1, TimeSpan.Zero));

        RenderFrame(swapchain, commands);
        Assert.AreEqual(1UL, swapchain.LastPresentId);
        Assert.Throws<ArgumentOutOfRangeException>(() => swapchain.TryWaitForPresent(1, TimeSpan.FromTicks(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => swapchain.TryWaitForPresent(1, Timeout.InfiniteTimeSpan));
        Assert.Throws<ArgumentOutOfRangeException>(() => swapchain.TryWaitForPresent(2, TimeSpan.Zero));

        // The window system can keep the presents of a surface that is not shown, but a layer of macOS does not
        var isShown = swapchain.TryWaitForPresent(1, second);
        if (OperatingSystem.IsMacOS()) Assert.IsTrue(isShown);

        // A present that is kept by the window system
        device.NeverDisplaysPresents = true;
        Assert.IsFalse(swapchain.TryWaitForPresent(1, TimeSpan.Zero));
        var start = Stopwatch.GetTimestamp();
        Assert.IsFalse(swapchain.TryWaitForPresent(1, TimeSpan.FromMilliseconds(30)));
        Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(30), Stopwatch.GetElapsedTime(start));

        // The present of images that are replaced is never waited for, even before the first present of the new ones
        ResizeWindow(InitialWidth + 16, InitialHeight);
        swapchain.Resize(InitialWidth + 16, InitialHeight);
        Assert.IsTrue(swapchain.CanWaitForPresent);
        Assert.IsTrue(swapchain.TryWaitForPresent(1, second));
        RenderFrame(swapchain, commands);
        Assert.AreEqual(2UL, swapchain.LastPresentId);
        Assert.IsTrue(swapchain.TryWaitForPresent(1, second));
        Assert.IsFalse(swapchain.TryWaitForPresent(2, TimeSpan.Zero));
        device.NeverDisplaysPresents = false;

        // Nothing more will come from a surface that is out of date
        device.FailingCall = NativeCall.WaitForPresentOutOfDate;
        Assert.IsTrue(swapchain.TryWaitForPresent(2, TimeSpan.Zero));
        Assert.AreEqual(NativeCall.None, device.FailingCall);

        // There is no swapchain to wait with after a failure
        device.FailingCall = NativeCall.CreateSwapchain;
        Assert.Throws<GraphicsException>(() => swapchain.Resize(InitialWidth, InitialHeight));
        Assert.IsFalse(swapchain.CanWaitForPresent);
        Assert.IsTrue(swapchain.TryWaitForPresent(2, second));
        swapchain.Resize(InitialWidth, InitialHeight);

        for (var i = 0; i < 16; i++) RenderAndWait();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 16; i++) RenderAndWait();
        Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - before);

        swapchain.Dispose();
        Assert.IsFalse(swapchain.CanWaitForPresent);
        Assert.Throws<ObjectDisposedException>(() => swapchain.TryWaitForPresent(1, TimeSpan.Zero));
        Assert.AreEqual(0, messages.Count, string.Join('\n', messages));

        void RenderAndWait()
        {
            RenderFrame(swapchain, commands);
            swapchain.TryWaitForPresent(swapchain.LastPresentId, TimeSpan.FromMilliseconds(20));
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TryWaitForPresent_WithoutSupport(bool isEnabled)
    {
        var messages = new List<string>();
        using var manager = CreateDebugManager(messages);
        var adapter = manager.GetBestAdapter();
        if (isEnabled && !adapter.IsMoltenVK) Assert.Inconclusive("Needs MoltenVK, whose wait is not used.");
        using var device = adapter.CreateDevice(new GraphicsDeviceOptions { EnablePresentWait = isEnabled });
        using var swapchain = device.CreateSwapchain(new SwapchainDescription(CreateSource(device), InitialWidth, InitialHeight, null, syncToVerticalBlank: true));
        using var commands = device.CreateCommandBuffer();
        RenderFrame(swapchain, commands);
        Assert.IsFalse(swapchain.CanWaitForPresent);
        Assert.AreEqual(1UL, swapchain.LastPresentId);
        Assert.IsTrue(swapchain.TryWaitForPresent(1, TimeSpan.FromSeconds(1)));
        Assert.AreEqual(0, messages.Count, string.Join('\n', messages));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TryWaitForPresent_EndsWhenTheImagesAreReplaced(bool isDisposed)
    {
        var messages = new List<string>();
        using var manager = CreateDebugManager(messages);
        using var device = CreateDeviceWithPresentWait(manager);
        using var swapchain = CreateWaitableSwapchain(device);
        using var commands = device.CreateCommandBuffer();
        RenderFrame(swapchain, commands);

        device.NeverDisplaysPresents = true;
        using var isStarted = new ManualResetEventSlim();
        var wait = Task.Factory.StartNew(() =>
        {
            isStarted.Set();
            return swapchain.TryWaitForPresent(1, TimeSpan.FromMinutes(5));
        }, TaskCreationOptions.LongRunning);
        isStarted.Wait();
        Assert.IsFalse(wait.Wait(50));

        if (isDisposed) swapchain.Dispose();
        else swapchain.Resize(InitialWidth, InitialHeight);
        Assert.IsTrue(wait.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsTrue(wait.Result);
        Assert.AreEqual(0, messages.Count, string.Join('\n', messages));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TryWaitForPresent_FromAnotherThreadDuringTheFrames(bool ignoresPresentWait2)
    {
        var messages = new List<string>();
        using var manager = CreateDebugManager(messages);
        using var device = CreateDeviceWithPresentWait(manager, ignoresPresentWait2);
        using var swapchain = CreateWaitableSwapchain(device);
        using var commands = device.CreateCommandBuffer();

        var lastId = 0UL;
        var waiter = Task.Factory.StartNew(() =>
        {
            var count = 0;
            try
            {
                while (true)
                {
                    swapchain.TryWaitForPresent(Volatile.Read(ref lastId), TimeSpan.FromMilliseconds(20));
                    count++;
                }
            }
            catch (ObjectDisposedException)
            {
                return count;
            }
        }, TaskCreationOptions.LongRunning);

        for (var i = 0; i < 60; i++)
        {
            RenderFrame(swapchain, commands);
            Volatile.Write(ref lastId, swapchain.LastPresentId);
            if (i % 5 == 4) swapchain.Resize(InitialWidth, InitialHeight);
            if (i % 20 == 19) swapchain.SyncToVerticalBlank = !swapchain.SyncToVerticalBlank;
        }
        swapchain.Dispose();
        Assert.IsTrue(waiter.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsGreaterThan(0, waiter.Result);
        Assert.AreEqual(0, messages.Count, string.Join('\n', messages));
    }

    private static GraphicsDevice CreateDeviceWithPresentWait(GraphicsManager manager, bool ignoresPresentWait2 = false, bool hasTimings = false)
        => manager.GetBestAdapter().CreateDevice(new GraphicsDeviceOptions { EnablePresentWait = true, IgnoresPresentWait2 = ignoresPresentWait2, EnablePresentTiming = hasTimings });

    private SurfaceSwapchain CreateWaitableSwapchain(GraphicsDevice device)
    {
        var swapchain = device.CreateSwapchain(new SwapchainDescription(CreateSource(device), InitialWidth, InitialHeight, null, syncToVerticalBlank: true));
        TestContext?.WriteLine($"PresentWait={device.PresentWait}, CanWaitForPresent={swapchain.CanWaitForPresent}, TimingStage={swapchain.TimingStage}");
        if (swapchain.CanWaitForPresent) return swapchain;
        swapchain.Dispose();
        Assert.Inconclusive("The device or the surface cannot wait for a present.");
        return swapchain;
    }

    private static void RenderFrame(SurfaceSwapchain swapchain, CommandBuffer commands)
    {
        if (swapchain.Acquire() is not (SwapchainStatus.Success or SwapchainStatus.Suboptimal)) Assert.Fail("Acquire failed.");
        commands.Begin();
        commands.SetFramebuffer(swapchain.Framebuffer);
        commands.ClearColorTarget(0, RgbaFloat.CornflowerBlue);
        commands.End();
        var token = swapchain.Device.Submit(commands, swapchain);
        if (swapchain.Present() is not (SwapchainStatus.Success or SwapchainStatus.Suboptimal)) Assert.Fail("Present failed.");
        token.Wait();
    }
}
