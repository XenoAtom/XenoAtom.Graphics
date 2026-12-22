// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

// The submission of the commands. The locks are always taken in this order: uploads, then queue. Nothing waits for the GPU under them.
public sealed unsafe partial class GraphicsDevice
{
    // The uploads are submitted without waiting for the next command buffer when they reach this size
    private const ulong MaxPendingUploadSize = 64 * 1024 * 1024;

    private readonly VkSemaphore _timeline;

    // The submissions that the GPU has not completed, and the last value of the timeline
    private readonly Lock _queueLock = new();
    private readonly Queue<(ulong Value, CommandRecording Recording)> _pending = new();
    private ulong _submittedValue;
    private ulong _completedValue;
    private volatile bool _isLost;

    // The commands of the device itself (the updates and the first layouts), submitted before the next command buffers
    private readonly Lock _uploadLock = new();
    private readonly List<CommandRecording> _endedUploads = new();
    private CommandRecording? _upload;

    private readonly Lock _recordingLock = new();
    private readonly Stack<CommandRecording> _recordings = new();
    private ulong _generation;

    /// <summary>
    /// Submits a command buffer to the GPU, after the updates made by this device until now.
    /// </summary>
    /// <param name="commandBuffer">The command buffer, whose recording is ended. It can begin another recording at once.</param>
    /// <returns>A token to know when the GPU has completed the commands.</returns>
    /// <exception cref="GraphicsException">The command buffer is not recorded, belongs to another device or cannot be submitted again, or the driver failed.</exception>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    /// <exception cref="ObjectDisposedException">The device or the command buffer is disposed.</exception>
    /// <remarks>The command buffers are executed in the order of their submission, and each one sees all that the previous ones wrote.</remarks>
    public SubmissionToken Submit(CommandBuffer commandBuffer)
    {
        ArgumentNullException.ThrowIfNull(commandBuffer);
        return Submit([commandBuffer]);
    }

    /// <summary>
    /// Submits several command buffers to the GPU, after the updates made by this device until now. It costs less than several submissions.
    /// </summary>
    /// <param name="commandBuffers">The command buffers, in their order of execution.</param>
    /// <returns>A token to know when the GPU has completed all the commands.</returns>
    /// <inheritdoc cref="Submit(CommandBuffer)" path="/exception" />
    public SubmissionToken Submit(params ReadOnlySpan<CommandBuffer> commandBuffers)
    {
        ThrowIfDisposed();

        // A recording that the GPU has completed can then be submitted again
        Refresh();
        lock (_uploadLock)
        {
            EndUploads();
            return SubmitUnderUploadLock(commandBuffers);
        }
    }

    /// <summary>
    /// Submits the updates made by this device until now, without waiting for the next command buffer.
    /// </summary>
    /// <returns>A token to know when the GPU has completed the updates, and all that was submitted before.</returns>
    /// <exception cref="GraphicsException">The driver failed.</exception>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    /// <exception cref="ObjectDisposedException">The device is disposed.</exception>
    public SubmissionToken Flush() => Submit(ReadOnlySpan<CommandBuffer>.Empty);

    /// <summary>
    /// Waits until the GPU has completed all that was submitted, and the updates made by this device until now.
    /// </summary>
    /// <inheritdoc cref="Flush" path="/exception" />
    public void WaitForIdle() => Flush().Wait();

    /// <summary>
    /// Releases what the completed submissions used. Each submission does it: a call is useful only when nothing is submitted for some time.
    /// </summary>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    public void Refresh() => ReleaseCompleted(GetCompletedValue());

    internal bool IsCompleted(ulong value) => value <= Volatile.Read(ref _completedValue) || value <= GetCompletedValue();

    internal bool Wait(ulong value, ulong nanoseconds)
    {
        if (!IsCompleted(value))
        {
            var semaphore = _timeline;
            var info = new VkSemaphoreWaitInfo { semaphoreCount = 1, pSemaphores = &semaphore, pValues = &value };
            var result = vkWaitSemaphores(VkDevice, info, nanoseconds);
            if (result == VK_TIMEOUT) return false;
            CheckDeviceResult(result, "Unable to wait for a submission.");
        }
        Refresh();
        return true;
    }

    /// <summary>
    /// Calls a function of the queue, which is not submitted to by another thread meanwhile.
    /// </summary>
    internal Lock QueueLock => _queueLock;

    /// <summary>
    /// Checks the result of a function that can lose the device.
    /// </summary>
    internal void CheckDeviceResult(VkResult result, string message)
    {
        if (result == VK_ERROR_DEVICE_LOST)
        {
            _isLost = true;
            throw new GraphicsDeviceLostException();
        }
        result.VkCheck(message);
    }

    internal CommandRecording RentRecording(CommandBufferBeginFlags flags)
    {
        CommandRecording? recording;
        lock (_recordingLock)
        {
            _recordings.TryPop(out recording);
        }
        recording ??= new CommandRecording(this);
        recording.Begin(flags);
        return recording;
    }

    internal ulong GetNextGeneration() => Interlocked.Increment(ref _generation);

    internal void ReturnRecording(CommandRecording recording)
    {
        lock (_recordingLock)
        {
            _recordings.Push(recording);
        }
    }

    // Gets the recording of the updates. The caller has the lock of the uploads until it has recorded its commands.
    private CommandRecording GetUploadRecording()
    {
        if (_isLost) throw new GraphicsDeviceLostException();
        return _upload ??= RentRecording(CommandBufferBeginFlags.OneTime);
    }

    private void SubmitLargeUploads()
    {
        if (_upload is null || _upload.UploadedSize < MaxPendingUploadSize) return;
        EndUploads();
        SubmitUnderUploadLock([]);
    }

    private void EndUploads()
    {
        if (_upload is not { } upload) return;
        _upload = null;
        try
        {
            upload.End();
        }
        catch
        {
            upload.Release();
            throw;
        }
        _endedUploads.Add(upload);
    }

    private SubmissionToken SubmitUnderUploadLock(ReadOnlySpan<CommandBuffer> commandBuffers)
    {
        if (_isLost) throw new GraphicsDeviceLostException();

        var count = _endedUploads.Count + commandBuffers.Length;
        CommandRecording[]? rentedRecordings = null;
        VkCommandBufferSubmitInfo[]? rentedInfos = null;
        try
        {
            rentedRecordings = ArrayPool<CommandRecording>.Shared.Rent(Math.Max(count, 1));
            rentedInfos = ArrayPool<VkCommandBufferSubmitInfo>.Shared.Rent(Math.Max(count, 1));
            var recordings = rentedRecordings.AsSpan(0, count);
            _endedUploads.CopyTo(rentedRecordings);
            for (var i = 0; i < commandBuffers.Length; i++) recordings[_endedUploads.Count + i] = commandBuffers[i].GetRecordingToSubmit(this);
            var token = SubmitRecordings(recordings, rentedInfos);

            // The submission has its own references. When it failed, the uploads stay here for the next one.
            foreach (var upload in _endedUploads) upload.Release();
            _endedUploads.Clear();
            return token;
        }
        finally
        {
            if (rentedRecordings is not null) ArrayPool<CommandRecording>.Shared.Return(rentedRecordings, clearArray: true);
            if (rentedInfos is not null) ArrayPool<VkCommandBufferSubmitInfo>.Shared.Return(rentedInfos);
        }
    }

    private SubmissionToken SubmitRecordings(ReadOnlySpan<CommandRecording> recordings, VkCommandBufferSubmitInfo[] infos)
    {
        lock (_queueLock)
        {
            if (recordings.IsEmpty) return new SubmissionToken(this, _submittedValue);

            var retained = 0;
            try
            {
                for (; retained < recordings.Length; retained++)
                {
                    recordings[retained].AddSubmission();
                    infos[retained] = new VkCommandBufferSubmitInfo { commandBuffer = recordings[retained].CommandBuffer };
                }

                // Nothing can fail once the GPU has the commands
                _pending.EnsureCapacity(_pending.Count + recordings.Length);
                var value = _submittedValue + 1;
                var signal = new VkSemaphoreSubmitInfo { semaphore = _timeline, value = value, stageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT };
                VkResult result;
                fixed (VkCommandBufferSubmitInfo* pInfos = infos)
                {
                    var submit = new VkSubmitInfo2
                    {
                        commandBufferInfoCount = (uint)recordings.Length,
                        pCommandBufferInfos = pInfos,
                        signalSemaphoreInfoCount = 1,
                        pSignalSemaphoreInfos = &signal
                    };
                    result = vkQueueSubmit2(VkQueue, 1, &submit);
                }

                // When the device is lost, the GPU may still use what was submitted: it is released with the device
                if (result == VK_SUCCESS || result == VK_ERROR_DEVICE_LOST)
                {
                    _submittedValue = value;
                    foreach (var recording in recordings) _pending.Enqueue((value, recording));
                    retained = 0;
                }
                CheckDeviceResult(result, "Unable to submit command buffers.");
                return new SubmissionToken(this, value);
            }
            catch
            {
                for (var i = 0; i < retained; i++) recordings[i].CancelSubmission();
                throw;
            }
        }
    }

    private ulong GetCompletedValue()
    {
        if (_isLost) throw new GraphicsDeviceLostException();
        CheckDeviceResult(vkGetSemaphoreCounterValue(VkDevice, _timeline, out var value), "Unable to get the state of the submissions.");

        var known = Volatile.Read(ref _completedValue);
        while (known < value)
        {
            var previous = Interlocked.CompareExchange(ref _completedValue, value, known);
            if (previous == known) break;
            known = previous;
        }
        return value;
    }

    // The recordings are released outside of the lock, because they can destroy resources
    private void ReleaseCompleted(ulong completedValue)
    {
        while (true)
        {
            CommandRecording recording;
            lock (_queueLock)
            {
                if (!_pending.TryPeek(out var pending) || pending.Value > completedValue) return;
                recording = pending.Recording;
                _pending.Dequeue();
            }
            recording.ReleaseSubmission();
        }
    }

    private VkSemaphore CreateTimeline()
    {
        var type = new VkSemaphoreTypeCreateInfo { semaphoreType = VK_SEMAPHORE_TYPE_TIMELINE };
        var info = new VkSemaphoreCreateInfo { pNext = &type };
        vkCreateSemaphore(VkDevice, info, null, out var semaphore).VkCheck("Unable to create a semaphore.");
        return semaphore;
    }

    private void DestroySubmissions()
    {
        // It also ends when the device is lost
        vkDeviceWaitIdle(VkDevice);
        ReleaseCompleted(ulong.MaxValue);

        // What was updated and never submitted
        if (_upload is not null) _endedUploads.Add(_upload);
        foreach (var upload in _endedUploads) upload.Release();
        foreach (var recording in _recordings) recording.Destroy();
        vkDestroySemaphore(VkDevice, _timeline, null);
    }
}
