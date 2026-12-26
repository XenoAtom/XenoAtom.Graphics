// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Diagnostics;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Vk;

internal enum PresentTimingPlatform
{
    Other = 0,
    Windows = 1,
    Linux = 2,
    MacOS = 3
}

/// <summary>
/// Pure selection and clock-conversion logic for presentation timings, kept separate from Vulkan calls for testing.
/// </summary>
internal static class PresentTimingClock
{
    public const long NanosecondsPerSecond = 1_000_000_000L;

    public static PresentTimingPlatform CurrentPlatform
        => OperatingSystem.IsWindows() ? PresentTimingPlatform.Windows
            : OperatingSystem.IsLinux() ? PresentTimingPlatform.Linux
            : OperatingSystem.IsMacOS() ? PresentTimingPlatform.MacOS
            : PresentTimingPlatform.Other;

    /// <summary>
    /// Chooses the display stage to query from the surface capabilities. Never selects GPU-end or dequeue stages.
    /// </summary>
    public static (PresentStage Stage, VkPresentStageFlagsEXT VkStage) SelectStage(VkPresentStageFlagsEXT supportedStages)
    {
        if ((supportedStages & VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_VISIBLE_BIT_EXT) != 0)
        {
            return (PresentStage.FirstPixelVisible, VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_VISIBLE_BIT_EXT);
        }
        if ((supportedStages & VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_OUT_BIT_EXT) != 0)
        {
            return (PresentStage.FirstPixelOut, VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_OUT_BIT_EXT);
        }
        return (PresentStage.None, default);
    }

    /// <summary>
    /// Maps a single Vulkan present stage bit to a display <see cref="PresentStage"/>, or <see cref="PresentStage.None"/> for non-display stages.
    /// </summary>
    public static PresentStage MapDisplayStage(VkPresentStageFlagsEXT stage) => stage switch
    {
        VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_VISIBLE_BIT_EXT => PresentStage.FirstPixelVisible,
        VK_PRESENT_STAGE_IMAGE_FIRST_PIXEL_OUT_BIT_EXT => PresentStage.FirstPixelOut,
        _ => PresentStage.None
    };

    /// <summary>
    /// Gets the Vulkan time domain whose raw calibrated values share the exact unit and epoch of <see cref="Stopwatch.GetTimestamp"/> on the platform.
    /// </summary>
    public static bool TryGetHostStopwatchDomain(PresentTimingPlatform platform, out VkTimeDomainKHR hostDomain)
    {
        switch (platform)
        {
            case PresentTimingPlatform.Windows:
                hostDomain = VK_TIME_DOMAIN_QUERY_PERFORMANCE_COUNTER_KHR;
                return true;
            case PresentTimingPlatform.Linux:
                hostDomain = VK_TIME_DOMAIN_CLOCK_MONOTONIC_KHR;
                return true;
            default:
                hostDomain = default;
                return false;
        }
    }

    /// <summary>
    /// Says whether <c>VK_GOOGLE_display_timing</c> timestamps (in nanoseconds) share the epoch of <see cref="Stopwatch.GetTimestamp"/> on the platform.
    /// </summary>
    public static bool SupportsGoogleDisplayTimingClock(PresentTimingPlatform platform)
        => platform is PresentTimingPlatform.Linux or PresentTimingPlatform.MacOS or PresentTimingPlatform.Windows;

    /// <summary>
    /// Picks the preferred swapchain time domain that can be converted to <see cref="Stopwatch.GetTimestamp"/>.
    /// </summary>
    public static bool TrySelectTimeDomain(
        PresentTimingPlatform platform,
        ReadOnlySpan<VkTimeDomainKHR> swapchainDomains,
        ReadOnlySpan<ulong> swapchainDomainIds,
        ReadOnlySpan<VkTimeDomainKHR> calibrateableDomains,
        out VkTimeDomainKHR selectedDomain,
        out ulong selectedDomainId)
    {
        selectedDomain = default;
        selectedDomainId = 0;
        if (swapchainDomains.Length == 0 || swapchainDomains.Length != swapchainDomainIds.Length) return false;
        if (!TryGetHostStopwatchDomain(platform, out var hostDomain)) return false;

        var hasHostCalibration = Contains(calibrateableDomains, hostDomain);
        ReadOnlySpan<VkTimeDomainKHR> preference = platform == PresentTimingPlatform.Linux
            ? [VK_TIME_DOMAIN_CLOCK_MONOTONIC_KHR, VK_TIME_DOMAIN_SWAPCHAIN_LOCAL_EXT, VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT, VK_TIME_DOMAIN_CLOCK_MONOTONIC_RAW_KHR]
            : [VK_TIME_DOMAIN_SWAPCHAIN_LOCAL_EXT, VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT, VK_TIME_DOMAIN_QUERY_PERFORMANCE_COUNTER_KHR];

        foreach (var candidate in preference)
        {
            if (!CanConvertDomain(platform, candidate, hasHostCalibration, calibrateableDomains)) continue;
            for (var i = 0; i < swapchainDomains.Length; i++)
            {
                if (swapchainDomains[i] == candidate)
                {
                    selectedDomain = candidate;
                    selectedDomainId = swapchainDomainIds[i];
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Says whether samples reported in <paramref name="domain"/> can be converted directly without calling <c>vkGetCalibratedTimestampsKHR</c>.
    /// </summary>
    public static bool IsDirectHostNanosecondDomain(PresentTimingPlatform platform, VkTimeDomainKHR domain)
        => (platform == PresentTimingPlatform.Linux && domain == VK_TIME_DOMAIN_CLOCK_MONOTONIC_KHR)
           || (platform == PresentTimingPlatform.Windows && domain == VK_TIME_DOMAIN_QUERY_PERFORMANCE_COUNTER_KHR);

    /// <summary>
    /// Says whether <paramref name="domain"/> is a nanosecond domain that can be calibrated against the platform host domain.
    /// </summary>
    public static bool CanCalibrateNanosecondDomain(PresentTimingPlatform platform, VkTimeDomainKHR domain, ReadOnlySpan<VkTimeDomainKHR> calibrateableDomains)
    {
        if (!TryGetHostStopwatchDomain(platform, out var hostDomain)) return false;
        if (domain == hostDomain) return false;
        if (domain is not (VK_TIME_DOMAIN_SWAPCHAIN_LOCAL_EXT or VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT or VK_TIME_DOMAIN_CLOCK_MONOTONIC_RAW_KHR)) return false;
        return Contains(calibrateableDomains, hostDomain) && Contains(calibrateableDomains, domain);
    }

    /// <summary>
    /// Converts a timestamp in nanoseconds on the platform's Stopwatch epoch into <see cref="Stopwatch.GetTimestamp"/> ticks.
    /// </summary>
    public static bool TryConvertDirectNanosecondsToStopwatch(ulong sampleNanoseconds, long stopwatchFrequency, out long stopwatchTimestamp)
    {
        stopwatchTimestamp = 0;
        if (sampleNanoseconds == 0 || stopwatchFrequency <= 0) return false;
        if (stopwatchFrequency == NanosecondsPerSecond)
        {
            if (sampleNanoseconds > (ulong)long.MaxValue) return false;
            stopwatchTimestamp = (long)sampleNanoseconds;
            return true;
        }

        var ticks = ScaleRounded((Int128)sampleNanoseconds, stopwatchFrequency, NanosecondsPerSecond);
        if (ticks < 0 || ticks > long.MaxValue) return false;
        stopwatchTimestamp = (long)ticks;
        return true;
    }

    /// <summary>
    /// Converts a nanosecond sample in a calibrated domain into <see cref="Stopwatch.GetTimestamp"/> ticks using a simultaneously captured host/domain pair.
    /// </summary>
    /// <param name="sampleDomainNanoseconds">The sample timestamp in nanoseconds from the swapchain time domain.</param>
    /// <param name="calibratedHostTicks">The calibrated host timestamp in <see cref="Stopwatch.GetTimestamp"/> ticks (QPC ticks on Windows, nanoseconds on Linux).</param>
    /// <param name="calibratedDomainNanoseconds">The calibrated domain timestamp in nanoseconds captured alongside <paramref name="calibratedHostTicks"/>.</param>
    /// <param name="stopwatchFrequency"><see cref="Stopwatch.Frequency"/>.</param>
    /// <param name="stopwatchTimestamp">The converted timestamp on the <see cref="Stopwatch.GetTimestamp"/> clock.</param>
    public static bool TryConvertCalibratedNanosecondsToStopwatch(
        ulong sampleDomainNanoseconds,
        ulong calibratedHostTicks,
        ulong calibratedDomainNanoseconds,
        long stopwatchFrequency,
        out long stopwatchTimestamp)
    {
        stopwatchTimestamp = 0;
        if (sampleDomainNanoseconds == 0 || calibratedHostTicks == 0 || calibratedDomainNanoseconds == 0 || stopwatchFrequency <= 0) return false;

        var deltaNanoseconds = (Int128)sampleDomainNanoseconds - (Int128)calibratedDomainNanoseconds;
        var deltaTicks = stopwatchFrequency == NanosecondsPerSecond
            ? deltaNanoseconds
            : ScaleRounded(deltaNanoseconds, stopwatchFrequency, NanosecondsPerSecond);
        var result = (Int128)calibratedHostTicks + deltaTicks;
        if (result < 0 || result > long.MaxValue) return false;
        stopwatchTimestamp = (long)result;
        return true;
    }

    /// <summary>
    /// Reconstructs a 64-bit present ID from the 32-bit ID reported by <c>VK_GOOGLE_display_timing</c>.
    /// </summary>
    public static ulong ReconstructGooglePresentId(uint reportedId32, ulong lastSubmittedPresentId)
    {
        if (lastSubmittedPresentId == 0) return reportedId32;
        var high = lastSubmittedPresentId & ~0xFFFF_FFFFUL;
        var candidate = high | reportedId32;
        if (candidate > lastSubmittedPresentId && high >= 0x1_0000_0000UL)
        {
            candidate -= 0x1_0000_0000UL;
        }
        return candidate;
    }

    private static bool CanConvertDomain(PresentTimingPlatform platform, VkTimeDomainKHR candidate, bool hasHostCalibration, ReadOnlySpan<VkTimeDomainKHR> calibrateableDomains)
    {
        if (IsDirectHostNanosecondDomain(platform, candidate)) return true;
        return hasHostCalibration && CanCalibrateNanosecondDomain(platform, candidate, calibrateableDomains);
    }

    private static bool Contains(ReadOnlySpan<VkTimeDomainKHR> domains, VkTimeDomainKHR value)
    {
        foreach (var item in domains)
        {
            if (item == value) return true;
        }
        return false;
    }

    // Computes round(value * multiplier / divisor) without overflowing Int128 for any ulong delta and positive long frequency.
    private static Int128 ScaleRounded(Int128 value, long multiplier, long divisor)
    {
        var (q, r) = Int128.DivRem(value, divisor);
        var scaledRem = r * multiplier;
        var half = (Int128)(divisor / 2);
        var roundedRem = scaledRem >= 0
            ? (scaledRem + half) / divisor
            : (scaledRem - half) / divisor;
        return q * multiplier + roundedRem;
    }
}

/// <summary>
/// A bounded ring buffer of unread <see cref="PresentTiming"/> samples kept in strictly ascending <see cref="PresentTiming.PresentId"/> order.
/// Drops the oldest unread sample when full, and drops late samples whose ID is not newer than the last drained sample.
/// </summary>
internal sealed class PresentTimingRingBuffer
{
    private readonly PresentTiming[] _items;
    private int _head;
    private int _count;
    private ulong _lastDrainedPresentId;

    public PresentTimingRingBuffer(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _items = new PresentTiming[capacity];
    }

    public int Count => _count;

    public void Push(PresentTiming item)
    {
        // A sample from a retired swapchain that completes after a newer ID was already returned to the caller is dropped
        // so ReadPresentTimings stays strictly ascending.
        if (item.PresentId <= _lastDrainedPresentId) return;

        // Fast path: empty or strictly newer than the tail (the steady-state case).
        if (_count == 0)
        {
            _items[_head] = item;
            _count = 1;
            return;
        }

        var tailIndex = (_head + _count - 1) % _items.Length;
        var tailId = _items[tailIndex].PresentId;
        if (item.PresentId > tailId)
        {
            if (_count == _items.Length)
            {
                _items[_head] = item;
                _head = (_head + 1) % _items.Length;
                return;
            }

            _items[(_head + _count) % _items.Length] = item;
            _count++;
            return;
        }

        if (item.PresentId == tailId) return;

        // Slow path (cross-resize out-of-order arrival while newer IDs are still buffered): insert in sorted PresentId order.
        var insertPos = _count;
        while (insertPos > 0)
        {
            var prev = _items[(_head + insertPos - 1) % _items.Length].PresentId;
            if (prev == item.PresentId) return;
            if (prev < item.PresentId) break;
            insertPos--;
        }

        if (_count == _items.Length)
        {
            // Full: an item older than everything currently buffered is immediately evicted.
            if (insertPos == 0) return;

            // Overwrite the oldest entry by shifting [1..insertPos) left by 1, then placing item at insertPos - 1.
            for (var i = 0; i < insertPos - 1; i++)
            {
                _items[(_head + i) % _items.Length] = _items[(_head + i + 1) % _items.Length];
            }
            _items[(_head + insertPos - 1) % _items.Length] = item;
            return;
        }

        // Not full: shift [insertPos.._count) right by 1.
        for (var i = _count; i > insertPos; i--)
        {
            _items[(_head + i) % _items.Length] = _items[(_head + i - 1) % _items.Length];
        }
        _items[(_head + insertPos) % _items.Length] = item;
        _count++;
    }

    public int Drain(Span<PresentTiming> destination)
    {
        var toCopy = Math.Min(_count, destination.Length);
        if (toCopy == 0) return 0;

        var firstPart = Math.Min(toCopy, _items.Length - _head);
        _items.AsSpan(_head, firstPart).CopyTo(destination);
        var secondPart = toCopy - firstPart;
        if (secondPart > 0)
        {
            _items.AsSpan(0, secondPart).CopyTo(destination[firstPart..]);
        }

        _lastDrainedPresentId = destination[toCopy - 1].PresentId;
        _head = (_head + toCopy) % _items.Length;
        _count -= toCopy;
        return toCopy;
    }
}
