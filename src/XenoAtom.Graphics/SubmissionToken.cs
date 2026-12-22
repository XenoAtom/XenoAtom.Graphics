// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;

namespace XenoAtom.Graphics;

/// <summary>
/// Identifies a submission to a <see cref="GraphicsDevice"/>, to know when the GPU has completed it.
/// </summary>
/// <remarks>
/// The submissions of a device complete in order: a token that is completed says the same of all the submissions before it. The default value is always completed.
/// All the members can be used from any thread.
/// </remarks>
public readonly record struct SubmissionToken
{
    private readonly GraphicsDevice? _device;

    internal SubmissionToken(GraphicsDevice device, ulong value)
    {
        _device = device;
        Value = value;
    }

    /// <summary>
    /// Gets the number of the submission. It increases with each submission of the device.
    /// </summary>
    public ulong Value { get; }

    /// <summary>
    /// Gets a value indicating whether the GPU has completed the submission.
    /// </summary>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    public bool IsCompleted => _device is null || _device.IsCompleted(Value);

    /// <summary>
    /// Waits until the GPU has completed the submission.
    /// </summary>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    public void Wait() => _device?.Wait(Value, ulong.MaxValue);

    /// <summary>
    /// Waits until the GPU has completed the submission, for a limited time.
    /// </summary>
    /// <param name="timeout">The maximum time to wait. <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> to wait without a limit.</param>
    /// <returns><c>true</c> if the submission is completed, <c>false</c> if the time is over.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The timeout is negative.</exception>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    public bool Wait(TimeSpan timeout)
    {
        var nanoseconds = ulong.MaxValue;
        if (timeout != System.Threading.Timeout.InfiniteTimeSpan)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
            nanoseconds = (ulong)timeout.Ticks * TimeSpan.NanosecondsPerTick;
        }
        return _device is null || _device.Wait(Value, nanoseconds);
    }
}
