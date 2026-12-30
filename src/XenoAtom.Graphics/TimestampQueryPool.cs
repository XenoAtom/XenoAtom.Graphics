// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// Stores the times at which the GPU reaches some points of the command buffers. See <see cref="CommandBuffer.WriteTimestamp"/>.
/// </summary>
public sealed unsafe class TimestampQueryPool : GraphicsDeviceObject
{
    internal readonly VkQueryPool VkQueryPool;

    internal TimestampQueryPool(GraphicsDevice device, uint queryCount) : base(device)
    {
        QueryCount = queryCount;
        var info = new VkQueryPoolCreateInfo { queryType = VK_QUERY_TYPE_TIMESTAMP, queryCount = queryCount };
        var result = vkCreateQueryPool(device.VkDevice, info, null, out var pool);
        if (result != VK_SUCCESS) Dispose();
        result.VkCheck("Unable to create a query pool.");
        VkQueryPool = pool;

        // A query must be reset before its first use
        vkResetQueryPool(device.VkDevice, VkQueryPool, 0, queryCount);
    }

    /// <summary>
    /// Gets the count of queries.
    /// </summary>
    public uint QueryCount { get; }

    /// <summary>
    /// Gets the native <c>VkQueryPool</c>, owned by this object.
    /// </summary>
    public nint Handle => VkQueryPool.Value.Handle;

    /// <summary>
    /// Tries to get the time written by a query. It does not wait.
    /// </summary>
    /// <remarks>
    /// The time is the one of the last submission that the GPU has executed. When a query is written again, wait for the token of the new submission first: until then, this can still
    /// give the time of the previous one. On MoltenVK, the host may receive the result after the token completes.
    /// If this method returns <c>false</c>, try again before reusing the query.
    /// </remarks>
    /// <param name="index">The index of the query.</param>
    /// <param name="time">The time, from an origin that is not specified: only the difference of two times has a meaning.</param>
    /// <returns><c>true</c> if the GPU has written the time, <c>false</c> otherwise.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is not below <see cref="QueryCount"/>.</exception>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    /// <exception cref="ObjectDisposedException">The pool is disposed.</exception>
    public bool TryGetTimestamp(uint index, out TimeSpan time)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, QueryCount);
        ThrowIfDisposed();
        ulong ticks;
        VkResult result;
        AddReference();
        try
        {
            result = vkGetQueryPoolResults(Device.VkDevice, VkQueryPool, index, 1, sizeof(ulong), &ticks, sizeof(ulong), VK_QUERY_RESULT_64_BIT);
        }
        finally
        {
            ReleaseReference();
        }
        if (result == VK_NOT_READY)
        {
            time = default;
            return false;
        }

        Device.CheckDeviceResult(result, "Unable to get the result of a query.");
        // A double cannot hold all the bits of the ticks
        time = TimeSpan.FromTicks(long.CreateSaturating(ticks * (decimal)(double)Device.Adapter.VkLimits.timestampPeriod / TimeSpan.NanosecondsPerTick));
        return true;
    }

    private protected override void SetNativeName(string name) => Device.SetNativeName(VK_OBJECT_TYPE_QUERY_POOL, VkQueryPool.Value.Handle, name);

    internal override void DestroyNative() => vkDestroyQueryPool(Device.VkDevice, VkQueryPool, null);
}
