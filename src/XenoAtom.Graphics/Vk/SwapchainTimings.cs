// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Diagnostics;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// Stack-allocated storage for the <c>pNext</c> structs attached to <c>VkPresentInfoKHR</c> by <see cref="SwapchainTimings"/>.
/// </summary>
internal unsafe struct PresentTimingChain
{
    public ulong PresentId;
    public VkPresentId2KHR PresentId2;
    public VkPresentTimingInfoEXT TimingInfo;
    public VkPresentTimingsInfoEXT TimingsInfo;
    public VkPresentTimeGOOGLE GoogleTime;
    public VkPresentTimesInfoGOOGLE GoogleTimesInfo;
}

/// <summary>
/// Vulkan entry points used only for presentation timing on a <see cref="SurfaceSwapchain"/>.
/// </summary>
internal sealed unsafe class SwapchainTimingFunctions
{
    public readonly PFN_vkGetPhysicalDeviceSurfaceCapabilities2KHR vkGetPhysicalDeviceSurfaceCapabilities2KHR;
    public readonly PFN_vkSetSwapchainPresentTimingQueueSizeEXT vkSetSwapchainPresentTimingQueueSizeEXT;
    public readonly PFN_vkGetSwapchainTimeDomainPropertiesEXT vkGetSwapchainTimeDomainPropertiesEXT;
    public readonly PFN_vkGetPastPresentationTimingEXT vkGetPastPresentationTimingEXT;
    public readonly PFN_vkGetCalibratedTimestampsKHR vkGetCalibratedTimestampsKHR;
    public readonly PFN_vkGetPastPresentationTimingGOOGLE vkGetPastPresentationTimingGOOGLE;

    public SwapchainTimingFunctions(GraphicsDevice device)
    {
        var instance = device.Adapter.Manager.VkInstance;
        if (device.Adapter.Manager.EnabledInstanceExtensions.Contains(GraphicsManager.SurfaceCapabilitiesExtensionName))
            vkGetPhysicalDeviceSurfaceCapabilities2KHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceCapabilities2KHR>(instance);
        if (device.HasPresentTimingExt)
        {
            vkSetSwapchainPresentTimingQueueSizeEXT = vkGetDeviceProcAddr<PFN_vkSetSwapchainPresentTimingQueueSizeEXT>(device.VkDevice);
            vkGetSwapchainTimeDomainPropertiesEXT = vkGetDeviceProcAddr<PFN_vkGetSwapchainTimeDomainPropertiesEXT>(device.VkDevice);
            vkGetPastPresentationTimingEXT = vkGetDeviceProcAddr<PFN_vkGetPastPresentationTimingEXT>(device.VkDevice);
            vkGetCalibratedTimestampsKHR = vkGetDeviceProcAddr<PFN_vkGetCalibratedTimestampsKHR>(device.VkDevice);
        }
        if (device.HasGoogleDisplayTiming)
        {
            vkGetPastPresentationTimingGOOGLE = vkGetDeviceProcAddr<PFN_vkGetPastPresentationTimingGOOGLE>(device.VkDevice);
        }
    }

    public VkSwapchainCreateFlagsKHR ProbeSurface(GraphicsDevice device, VkSurfaceKHR surface, out PresentStage extStage, out VkPresentStageFlagsEXT extVkStage)
    {
        extStage = PresentStage.None;
        extVkStage = default;
        if (!device.HasPresentTimingExt || vkGetPhysicalDeviceSurfaceCapabilities2KHR.IsNull) return default;

        var presentTimingCaps = new VkPresentTimingSurfaceCapabilitiesEXT();
        var presentId2Caps = new VkSurfaceCapabilitiesPresentId2KHR { pNext = &presentTimingCaps };
        var surfaceCaps2 = new VkSurfaceCapabilities2KHR { pNext = &presentId2Caps };
        var surfaceInfo = new VkPhysicalDeviceSurfaceInfo2KHR { surface = surface };
        if (vkGetPhysicalDeviceSurfaceCapabilities2KHR.Invoke(device.Adapter.VkPhysicalDevice, &surfaceInfo, &surfaceCaps2) == VK_SUCCESS
            && presentId2Caps.presentId2Supported != VK_FALSE
            && presentTimingCaps.presentTimingSupported != VK_FALSE)
        {
            (extStage, extVkStage) = PresentTimingClock.SelectStage(presentTimingCaps.presentStageQueries);
        }

        return extStage != PresentStage.None
            ? VK_SWAPCHAIN_CREATE_PRESENT_TIMING_BIT_EXT | VK_SWAPCHAIN_CREATE_PRESENT_ID_2_BIT_KHR
            : default;
    }
}

/// <summary>
/// Presentation timing state, calibration and reusable scratch buffers for one native <c>VkSwapchainKHR</c>.
/// </summary>
internal sealed unsafe class SwapchainTimings
{
    private const int TimingBatchSize = 32;
    private const int StagesPerEntry = 4;
    private const uint MaxTimingQueueSize = 256;

    private enum Backend
    {
        None = 0,
        Ext = 1,
        Google = 2
    }

    private readonly GraphicsDevice _device;
    private readonly SwapchainTimingFunctions _functions;
    private readonly VkSwapchainKHR _swapchain;

    private Backend _backend;
    private VkPresentStageFlagsEXT _vkStage;
    private ulong _timeDomainId;
    private uint _timingQueueSize;
    private uint _outstandingTimingQueries;
    private ulong _timeDomainsCounter;
    private VkTimeDomainKHR _timeDomain;
    private int _domainCount;
    private VkTimeDomainKHR[] _domainScratch = [];
    private ulong[] _domainIdScratch = [];
    private VkPastPresentationTimingEXT[] _extTimingScratch = [];
    private VkPresentStageTimeEXT[] _extStageScratch = [];
    private VkPastPresentationTimingGOOGLE[] _googleTimingScratch = [];

    private bool _hasCalibration;
    private VkTimeDomainKHR _calibrationDomain;
    private ulong _calibrationDomainId;
    private VkPresentStageFlagsEXT _calibrationStage;
    private ulong _calibrationHostTicks;
    private ulong _calibrationDomainNs;
    private long _calibrationCapturedAt;

    private SwapchainTimings(GraphicsDevice device, SwapchainTimingFunctions functions, VkSwapchainKHR swapchain)
    {
        _device = device;
        _functions = functions;
        _swapchain = swapchain;
    }

    public PresentStage TimingStage { get; private set; }

    public static SwapchainTimings? TryCreate(
        GraphicsDevice device,
        SwapchainTimingFunctions functions,
        VkSwapchainKHR swapchain,
        PresentStage extStage,
        VkPresentStageFlagsEXT extVkStage,
        uint imageCount)
    {
        var timings = new SwapchainTimings(device, functions, swapchain);
        return timings.Initialize(extStage, extVkStage, imageCount) ? timings : null;
    }

    /// <summary>
    /// Populates the timing <c>pNext</c> structs in <paramref name="chain"/> and returns the new <c>VkPresentInfoKHR.pNext</c> head.
    /// </summary>
    public void* AttachPresentInfo(PresentTimingChain* chain, ulong presentId, void* next, out bool queryExtTiming)
    {
        queryExtTiming = false;
        chain->PresentId = presentId;

        if (_backend == Backend.Ext)
        {
            chain->PresentId2 = new VkPresentId2KHR { pNext = next, swapchainCount = 1, pPresentIds = &chain->PresentId };
            if (TryReserveTimingSlot())
            {
                queryExtTiming = true;
                chain->TimingInfo = new VkPresentTimingInfoEXT { timeDomainId = _timeDomainId, presentStageQueries = _vkStage };
                chain->TimingsInfo = new VkPresentTimingsInfoEXT { pNext = &chain->PresentId2, swapchainCount = 1, pTimingInfos = &chain->TimingInfo };
                return &chain->TimingsInfo;
            }

            // The swapchain's internal timing queue is full of uncompleted presents: present without querying timing
            // rather than risking VK_ERROR_PRESENT_TIMING_QUEUE_FULL_EXT (which releases the image and consumes the semaphore).
            return &chain->PresentId2;
        }

        if (_backend == Backend.Google)
        {
            chain->GoogleTime = new VkPresentTimeGOOGLE { presentID = (uint)presentId, desiredPresentTime = 0 };
            chain->GoogleTimesInfo = new VkPresentTimesInfoGOOGLE { pNext = next, swapchainCount = 1, pTimes = &chain->GoogleTime };
            return &chain->GoogleTimesInfo;
        }

        return next;
    }

    public void OnTimingQueryEnqueued() => _outstandingTimingQueries++;

    public void Drain(PresentTimingRingBuffer history, ulong lastSubmittedPresentId)
    {
        if (_backend == Backend.Ext)
        {
            DrainExtTimings(history);
        }
        else if (_backend == Backend.Google)
        {
            DrainGoogleTimings(history, lastSubmittedPresentId);
        }
    }

    private bool Initialize(PresentStage extStage, VkPresentStageFlagsEXT extVkStage, uint imageCount)
    {
        if (extStage != PresentStage.None
            && !_functions.vkSetSwapchainPresentTimingQueueSizeEXT.IsNull
            && !_functions.vkGetSwapchainTimeDomainPropertiesEXT.IsNull
            && !_functions.vkGetPastPresentationTimingEXT.IsNull)
        {
            var queueSize = Math.Max((uint)TimingBatchSize, imageCount * 4);
            if (_functions.vkSetSwapchainPresentTimingQueueSizeEXT.Invoke(_device.VkDevice, _swapchain, queueSize) == VK_SUCCESS)
            {
                if (RefreshTimeDomains())
                {
                    _timingQueueSize = queueSize;
                    _extTimingScratch = new VkPastPresentationTimingEXT[TimingBatchSize];
                    _extStageScratch = new VkPresentStageTimeEXT[TimingBatchSize * StagesPerEntry];
                    _backend = Backend.Ext;
                    TimingStage = extStage;
                    _vkStage = extVkStage;

                    // Prime calibration for domains that require calibrated timestamps so in-flight samples have a baseline immediately.
                    if (PresentTimingClock.CanCalibrateNanosecondDomain(PresentTimingClock.CurrentPlatform, _timeDomain, _device.CalibrateableTimeDomains))
                    {
                        var calibrationStage = _timeDomain == VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT ? extVkStage : default;
                        var now = Stopwatch.GetTimestamp();
                        if (TryCaptureCalibration(_timeDomain, _timeDomainId, calibrationStage, out var hostTicks, out var domainNs))
                        {
                            _hasCalibration = true;
                            _calibrationDomain = _timeDomain;
                            _calibrationDomainId = _timeDomainId;
                            _calibrationStage = calibrationStage;
                            _calibrationHostTicks = hostTicks;
                            _calibrationDomainNs = domainNs;
                            _calibrationCapturedAt = now;
                        }
                    }
                    return true;
                }

                // Release the unused internal queue before falling back to VK_GOOGLE_display_timing.
                _functions.vkSetSwapchainPresentTimingQueueSizeEXT.Invoke(_device.VkDevice, _swapchain, 0);
            }
        }

        if (_device.HasGoogleDisplayTiming
            && !_functions.vkGetPastPresentationTimingGOOGLE.IsNull
            && PresentTimingClock.SupportsGoogleDisplayTimingClock(PresentTimingClock.CurrentPlatform))
        {
            _googleTimingScratch = new VkPastPresentationTimingGOOGLE[TimingBatchSize];
            _backend = Backend.Google;
            TimingStage = PresentStage.DriverReported;
            return true;
        }

        return false;
    }

    private bool TryReserveTimingSlot()
    {
        if (_backend != Backend.Ext) return false;
        if (_outstandingTimingQueries < _timingQueueSize) return true;
        if (_timingQueueSize >= MaxTimingQueueSize) return false;
        var nextSize = Math.Min(MaxTimingQueueSize, _timingQueueSize * 2);
        if (_functions.vkSetSwapchainPresentTimingQueueSizeEXT.Invoke(_device.VkDevice, _swapchain, nextSize) != VK_SUCCESS) return false;
        _timingQueueSize = nextSize;
        return _outstandingTimingQueries < _timingQueueSize;
    }

    private bool RefreshTimeDomains()
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var query = new VkSwapchainTimeDomainPropertiesEXT();
            if (_functions.vkGetSwapchainTimeDomainPropertiesEXT.Invoke(_device.VkDevice, _swapchain, &query, null) != VK_SUCCESS || query.timeDomainCount == 0)
            {
                return false;
            }

            if (_domainScratch.Length < (int)query.timeDomainCount)
            {
                _domainScratch = new VkTimeDomainKHR[query.timeDomainCount];
                _domainIdScratch = new ulong[query.timeDomainCount];
            }

            ulong counter = 0;
            VkResult result;
            fixed (VkTimeDomainKHR* pDomains = _domainScratch)
            fixed (ulong* pDomainIds = _domainIdScratch)
            {
                query.timeDomainCount = (uint)_domainScratch.Length;
                query.pTimeDomains = pDomains;
                query.pTimeDomainIds = pDomainIds;
                result = _functions.vkGetSwapchainTimeDomainPropertiesEXT.Invoke(_device.VkDevice, _swapchain, &query, &counter);
            }

            if (result == VK_INCOMPLETE) continue;
            if (result != VK_SUCCESS) return false;

            var count = Math.Min((int)query.timeDomainCount, _domainScratch.Length);
            _domainCount = count;
            _timeDomainsCounter = counter;
            if (!PresentTimingClock.TrySelectTimeDomain(
                    PresentTimingClock.CurrentPlatform,
                    _domainScratch.AsSpan(0, count),
                    _domainIdScratch.AsSpan(0, count),
                    _device.CalibrateableTimeDomains,
                    out var domain,
                    out var domainId))
            {
                return false;
            }

            _timeDomain = domain;
            _timeDomainId = domainId;
            return true;
        }
        return false;
    }

    private bool IsKnownSwapchainDomain(VkTimeDomainKHR domain, ulong domainId)
    {
        for (var i = 0; i < _domainCount; i++)
        {
            if (_domainScratch[i] == domain && _domainIdScratch[i] == domainId) return true;
        }
        return false;
    }

    private void DrainExtTimings(PresentTimingRingBuffer history)
    {
        var info = new VkPastPresentationTimingInfoEXT { swapchain = _swapchain };
        var refreshedDomains = false;
        var disableExtAfterDrain = false;

        fixed (VkPastPresentationTimingEXT* pEntries = _extTimingScratch)
        fixed (VkPresentStageTimeEXT* pStages = _extStageScratch)
        {
            while (true)
            {
                for (var i = 0; i < _extTimingScratch.Length; i++)
                {
                    pEntries[i] = new VkPastPresentationTimingEXT
                    {
                        presentStageCount = StagesPerEntry,
                        pPresentStages = pStages + i * StagesPerEntry
                    };
                }

                var properties = new VkPastPresentationTimingPropertiesEXT
                {
                    presentationTimingCount = (uint)_extTimingScratch.Length,
                    pPresentationTimings = pEntries
                };

                var result = _functions.vkGetPastPresentationTimingEXT.Invoke(_device.VkDevice, &info, &properties);
                if (result != VK_SUCCESS && result != VK_INCOMPLETE) break;

                // Refresh the swapchain's time domains before calibrating any sample whose domain ID was newly introduced.
                if (properties.timeDomainsCounter != _timeDomainsCounter && !refreshedDomains)
                {
                    refreshedDomains = true;
                    if (!RefreshTimeDomains()) disableExtAfterDrain = true;
                }

                var count = Math.Min((int)properties.presentationTimingCount, _extTimingScratch.Length);
                for (var i = 0; i < count; i++)
                {
                    ref readonly var entry = ref pEntries[i];
                    if (entry.reportComplete == VK_FALSE) continue;
                    if (_outstandingTimingQueries > 0) _outstandingTimingQueries--;
                    if (entry.presentId == 0) continue;

                    var stageCount = Math.Min((int)entry.presentStageCount, StagesPerEntry);
                    for (var s = 0; s < stageCount; s++)
                    {
                        var stageTime = entry.pPresentStages[s];
                        var mappedStage = PresentTimingClock.MapDisplayStage(stageTime.stage);
                        if (mappedStage == PresentStage.None || stageTime.time == 0) continue;
                        if (TryConvertExtTimestamp(stageTime.time, entry.timeDomain, entry.timeDomainId, stageTime.stage, out var stopwatchTimestamp))
                        {
                            history.Push(new PresentTiming(entry.presentId, stopwatchTimestamp, mappedStage));
                        }
                        break;
                    }
                }

                if (result != VK_INCOMPLETE || count == 0) break;
            }
        }

        if (disableExtAfterDrain)
        {
            _backend = Backend.None;
            TimingStage = PresentStage.None;
        }
    }

    private bool TryConvertExtTimestamp(ulong sampleNs, VkTimeDomainKHR domain, ulong domainId, VkPresentStageFlagsEXT stage, out long stopwatchTimestamp)
    {
        stopwatchTimestamp = 0;
        var platform = PresentTimingClock.CurrentPlatform;
        var frequency = Stopwatch.Frequency;
        if (PresentTimingClock.IsDirectHostNanosecondDomain(platform, domain))
        {
            return PresentTimingClock.TryConvertDirectNanosecondsToStopwatch(sampleNs, frequency, out stopwatchTimestamp);
        }

        if (!PresentTimingClock.CanCalibrateNanosecondDomain(platform, domain, _device.CalibrateableTimeDomains))
        {
            return false;
        }

        var calibrationStage = domain == VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT ? stage : default;
        var now = Stopwatch.GetTimestamp();
        var hasMatchingCache = _hasCalibration
            && _calibrationDomain == domain
            && _calibrationDomainId == domainId
            && _calibrationStage == calibrationStage;
        var cacheAge = now >= _calibrationCapturedAt ? now - _calibrationCapturedAt : long.MaxValue;

        if (!hasMatchingCache || cacheAge >= frequency)
        {
            var isSwapchainLocal = domain is VK_TIME_DOMAIN_SWAPCHAIN_LOCAL_EXT or VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT;
            var canQueryFresh = !isSwapchainLocal || IsKnownSwapchainDomain(domain, domainId);
            if (canQueryFresh && TryCaptureCalibration(domain, domainId, calibrationStage, out var hostTicks, out var domainNs))
            {
                _hasCalibration = true;
                _calibrationDomain = domain;
                _calibrationDomainId = domainId;
                _calibrationStage = calibrationStage;
                _calibrationHostTicks = hostTicks;
                _calibrationDomainNs = domainNs;
                _calibrationCapturedAt = now;
            }
            else if (!hasMatchingCache || cacheAge >= frequency * 5)
            {
                return false;
            }
        }

        return PresentTimingClock.TryConvertCalibratedNanosecondsToStopwatch(
            sampleNs, _calibrationHostTicks, _calibrationDomainNs, frequency, out stopwatchTimestamp);
    }

    private bool TryCaptureCalibration(VkTimeDomainKHR domain, ulong domainId, VkPresentStageFlagsEXT calibrationStage, out ulong hostTicks, out ulong domainNs)
    {
        hostTicks = 0;
        domainNs = 0;
        if (_functions.vkGetCalibratedTimestampsKHR.IsNull) return false;
        if (!PresentTimingClock.TryGetHostStopwatchDomain(PresentTimingClock.CurrentPlatform, out var hostDomain)) return false;

        var swapchainInfo = new VkSwapchainCalibratedTimestampInfoEXT
        {
            swapchain = _swapchain,
            presentStage = calibrationStage,
            timeDomainId = domainId
        };

        var infos = stackalloc VkCalibratedTimestampInfoKHR[2];
        infos[0] = new VkCalibratedTimestampInfoKHR { timeDomain = hostDomain };
        infos[1] = new VkCalibratedTimestampInfoKHR
        {
            timeDomain = domain,
            pNext = domain is VK_TIME_DOMAIN_SWAPCHAIN_LOCAL_EXT or VK_TIME_DOMAIN_PRESENT_STAGE_LOCAL_EXT ? &swapchainInfo : null
        };

        var timestamps = stackalloc ulong[2];
        ulong maxDeviation = 0;
        if (_functions.vkGetCalibratedTimestampsKHR.Invoke(_device.VkDevice, 2, infos, timestamps, &maxDeviation) != VK_SUCCESS)
        {
            return false;
        }

        if (timestamps[0] == 0 || timestamps[1] == 0) return false;
        hostTicks = timestamps[0];
        domainNs = timestamps[1];
        return true;
    }

    private void DrainGoogleTimings(PresentTimingRingBuffer history, ulong lastSubmittedPresentId)
    {
        var frequency = Stopwatch.Frequency;
        fixed (VkPastPresentationTimingGOOGLE* pEntries = _googleTimingScratch)
        {
            while (true)
            {
                var count = (uint)_googleTimingScratch.Length;
                var result = _functions.vkGetPastPresentationTimingGOOGLE.Invoke(_device.VkDevice, _swapchain, &count, pEntries);
                if (result != VK_SUCCESS && result != VK_INCOMPLETE) break;

                var readCount = Math.Min((int)count, _googleTimingScratch.Length);
                for (var i = 0; i < readCount; i++)
                {
                    ref readonly var entry = ref pEntries[i];
                    if (entry.actualPresentTime == 0) continue;
                    var presentId = PresentTimingClock.ReconstructGooglePresentId(entry.presentID, lastSubmittedPresentId);
                    if (presentId == 0) continue;
                    if (PresentTimingClock.TryConvertDirectNanosecondsToStopwatch(entry.actualPresentTime, frequency, out var stopwatchTimestamp))
                    {
                        history.Push(new PresentTiming(presentId, stopwatchTimestamp, PresentStage.DriverReported));
                    }
                }

                if (result != VK_INCOMPLETE || readCount == 0) break;
            }
        }
    }
}
