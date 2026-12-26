// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Vk;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Tests;

[TestClass]
public sealed partial class PresentTimingTests
{
    private const int InitialWidth = 128;
    private const int InitialHeight = 96;

    private IntPtr _window;
    private nint _layer;

    public TestContext? TestContext { get; set; }

    [TestCleanup]
    public void DestroyWindow()
    {
        if (_window != 0) DestroyWindow(_window);
        if (_layer != 0) objc_release(_layer);
    }

    [TestMethod]
    public void SelectStage_PrefersVisibleThenScanoutAndRejectsNonDisplayStages()
    {
        var (visible, visibleVk) = PresentTimingClock.SelectStage(
            VK_PRESENT_STAGE_QUEUE_OPERATIONS_END_BIT_EXT
            | VK_PRESENT_STAGE_REQUEST_DEQUEUED_BIT_EXT
            | VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_OUT_BIT_EXT
            | VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_VISIBLE_BIT_EXT);
        Assert.AreEqual(PresentStage.FirstPixelVisible, visible);
        Assert.AreEqual(VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_VISIBLE_BIT_EXT, visibleVk);

        var (scanout, scanoutVk) = PresentTimingClock.SelectStage(
            VK_PRESENT_STAGE_QUEUE_OPERATIONS_END_BIT_EXT
            | VK_PRESENT_STAGE_REQUEST_DEQUEUED_BIT_EXT
            | VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_OUT_BIT_EXT);
        Assert.AreEqual(PresentStage.FirstPixelOut, scanout);
        Assert.AreEqual(VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_OUT_BIT_EXT, scanoutVk);

        var (none, noneVk) = PresentTimingClock.SelectStage(
            VK_PRESENT_STAGE_QUEUE_OPERATIONS_END_BIT_EXT
            | VK_PRESENT_STAGE_REQUEST_DEQUEUED_BIT_EXT);
        Assert.AreEqual(PresentStage.None, none);
        Assert.AreEqual(default(VkPresentStageFlagsEXT), noneVk);

        Assert.AreEqual(PresentStage.None, PresentTimingClock.MapDisplayStage(VK_PRESENT_STAGE_QUEUE_OPERATIONS_END_BIT_EXT));
        Assert.AreEqual(PresentStage.None, PresentTimingClock.MapDisplayStage(VK_PRESENT_STAGE_REQUEST_DEQUEUED_BIT_EXT));
        Assert.AreEqual(PresentStage.FirstPixelOut, PresentTimingClock.MapDisplayStage(VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_OUT_BIT_EXT));
        Assert.AreEqual(PresentStage.FirstPixelVisible, PresentTimingClock.MapDisplayStage(VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_VISIBLE_BIT_EXT));
    }

    [TestMethod]
    public void SelectTimeDomain_ChoosesConvertibleDomainPerPlatform()
    {
        ReadOnlySpan<VkTimeDomainKHR> linuxDomains = [VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT, VK_TIME_DOMAIN_SWAPCHAIN_LOCAL_EXT, VK_TIME_DOMAIN_CLOCK_MONOTONIC_KHR];
        ReadOnlySpan<ulong> linuxIds = [10, 20, 30];
        ReadOnlySpan<VkTimeDomainKHR> linuxCalibrateable = [VK_TIME_DOMAIN_CLOCK_MONOTONIC_KHR, VK_TIME_DOMAIN_SWAPCHAIN_LOCAL_EXT, VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT];

        // Linux prefers direct CLOCK_MONOTONIC_KHR.
        Assert.IsTrue(PresentTimingClock.TrySelectTimeDomain(PresentTimingPlatform.Linux, linuxDomains, linuxIds, linuxCalibrateable, out var domain, out var domainId));
        Assert.AreEqual(VK_TIME_DOMAIN_CLOCK_MONOTONIC_KHR, domain);
        Assert.AreEqual(30UL, domainId);

        // Linux falls back to calibrateable swapchain-local when monotonic is absent.
        Assert.IsTrue(PresentTimingClock.TrySelectTimeDomain(
            PresentTimingPlatform.Linux,
            [VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT, VK_TIME_DOMAIN_SWAPCHAIN_LOCAL_EXT],
            [11, 22],
            linuxCalibrateable,
            out domain,
            out domainId));
        Assert.AreEqual(VK_TIME_DOMAIN_SWAPCHAIN_LOCAL_EXT, domain);
        Assert.AreEqual(22UL, domainId);

        // Windows prefers calibrateable SWAPCHAIN_LOCAL_EXT over PRESENT_STAGE_LOCAL_EXT and QPC.
        ReadOnlySpan<VkTimeDomainKHR> winDomains = [VK_TIME_DOMAIN_QUERY_PERFORMANCE_COUNTER_KHR, VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT, VK_TIME_DOMAIN_SWAPCHAIN_LOCAL_EXT];
        ReadOnlySpan<ulong> winIds = [100, 200, 300];
        ReadOnlySpan<VkTimeDomainKHR> winCalibrateable = [VK_TIME_DOMAIN_QUERY_PERFORMANCE_COUNTER_KHR, VK_TIME_DOMAIN_SWAPCHAIN_LOCAL_EXT, VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT];
        Assert.IsTrue(PresentTimingClock.TrySelectTimeDomain(PresentTimingPlatform.Windows, winDomains, winIds, winCalibrateable, out domain, out domainId));
        Assert.AreEqual(VK_TIME_DOMAIN_SWAPCHAIN_LOCAL_EXT, domain);
        Assert.AreEqual(300UL, domainId);

        // Windows falls back to PRESENT_STAGE_LOCAL_EXT when SWAPCHAIN_LOCAL_EXT is not calibrateable.
        Assert.IsTrue(PresentTimingClock.TrySelectTimeDomain(
            PresentTimingPlatform.Windows,
            winDomains,
            winIds,
            [VK_TIME_DOMAIN_QUERY_PERFORMANCE_COUNTER_KHR, VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT],
            out domain,
            out domainId));
        Assert.AreEqual(VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT, domain);
        Assert.AreEqual(200UL, domainId);

        // Windows falls back to QPC if local domains are not calibrateable.
        Assert.IsTrue(PresentTimingClock.TrySelectTimeDomain(
            PresentTimingPlatform.Windows,
            winDomains,
            winIds,
            [],
            out domain,
            out domainId));
        Assert.AreEqual(VK_TIME_DOMAIN_QUERY_PERFORMANCE_COUNTER_KHR, domain);
        Assert.AreEqual(100UL, domainId);

        // Uncalibrateable local domain alone cannot be converted.
        Assert.IsFalse(PresentTimingClock.TrySelectTimeDomain(
            PresentTimingPlatform.Windows,
            [VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT, VK_TIME_DOMAIN_DEVICE_KHR],
            [1, 2],
            [VK_TIME_DOMAIN_DEVICE_KHR],
            out _,
            out _));

        // macOS does not equate CLOCK_MONOTONIC with Stopwatch (CLOCK_UPTIME_RAW).
        Assert.IsFalse(PresentTimingClock.TrySelectTimeDomain(
            PresentTimingPlatform.MacOS,
            linuxDomains,
            linuxIds,
            linuxCalibrateable,
            out _,
            out _));
    }

    [TestMethod]
    public void ClockConversion_ConvertsDirectAndCalibratedTimestampsWithoutOverflow()
    {
        const long OneGHz = 1_000_000_000L;
        const long TenMHz = 10_000_000L;

        // Direct 1 GHz (Linux CLOCK_MONOTONIC / macOS mach_absolute_time) is 1:1.
        Assert.IsTrue(PresentTimingClock.TryConvertDirectNanosecondsToStopwatch(123_456_789_012UL, OneGHz, out var ts));
        Assert.AreEqual(123_456_789_012L, ts);

        // Direct Windows QPC 10 MHz (100 ns/tick) rounds half away from zero.
        Assert.IsTrue(PresentTimingClock.TryConvertDirectNanosecondsToStopwatch(1_500_000_050UL, TenMHz, out ts));
        Assert.AreEqual(15_000_001L, ts);

        // Missing (zero) or overflowing direct values are rejected.
        Assert.IsFalse(PresentTimingClock.TryConvertDirectNanosecondsToStopwatch(0UL, OneGHz, out _));
        Assert.IsFalse(PresentTimingClock.TryConvertDirectNanosecondsToStopwatch((ulong)long.MaxValue + 1UL, OneGHz, out _));
        Assert.IsFalse(PresentTimingClock.TryConvertDirectNanosecondsToStopwatch(1000UL, 0L, out _));

        // Calibrated domain on 1 GHz: sample 16.666 ms before calibration.
        Assert.IsTrue(PresentTimingClock.TryConvertCalibratedNanosecondsToStopwatch(
            sampleDomainNanoseconds: 500_000_000_000UL - 16_666_667UL,
            calibratedHostTicks: 900_000_000_000UL,
            calibratedDomainNanoseconds: 500_000_000_000UL,
            stopwatchFrequency: OneGHz,
            out ts));
        Assert.AreEqual(900_000_000_000L - 16_666_667L, ts);

        // Calibrated domain on Windows 10 MHz: sample 16.666650 ms before calibration.
        Assert.IsTrue(PresentTimingClock.TryConvertCalibratedNanosecondsToStopwatch(
            sampleDomainNanoseconds: 8_000_000_000_000UL - 16_666_650UL,
            calibratedHostTicks: 42_000_000_000UL,
            calibratedDomainNanoseconds: 8_000_000_000_000UL,
            stopwatchFrequency: TenMHz,
            out ts));
        Assert.AreEqual(42_000_000_000L - 166_667L, ts);

        // Calibrated domain with sample after calibration and huge epoch offset.
        Assert.IsTrue(PresentTimingClock.TryConvertCalibratedNanosecondsToStopwatch(
            sampleDomainNanoseconds: (ulong)long.MaxValue + 1_000_000_000UL,
            calibratedHostTicks: 50_000_000UL,
            calibratedDomainNanoseconds: (ulong)long.MaxValue,
            stopwatchFrequency: TenMHz,
            out ts));
        Assert.AreEqual(60_000_000L, ts);

        // Calibrated domain rejects zero sample, zero calibration, negative result, or overflow.
        Assert.IsFalse(PresentTimingClock.TryConvertCalibratedNanosecondsToStopwatch(0UL, 1000UL, 1000UL, OneGHz, out _));
        Assert.IsFalse(PresentTimingClock.TryConvertCalibratedNanosecondsToStopwatch(1000UL, 0UL, 1000UL, OneGHz, out _));
        Assert.IsFalse(PresentTimingClock.TryConvertCalibratedNanosecondsToStopwatch(1000UL, 1000UL, 0UL, OneGHz, out _));
        Assert.IsFalse(PresentTimingClock.TryConvertCalibratedNanosecondsToStopwatch(10UL, 100UL, 1000UL, OneGHz, out _));
        Assert.IsFalse(PresentTimingClock.TryConvertCalibratedNanosecondsToStopwatch(ulong.MaxValue, (ulong)long.MaxValue, 1UL, OneGHz, out _));
    }

    [TestMethod]
    public void ReconstructGooglePresentId_Handles32BitWrapAround()
    {
        Assert.AreEqual(42UL, PresentTimingClock.ReconstructGooglePresentId(42u, 100UL));
        Assert.AreEqual(0x1_0000_0005UL, PresentTimingClock.ReconstructGooglePresentId(5u, 0x1_0000_0006UL));
        Assert.AreEqual(0x0_FFFF_FFFEUL, PresentTimingClock.ReconstructGooglePresentId(0xFFFF_FFFEu, 0x1_0000_0003UL));
    }

    [TestMethod]
    public void RingBuffer_OverwritesOldestAndDrainsInOrder()
    {
        var buffer = new PresentTimingRingBuffer(3);
        Span<PresentTiming> output = stackalloc PresentTiming[4];

        Assert.AreEqual(0, buffer.Drain(output));
        buffer.Push(new PresentTiming(1, 100, PresentStage.FirstPixelVisible));
        buffer.Push(new PresentTiming(2, 200, PresentStage.FirstPixelVisible));
        buffer.Push(new PresentTiming(3, 300, PresentStage.FirstPixelVisible));
        buffer.Push(new PresentTiming(4, 400, PresentStage.FirstPixelVisible));

        // Empty destination leaves unread items intact.
        Assert.AreEqual(0, buffer.Drain(Span<PresentTiming>.Empty));
        Assert.AreEqual(3, buffer.Count);

        // Partial read returns oldest remaining first (2, 3), then (4).
        Assert.AreEqual(2, buffer.Drain(output[..2]));
        Assert.AreEqual(new PresentTiming(2, 200, PresentStage.FirstPixelVisible), output[0]);
        Assert.AreEqual(new PresentTiming(3, 300, PresentStage.FirstPixelVisible), output[1]);

        Assert.AreEqual(1, buffer.Drain(output));
        Assert.AreEqual(new PresentTiming(4, 400, PresentStage.FirstPixelVisible), output[0]);
        Assert.AreEqual(0, buffer.Drain(output));

        // Cross-resize out-of-order arrivals stay sorted while buffered, and stale IDs after drain are dropped.
        buffer.Push(new PresentTiming(11, 1100, PresentStage.FirstPixelVisible));
        buffer.Push(new PresentTiming(10, 1000, PresentStage.FirstPixelVisible));
        buffer.Push(new PresentTiming(14, 1400, PresentStage.FirstPixelVisible));
        buffer.Push(new PresentTiming(9, 900, PresentStage.FirstPixelVisible)); // full -> older than head, dropped
        buffer.Push(new PresentTiming(12, 1200, PresentStage.FirstPixelVisible)); // full -> evicts oldest (10), yields [11, 12, 14]
        buffer.Push(new PresentTiming(11, 1100, PresentStage.FirstPixelVisible)); // duplicate -> ignored
        Assert.AreEqual(3, buffer.Drain(output));
        Assert.AreEqual(11UL, output[0].PresentId);
        Assert.AreEqual(12UL, output[1].PresentId);
        Assert.AreEqual(14UL, output[2].PresentId);

        // Late sample older than the last drained ID (14) is dropped.
        buffer.Push(new PresentTiming(10, 1000, PresentStage.FirstPixelVisible));
        Assert.AreEqual(0, buffer.Drain(output));
    }

    [TestMethod]
    [DataRow(0, true)]
    [DataRow(309, false)]
    [DataRow(334, false)]
    [DataRow(335, true)]
    [DataRow(370, true)]
    public void PresentTimingExt_RequiresValidationLayerWithExtensionSupport(int layerPatch, bool expected)
    {
        VkVersion? layerVersion = layerPatch == 0 ? null : new VkVersion(1, 4, layerPatch);
        Assert.AreEqual(expected, GraphicsDevice.IsPresentTimingExtCompatibleWithValidationLayer(layerVersion));
    }

    [TestMethod]
    public void CreateDevice_WithEnablePresentTiming_NeverFailsWithoutExtensions()
    {
        var messages = new List<string>();
        using var manager = CreateDebugManager(messages);
        var adapter = manager.GetBestAdapter();

        // Default options leave present timing disabled.
        using (var defaultDevice = adapter.CreateDevice())
        {
            Assert.IsFalse(defaultDevice.HasPresentTimingExt);
            Assert.IsFalse(defaultDevice.HasGoogleDisplayTiming);
            Assert.IsFalse(defaultDevice.EnabledExtensions.Contains("VK_EXT_present_timing"));
            Assert.IsFalse(defaultDevice.EnabledExtensions.Contains("VK_KHR_present_id2"));
            Assert.IsFalse(defaultDevice.EnabledExtensions.Contains("VK_GOOGLE_display_timing"));
        }

        // Opting in succeeds even when the adapter lacks timing extensions, both with and without Presentation.
        using (var enabledDevice = adapter.CreateDevice(new GraphicsDeviceOptions { EnablePresentTiming = true }))
        {
            TestContext?.WriteLine($"Adapter: {adapter.DeviceName}, HasPresentTimingExt={enabledDevice.HasPresentTimingExt}, HasGoogleDisplayTiming={enabledDevice.HasGoogleDisplayTiming}");
        }

        using (var noPresentationDevice = adapter.CreateDevice(new GraphicsDeviceOptions
               {
                   OptionalFeatures = GraphicsFeatures.None,
                   EnablePresentTiming = true
               }))
        {
            Assert.IsFalse(noPresentationDevice.HasPresentTimingExt);
            Assert.IsFalse(noPresentationDevice.HasGoogleDisplayTiming);
        }

        Assert.AreEqual(0, messages.Count, string.Join('\n', messages));
    }

    [TestMethod]
    public void SurfaceSwapchain_PresentTiming_TracksPresentIdAndDoesNotAllocateInSteadyState()
    {
        var messages = new List<string>();
        using var manager = CreateDebugManager(messages);
        using var device = manager.GetBestAdapter().CreateDevice(new GraphicsDeviceOptions { EnablePresentTiming = true });
        var source = CreateSource(device);
        using var swapchain = device.CreateSwapchain(new SwapchainDescription(source, InitialWidth, InitialHeight, null, syncToVerticalBlank: true));
        using var commands = device.CreateCommandBuffer();

        TestContext?.WriteLine($"TimingStage={swapchain.TimingStage}, HasExt={device.HasPresentTimingExt}, HasGoogle={device.HasGoogleDisplayTiming}");
        Assert.AreEqual(0UL, swapchain.LastPresentId);
        Span<PresentTiming> timings = stackalloc PresentTiming[16];
        Assert.AreEqual(0, swapchain.ReadPresentTimings(timings));

        void RenderOneFrame()
        {
            var acquireStatus = swapchain.Acquire();
            Assert.IsTrue(acquireStatus is SwapchainStatus.Success or SwapchainStatus.Suboptimal, $"Acquire returned {acquireStatus}.");
            commands.Begin();
            commands.SetFramebuffer(swapchain.Framebuffer);
            commands.ClearColorTarget(0, RgbaFloat.CornflowerBlue);
            commands.End();
            var token = device.Submit(commands, swapchain);
            var presentStatus = swapchain.Present();
            Assert.IsTrue(presentStatus is SwapchainStatus.Success or SwapchainStatus.Suboptimal, $"Present returned {presentStatus}.");
            token.Wait();
        }

        // First two presents advance LastPresentId monotonically.
        RenderOneFrame();
        Assert.AreEqual(1UL, swapchain.LastPresentId);
        RenderOneFrame();
        Assert.AreEqual(2UL, swapchain.LastPresentId);

        // Failed present does not advance LastPresentId; retry advances it once.
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Acquire());
        commands.Begin();
        commands.SetFramebuffer(swapchain.Framebuffer);
        commands.ClearColorTarget(0, RgbaFloat.Red);
        commands.End();
        var failedToken = device.Submit(commands, swapchain);
        device.FailingCall = NativeCall.QueuePresent;
        Assert.Throws<GraphicsException>(() => swapchain.Present());
        Assert.AreEqual(2UL, swapchain.LastPresentId);
        Assert.AreEqual(SwapchainStatus.Success, swapchain.Present());
        Assert.AreEqual(3UL, swapchain.LastPresentId);
        failedToken.Wait();

        // Resizing keeps LastPresentId monotonic.
        ResizeWindow(InitialWidth + 16, InitialHeight);
        swapchain.Resize(InitialWidth + 16, InitialHeight);
        RenderOneFrame();
        Assert.AreEqual(4UL, swapchain.LastPresentId);

        // Warm up steady-state loop including ReadPresentTimings.
        var totalSamples = 0;
        var lastTimestamp = 0L;
        var lastSampleId = 0UL;
        void CheckTimings()
        {
            Span<PresentTiming> batch = stackalloc PresentTiming[16];
            var count = swapchain.ReadPresentTimings(batch);
            var now = Stopwatch.GetTimestamp();
            var maxSkew = Stopwatch.Frequency * 10;
            for (var i = 0; i < count; i++)
            {
                var sample = batch[i];
                Assert.IsGreaterThan(0UL, sample.PresentId);
                Assert.IsLessThanOrEqualTo(swapchain.LastPresentId, sample.PresentId);
                Assert.IsGreaterThanOrEqualTo(lastSampleId, sample.PresentId);
                Assert.AreEqual(swapchain.TimingStage, sample.Stage);
                Assert.IsGreaterThan(0L, sample.Timestamp);
                Assert.IsLessThanOrEqualTo(maxSkew, Math.Abs(now - sample.Timestamp), $"Timestamp {sample.Timestamp} is too far from Stopwatch {now} (freq={Stopwatch.Frequency}).");
                if (lastTimestamp > 0) Assert.IsGreaterThanOrEqualTo(lastTimestamp, sample.Timestamp);
                lastSampleId = sample.PresentId;
                lastTimestamp = sample.Timestamp;
                totalSamples++;
            }
        }

        for (var i = 0; i < 8; i++)
        {
            RenderOneFrame();
            CheckTimings();
        }

        // Steady-state frames + ReadPresentTimings must not allocate managed memory.
        var steadySamples = 0;
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 16; i++)
        {
            RenderOneFrame();
            steadySamples += swapchain.ReadPresentTimings(timings);
        }
        var allocatedAfter = GC.GetAllocatedBytesForCurrentThread();
        Assert.AreEqual(0L, allocatedAfter - allocatedBefore);
        Assert.AreEqual(28UL, swapchain.LastPresentId);
        totalSamples += steadySamples;

        // Drain any trailing samples (a hidden or headless surface may legitimately report 0 display timestamps).
        if (swapchain.TimingStage == PresentStage.None)
        {
            CheckTimings();
            Assert.AreEqual(0, totalSamples);
        }
        else
        {
            var deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 4;
            while (totalSamples == 0 && Stopwatch.GetTimestamp() < deadline)
            {
                CheckTimings();
                if (totalSamples == 0) System.Threading.Thread.Sleep(5);
            }
            TestContext?.WriteLine($"TimingStage={swapchain.TimingStage}, collected {totalSamples} timing samples.");
        }

        swapchain.Dispose();
        Assert.AreEqual(PresentStage.None, swapchain.TimingStage);
        Assert.Throws<ObjectDisposedException>(() => swapchain.ReadPresentTimings(Span<PresentTiming>.Empty));
        Assert.AreEqual(0, messages.Count, string.Join('\n', messages));
    }

    private static GraphicsManager CreateDebugManager(List<string> messages)
        => GraphicsManager.Create(new GraphicsManagerOptions(true)
        {
            DebugLog = (level, kind, message) =>
            {
                if (TestUtils.IsAboutInstallation(level, message)) return;
                lock (messages) messages.Add($"[{level}] {kind} - {message}");
            }
        });

    private SwapchainSource CreateSource(GraphicsDevice device)
    {
        if (OperatingSystem.IsMacOS())
        {
            if (!device.Adapter.Manager.EnabledInstanceExtensions.Contains("VK_EXT_metal_surface")) Assert.Inconclusive("No Metal surface.");
            _layer = objc_msgSend(objc_getClass("CAMetalLayer"), sel_registerName("new"));
            Assert.AreNotEqual(0, _layer);
            ResizeWindow(InitialWidth, InitialHeight);
            return SwapchainSource.CreateMetalLayer(_layer);
        }
        if (!OperatingSystem.IsWindows())
        {
            const string extension = "VK_EXT_headless_surface";
            if (!device.Adapter.Manager.EnabledInstanceExtensions.Contains(extension)) Assert.Inconclusive($"{extension} is not supported.");
            return SwapchainSource.CreateHeadless();
        }

        const uint WS_POPUP = 0x80000000;
        _window = CreateWindowEx(0, "STATIC", "XenoAtom.Graphics.Tests", WS_POPUP, 0, 0, InitialWidth, InitialHeight, 0, 0, 0, 0);
        Assert.AreNotEqual(0, _window);
        return SwapchainSource.CreateWin32(_window, NativeLibrary.GetMainProgramHandle());
    }

    private void ResizeWindow(int width, int height)
    {
        if (_layer != 0) SetBounds(_layer, sel_registerName("setBounds:"), new Rect(0, 0, width, height));
        const uint SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 16;
        if (_window != 0) Assert.IsTrue(SetWindowPos(_window, 0, 0, 0, width, height, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE));
    }

    private readonly record struct Rect(double X, double Y, double Width, double Height);

    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(ObjC)]
    private static partial nint objc_msgSend(nint target, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void SetBounds(nint target, nint selector, Rect bounds);

    [LibraryImport(ObjC)]
    private static partial void objc_release(nint target);

    [LibraryImport("user32", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(IntPtr window);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
