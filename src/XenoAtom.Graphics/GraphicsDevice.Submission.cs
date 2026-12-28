// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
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
    private readonly Lock _disposeLock = new();

    // False until the constructor lets the code of the caller use the device
    private readonly bool _isUsable;
    private volatile bool _isIdleForDispose;

    // The submissions that the GPU has not completed, and the last value of the timeline
    private readonly Lock _queueLock = new();
    private readonly Queue<PendingReference> _pending = new();
    private ulong _submittedValue;
    private ulong _completedValue;
    private volatile bool _isLost;
    private int _retiredImagesVersion;

    // What a submission needs, reused by the next one. It is protected by the lock of the queue.
    private readonly List<(GraphicsSemaphore Semaphore, GraphicsSemaphore.SubmissionState OldState)> _changedSemaphores = new();

    // The pending waits for a timeline value that this device has not submitted: only the CPU can set it, because a signal submitted later would wait for them. Or the other side of a
    // shared semaphore, and only the caller knows if it has submitted the signal.
    private readonly List<(GraphicsSemaphore Semaphore, ulong Value, ulong Submission)> _unresolvedWaits = new();

    // What is destroyed with the device, because nothing says that it is not used any more
    private readonly List<IDisposable> _abandoned = new();
    private VkCommandBufferSubmitInfo[] _commandBufferInfos = new VkCommandBufferSubmitInfo[16];
    private VkSemaphoreSubmitInfo[] _semaphoreInfos = new VkSemaphoreSubmitInfo[8];
    private VkDeviceMemory[] _acquireMutexMemories = [];
    private ulong[] _acquireMutexKeys = [];
    private uint[] _acquireMutexTimeouts = [];
    private VkDeviceMemory[] _releaseMutexMemories = [];
    private ulong[] _releaseMutexKeys = [];

    // The commands of the device itself (the updates and the first layouts), submitted before the next command buffers
    private readonly Lock _uploadLock = new();
    private readonly List<CommandRecording> _endedUploads = new();
    private readonly List<CommandRecording> _submitting = new();
    private CommandRecording? _upload;
    private Exception? _uploadError;

    private readonly Lock _recordingLock = new();
    private readonly Stack<CommandRecording> _recordings = new();
    private int _recordingCount;

    // What all the recordings of the pool have room for
    private RecordingCapacity _recordingCapacity;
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
    /// Submits a command buffer that renders to the acquired image of a swapchain, after the updates made by this device until now.
    /// </summary>
    /// <param name="commandBuffer">The command buffer, whose recording is ended.</param>
    /// <param name="swapchain">The swapchain. It can then present the image.</param>
    /// <returns>A token to know when the GPU has completed the commands.</returns>
    /// <inheritdoc cref="Submit(in SubmitDescription)" path="/exception" />
    public SubmissionToken Submit(CommandBuffer commandBuffer, Swapchain swapchain)
    {
        ArgumentNullException.ThrowIfNull(commandBuffer);
        ArgumentNullException.ThrowIfNull(swapchain);
        return Submit(new SubmitDescription { CommandBuffers = [commandBuffer], Swapchain = swapchain });
    }

    /// <summary>
    /// Submits several command buffers to the GPU, after the updates made by this device until now. It costs less than several submissions.
    /// </summary>
    /// <param name="commandBuffers">The command buffers, in their order of execution.</param>
    /// <returns>A token to know when the GPU has completed all the commands.</returns>
    /// <inheritdoc cref="Submit(CommandBuffer)" path="/exception" />
    public SubmissionToken Submit(params ReadOnlySpan<CommandBuffer> commandBuffers) => Submit(new SubmitDescription { CommandBuffers = commandBuffers });

    /// <summary>
    /// Submits command buffers to the GPU, after the updates made by this device until now, with semaphores and external textures.
    /// </summary>
    /// <param name="description">What to submit.</param>
    /// <returns>A token to know when the GPU has completed all the commands.</returns>
    /// <remarks>
    /// <para>The GPU waits for the semaphores, takes the acquired textures, executes the command buffers, gives back the released textures, then signals the semaphores.</para>
    /// <para>A submission can wait for a value of a timeline semaphore that nothing has signaled yet. Until then, neither this submission nor the next ones progress, and
    /// <see cref="WaitForIdle"/> or the disposal of the device wait too.</para>
    /// <para>Keyed mutexes are acquired before submitting commands and semaphores. On failure, previously acquired mutexes are released with their original keys unless the device is lost.</para>
    /// </remarks>
    /// <exception cref="GraphicsException">
    /// A command buffer is not recorded, belongs to another device or cannot be submitted again. A command buffer uses an external texture that is not acquired. A texture is acquired
    /// twice, or released without being acquired. An image of a swapchain is used without this swapchain. A binary semaphore would wait without a signal, wait for a signal that depends on a
    /// timeline value that nothing has submitted yet, or be signaled twice. Or the driver failed.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value that signals a timeline semaphore is not above the ones that were already set, submitted or waited for, or a value is too far from the current one.
    /// </exception>
    /// <exception cref="InvalidOperationException">The swapchain has no acquired image, or its image is already submitted.</exception>
    /// <exception cref="TimeoutException">A keyed mutex in <see cref="SubmitDescription.AcquiredTextures"/> was not acquired before its timeout expired. No commands or semaphore operations are submitted and all states are restored.</exception>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    /// <exception cref="ObjectDisposedException">The device, a command buffer, a semaphore or a texture is disposed.</exception>
    public SubmissionToken Submit(scoped in SubmitDescription description)
    {
        ThrowIfDisposed();
        if (description.Swapchain is { } swapchain)
        {
            if (swapchain.Device != this) throw new GraphicsException("A swapchain can be used only by the device that created it.");
            return swapchain.Submit(description);
        }

        // A recording that the GPU has completed can then be submitted again
        Refresh();
        lock (_uploadLock)
        {
            EndUploads();
            return SubmitUnderUploadLock(description);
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
    /// Waits until the GPU has completed all that was submitted, and the updates made by this device until now. This includes what other Vulkan code has submitted to
    /// <see cref="VulkanDeviceInfo.GraphicsQueue"/>.
    /// </summary>
    /// <inheritdoc cref="Flush" path="/exception" />
    public void WaitForIdle() => Submit(new SubmitDescription { IsMarker = true }).Wait();

    /// <summary>
    /// Releases what the completed submissions used. Each submission does it: a call is useful only when nothing is submitted for some time.
    /// </summary>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    /// <exception cref="ObjectDisposedException">The device is disposed.</exception>
    public void Refresh()
    {
        ThrowIfDisposed();
        ReleaseCompleted(GetCompletedValue());
        UploadChunks.Trim();
        TransientChunks.Trim();
    }

    /// <summary>
    /// The number of the last submission. It only increases.
    /// </summary>
    internal ulong SubmittedValue => Volatile.Read(ref _submittedValue);

    internal void ThrowIfLost()
    {
        if (_isLost) throw new GraphicsDeviceLostException();
    }

    // The disposal has waited for everything
    internal bool IsCompleted(ulong value) => _isIdleForDispose || value <= Volatile.Read(ref _completedValue) || value <= GetCompletedValue();

    internal bool Wait(ulong value, ulong nanoseconds)
    {
        if (_isIdleForDispose) return true;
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

    /// <summary>
    /// It changes when the images of a swapchain are retired: the recordings must then check theirs. Most of the commands only compare it.
    /// </summary>
    internal int RetiredImagesVersion => Volatile.Read(ref _retiredImagesVersion);

    internal void OnImagesRetired() => Interlocked.Increment(ref _retiredImagesVersion);

    /// <summary>
    /// The clock that says how long the upload chunks are not used. Tests replace it before they use the device.
    /// </summary>
    internal TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <summary>
    /// The next native call that must fail, for the tests.
    /// </summary>
    internal NativeCall FailingCall { get; set; }

    /// <summary>
    /// Checks whether a test wants a call to fail: it is then not made.
    /// </summary>
    internal bool IsFailing(NativeCall call)
    {
        if (FailingCall != call) return false;
        FailingCall = NativeCall.None;
        return true;
    }

    internal CommandRecording RentRecording(CommandBufferBeginFlags flags)
    {
        CommandRecording? recording;
        RecordingCapacity capacity;
        lock (_recordingLock)
        {
            // There is always room for all the recordings, so that their return does not allocate
            if (!_recordings.TryPop(out recording)) _recordings.EnsureCapacity(++_recordingCount);
            capacity = _recordingCapacity;
        }
        if (recording is null)
        {
            recording = new CommandRecording(this);
            recording.EnsureCapacity(capacity);
        }
        try
        {
            recording.Begin(flags);
            return recording;
        }
        catch
        {
            recording.Destroy();
            throw;
        }
    }

    internal ulong GetNextGeneration() => Interlocked.Increment(ref _generation);

    internal void ReturnRecording(CommandRecording recording)
    {
        lock (_recordingLock)
        {
            _recordings.Push(recording);
            var capacity = recording.Capacity;
            if (capacity == _recordingCapacity) return;

            // Any of them can be the next one for the largest command buffer, also a long time after its first use. If each one grew only then, a later frame would allocate again.
            _recordingCapacity = RecordingCapacity.Max(_recordingCapacity, capacity);
            foreach (var other in _recordings) other.EnsureCapacity(_recordingCapacity);
        }
    }

    // Gets the recording of the updates. The caller has the lock of the uploads until it has recorded its commands.
    private CommandRecording GetUploadRecording()
    {
        ThrowIfUnusable();
        return _upload ??= RentRecording(CommandBufferBeginFlags.OneTime);
    }

    // When it returns true, the caller releases what is completed, once it does not have the lock any more
    private bool SubmitLargeUploads()
    {
        if (_upload is null || _upload.UploadedSize < MaxPendingUploadSize) return false;
        EndUploads();
        SubmitUnderUploadLock(default);
        return true;
    }

    private void EndUploads()
    {
        if (_upload is not { } upload) return;
        _upload = null;
        try
        {
            upload.End();
        }
        catch (Exception exception)
        {
            // The first layouts of the new textures are lost with the updates: no command can use these textures as it expects
            _uploadError = exception;
            upload.Release();
            throw;
        }
        _endedUploads.Add(upload);
    }

    private SubmissionToken SubmitUnderUploadLock(scoped in SubmitDescription description)
    {
        ThrowIfUnusable();
        CommandRecording? acquire = null;
        CommandRecording? release = null;
        try
        {
            _submitting.AddRange(_endedUploads);
            if (!description.AcquiredTextures.IsEmpty) _submitting.Add(acquire = RecordTransfers(description.AcquiredTextures, isAcquire: true));
            foreach (var commandBuffer in description.CommandBuffers)
            {
                ArgumentNullException.ThrowIfNull(commandBuffer);
                _submitting.Add(commandBuffer.GetRecordingToSubmit(this));
            }
            if (!description.ReleasedTextures.IsEmpty) _submitting.Add(release = RecordTransfers(description.ReleasedTextures, isAcquire: false));
            var token = SubmitRecordings(CollectionsMarshal.AsSpan(_submitting), description);

            // The submission has its own references. When it failed, the uploads stay here for the next one.
            foreach (var upload in _endedUploads) upload.Release();
            _endedUploads.Clear();
            return token;
        }
        finally
        {
            _submitting.Clear();
            acquire?.Release();
            release?.Release();
        }
    }

    private void ThrowIfUnusable()
    {
        if (_isLost) throw new GraphicsDeviceLostException();
        if (_uploadError is not null) throw new GraphicsException("The device cannot be used any more, because an earlier update of its resources has failed.", _uploadError);
    }

    private CommandRecording RecordTransfers(ReadOnlySpan<ExternalTextureTransfer> transfers, bool isAcquire)
    {
        var recording = RentRecording(CommandBufferBeginFlags.OneTime);
        try
        {
            recording.TransferTextures(transfers, isAcquire);
            recording.End();
            return recording;
        }
        catch
        {
            recording.Release();
            throw;
        }
    }

    private SubmissionToken SubmitRecordings(ReadOnlySpan<CommandRecording> recordings, scoped in SubmitDescription description)
    {
        var waits = description.WaitSemaphores;
        var signals = description.SignalSemaphores;
        lock (_queueLock)
        {
            // Another thread may have seen that the device is lost since the first check
            if (_isLost) throw new GraphicsDeviceLostException();
            if (recordings.IsEmpty && waits.IsEmpty && signals.IsEmpty && !description.IsMarker) return new SubmissionToken(this, _submittedValue);

            var value = _submittedValue + 1;
            var retainedCount = 0;
            var acquiredCount = 0;
            var releasedCount = 0;
            RemoveResolvedWaits();
            var unresolvedCount = _unresolvedWaits.Count;
            try
            {
                Util.EnsureArrayMinimumSize(ref _commandBufferInfos, recordings.Length);
                Util.EnsureArrayMinimumSize(ref _semaphoreInfos, waits.Length + signals.Length);
                if (!description.AcquiredTextures.IsEmpty)
                {
                    Util.EnsureArrayMinimumSize(ref _acquireMutexMemories, description.AcquiredTextures.Length);
                    Util.EnsureArrayMinimumSize(ref _acquireMutexKeys, description.AcquiredTextures.Length);
                    Util.EnsureArrayMinimumSize(ref _acquireMutexTimeouts, description.AcquiredTextures.Length);
                }
                if (!description.ReleasedTextures.IsEmpty)
                {
                    Util.EnsureArrayMinimumSize(ref _releaseMutexMemories, description.ReleasedTextures.Length);
                    Util.EnsureArrayMinimumSize(ref _releaseMutexKeys, description.ReleasedTextures.Length);
                }
                _changedSemaphores.EnsureCapacity(waits.Length + signals.Length);
                _unresolvedWaits.EnsureCapacity(unresolvedCount + waits.Length);

                for (; retainedCount < recordings.Length; retainedCount++)
                {
                    recordings[retainedCount].AddSubmission();
                    _commandBufferInfos[retainedCount] = new VkCommandBufferSubmitInfo { commandBuffer = recordings[retainedCount].CommandBuffer };
                }

                var acquireMutexCount = 0;
                for (; acquiredCount < description.AcquiredTextures.Length; acquiredCount++)
                {
                    ref readonly var transfer = ref description.AcquiredTextures[acquiredCount];
                    var texture = transfer.Texture;
                    ThrowIfImageOfOtherSwapchain(texture, description.SwapchainTexture);
                    if (texture.IsAcquired) throw new GraphicsException("An external texture is acquired twice.");
                    if (transfer.IsKeyedAcquire)
                    {
                        AddKeyedMutexAcquire(texture, transfer.KeyedMutexKey, transfer.KeyedMutexTimeoutMilliseconds, ref acquireMutexCount);
                    }
                    texture.IsAcquired = true;
                }
                foreach (var recording in recordings)
                {
                    foreach (var texture in recording.Resources.GuardedTextures)
                    {
                        ThrowIfImageOfOtherSwapchain(texture, description.SwapchainTexture);
                        if (texture is { IsExternal: true, IsAcquired: false }) throw new GraphicsException("A command buffer uses an external texture that is not acquired.");
                    }
                }
                var releaseMutexCount = 0;
                for (; releasedCount < description.ReleasedTextures.Length; releasedCount++)
                {
                    ref readonly var transfer = ref description.ReleasedTextures[releasedCount];
                    var texture = transfer.Texture;
                    ThrowIfImageOfOtherSwapchain(texture, description.SwapchainTexture);
                    if (!texture.IsAcquired) throw new GraphicsException("An external texture is released, but it is not acquired.");
                    if (transfer.IsKeyedRelease)
                    {
                        AddKeyedMutexRelease(texture, transfer.KeyedMutexKey, ref releaseMutexCount);
                    }
                    texture.IsAcquired = false;
                }

                for (var i = 0; i < waits.Length; i++) PrepareSemaphore(waits[i], isWait: true, value, i);
                for (var i = 0; i < signals.Length; i++) PrepareSemaphore(signals[i], isWait: false, value, waits.Length + i);

                // Nothing can fail once the GPU has the commands
                _pending.EnsureCapacity(_pending.Count + recordings.Length + _changedSemaphores.Count);
                var result = SubmitNative(recordings.Length, waits.Length, signals.Length, acquireMutexCount, releaseMutexCount, value);

                // When the device is lost, the GPU may still use what was submitted: it is released with the device
                if (result == VK_SUCCESS || result == VK_ERROR_DEVICE_LOST)
                {
                    Volatile.Write(ref _submittedValue, value);
                    foreach (var recording in recordings) _pending.Enqueue(new PendingReference(value, recording, null));
                    foreach (var (semaphore, _) in _changedSemaphores) _pending.Enqueue(new PendingReference(value, null, semaphore));
                    retainedCount = 0;
                    acquiredCount = 0;
                    releasedCount = 0;
                    unresolvedCount = _unresolvedWaits.Count;
                    _changedSemaphores.Clear();
                }
                if (result == VK_TIMEOUT) throw new TimeoutException("Timed out waiting to acquire a Direct3D 11 keyed mutex.");
                CheckDeviceResult(result, "Unable to submit command buffers.");
                return new SubmissionToken(this, value);
            }
            catch
            {
                for (var i = _changedSemaphores.Count - 1; i >= 0; i--)
                {
                    var (semaphore, oldState) = _changedSemaphores[i];
                    semaphore.Restore(oldState);
                    semaphore.ReleaseReference();
                }
                _changedSemaphores.Clear();
                _unresolvedWaits.RemoveRange(unresolvedCount, _unresolvedWaits.Count - unresolvedCount);
                for (var i = 0; i < releasedCount; i++) description.ReleasedTextures[i].Texture.IsAcquired = true;
                for (var i = 0; i < acquiredCount; i++) description.AcquiredTextures[i].Texture.IsAcquired = false;
                for (var i = 0; i < retainedCount; i++) recordings[i].CancelSubmission();
                throw;
            }
        }
    }

    // The images of a swapchain belong to its target, except the one that it has acquired, in its own submission
    private static void ThrowIfImageOfOtherSwapchain(Texture texture, Texture? swapchainTexture)
    {
        if (texture.Owner is not null && texture != swapchainTexture)
        {
            throw new GraphicsException("The image of a swapchain can be used only while it is acquired, by the submission with this swapchain. After a resize, the command buffers must be recorded again.");
        }
    }

    private void PrepareSemaphore(in SemaphoreOperation operation, bool isWait, ulong submission, int index)
    {
        var semaphore = operation.Semaphore ?? throw new ArgumentException("A wait or a signal has no semaphore.");
        if (semaphore.Device != this) throw new GraphicsException("A semaphore can be used only by the device that created it.");

        var value = operation.Value;
        semaphore.AddReference();
        try
        {
            var isResolved = true;
            var oldState = isWait ? semaphore.PrepareWait(submission, ref value, out isResolved) : semaphore.PrepareSignal(submission, value);
            _changedSemaphores.Add((semaphore, oldState));
            if (!isResolved) _unresolvedWaits.Add((semaphore, value, submission));
        }
        catch
        {
            semaphore.ReleaseReference();
            throw;
        }

        // An external texture changes hands with the semaphores: all the commands must wait for it
        _semaphoreInfos[index] = new VkSemaphoreSubmitInfo { semaphore = semaphore.VkSemaphore, value = value, stageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT };
    }

    private void AddKeyedMutexAcquire(Texture texture, ulong key, uint timeoutMs, ref int count)
    {
        ValidateKeyedMutexTexture(texture);
        _acquireMutexMemories[count] = texture.Memory.Block!.Memory;
        _acquireMutexKeys[count] = key;
        _acquireMutexTimeouts[count] = timeoutMs;
        count++;
    }

    private void AddKeyedMutexRelease(Texture texture, ulong key, ref int count)
    {
        ValidateKeyedMutexTexture(texture);
        _releaseMutexMemories[count] = texture.Memory.Block!.Memory;
        _releaseMutexKeys[count] = key;
        count++;
    }

    internal void ValidateKeyedMutexTexture(Texture texture)
    {
        if ((Features & GraphicsFeatures.Win32KeyedMutex) == 0)
        {
            throw new GraphicsException($"Keyed mutex synchronization requires {nameof(GraphicsFeatures)}.{nameof(GraphicsFeatures.Win32KeyedMutex)}.");
        }
        if (texture.ImportHandleType != ExternalMemoryHandleType.D3D11Texture || texture.Memory.Block is null)
        {
            throw new GraphicsException($"Keyed mutex synchronization can only be used with a texture imported by {nameof(TextureImportDescription)}.{nameof(TextureImportDescription.FromD3D11Texture)}.");
        }
    }

    private VkResult SubmitNative(int recordingCount, int waitCount, int signalCount, int acquireMutexCount, int releaseMutexCount, ulong value)
    {
        var signal = new VkSemaphoreSubmitInfo { semaphore = _timeline, value = value, stageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT };
        fixed (VkCommandBufferSubmitInfo* commandBuffers = _commandBufferInfos)
        fixed (VkSemaphoreSubmitInfo* semaphores = _semaphoreInfos)
        fixed (VkDeviceMemory* acquireSyncs = _acquireMutexMemories)
        fixed (ulong* acquireKeys = _acquireMutexKeys)
        fixed (uint* acquireTimeouts = _acquireMutexTimeouts)
        fixed (VkDeviceMemory* releaseSyncs = _releaseMutexMemories)
        fixed (ulong* releaseKeys = _releaseMutexKeys)
        {
            var keyedMutex = new VkWin32KeyedMutexAcquireReleaseInfoKHR
            {
                releaseCount = (uint)releaseMutexCount,
                pReleaseSyncs = releaseMutexCount > 0 ? releaseSyncs : null,
                pReleaseKeys = releaseMutexCount > 0 ? releaseKeys : null,
            };
            var submits = stackalloc VkSubmitInfo2[2];
            submits[0] = new VkSubmitInfo2
            {
                pNext = releaseMutexCount > 0 ? &keyedMutex : null,
                waitSemaphoreInfoCount = (uint)waitCount,
                pWaitSemaphoreInfos = semaphores,
                commandBufferInfoCount = (uint)recordingCount,
                pCommandBufferInfos = commandBuffers,
                signalSemaphoreInfoCount = (uint)signalCount,
                pSignalSemaphoreInfos = semaphores + waitCount
            };

            // The signals of one batch are not ordered between them: a token that is completed must say that the semaphores and keyed mutex releases of the caller are done too
            var last = signalCount == 0 && releaseMutexCount == 0 ? 0u : 1u;
            if (last == 1) submits[1] = new VkSubmitInfo2();
            submits[last].signalSemaphoreInfoCount = 1;
            submits[last].pSignalSemaphoreInfos = &signal;

            // Validation layers (1.4.304) record every batch before calling the driver and do not undo
            // pending commands or signals on VK_TIMEOUT. Keep them out of the call that can time out.
            // One call per key also tells us exactly which mutexes to give back on failure.
            var acquired = 0;
            for (; acquired < acquireMutexCount; acquired++)
            {
                var acquire = new VkWin32KeyedMutexAcquireReleaseInfoKHR
                {
                    acquireCount = 1,
                    pAcquireSyncs = acquireSyncs + acquired,
                    pAcquireKeys = acquireKeys + acquired,
                    pAcquireTimeouts = acquireTimeouts + acquired
                };
                var submit = new VkSubmitInfo2 { pNext = &acquire };
                var result = vkQueueSubmit2(VkQueue, 1, &submit);
                if (result != VK_SUCCESS) return UndoKeyedAcquires(result, acquired, acquireSyncs, acquireKeys);
            }

            var submitted = IsFailing(NativeCall.QueueSubmit) ? VK_ERROR_OUT_OF_HOST_MEMORY
                : IsFailing(NativeCall.QueueSubmitTimeout) ? VK_TIMEOUT
                : vkQueueSubmit2(VkQueue, last + 1, submits);
            return submitted == VK_SUCCESS ? submitted : UndoKeyedAcquires(submitted, acquired, acquireSyncs, acquireKeys);
        }
    }

    private VkResult UndoKeyedAcquires(VkResult failure, int count, VkDeviceMemory* memories, ulong* keys)
    {
        if (count == 0 || failure == VK_ERROR_DEVICE_LOST) return failure;

        // The commands did not run. Restore the producer's keys, not the consumer's release keys.
        var release = new VkWin32KeyedMutexAcquireReleaseInfoKHR
        {
            releaseCount = (uint)count,
            pReleaseSyncs = memories,
            pReleaseKeys = keys
        };
        var submit = new VkSubmitInfo2 { pNext = &release };
        var result = vkQueueSubmit2(VkQueue, 1, &submit);
        return result == VK_SUCCESS ? failure : result;
    }

    /// <summary>
    /// Says whether a submission, or an earlier one, waits for a timeline value that nothing has submitted yet. The caller has the lock of the queue.
    /// </summary>
    /// <param name="submission">The number of the submission.</param>
    /// <param name="includesShared">True to also have the waits for a semaphore shared by an opaque handle, whose signal can be submitted by the other side.</param>
    internal bool HasUnresolvedWait(ulong submission, bool includesShared)
    {
        // The list does not change here: a submission that fails removes what it has added at the end
        foreach (var wait in _unresolvedWaits)
        {
            if (wait.Submission <= submission && (includesShared || !wait.Semaphore.IsShared) && !IsResolved(wait)) return true;
        }
        return false;
    }

    // A semaphore of the list is alive as long as its submission is not completed
    private void RemoveResolvedWaits()
    {
        for (var i = _unresolvedWaits.Count - 1; i >= 0; i--)
        {
            if (IsResolved(_unresolvedWaits[i])) _unresolvedWaits.RemoveAt(i);
        }
    }

    private bool IsResolved(in (GraphicsSemaphore Semaphore, ulong Value, ulong Submission) wait)
        => wait.Submission <= Volatile.Read(ref _completedValue) || wait.Semaphore.GetCurrentValue() >= wait.Value;

    /// <summary>
    /// Submits nothing but a value to wait for: when it is completed, the queue has executed all that was given to it before, the presents included.
    /// </summary>
    /// <returns>The value, or 0 if it failed.</returns>
    internal ulong TrySubmitMarker()
    {
        lock (_queueLock)
        {
            if (_isLost) return 0;
            var value = _submittedValue + 1;
            var result = SubmitNative(0, 0, 0, 0, 0, value);
            if (result is VK_SUCCESS or VK_ERROR_DEVICE_LOST) Volatile.Write(ref _submittedValue, value);
            return IsSuccess(result) ? value : 0;
        }
    }

    /// <summary>
    /// Checks whether the queue has executed a submission. It is <c>false</c>, without an exception, when the device is lost.
    /// </summary>
    internal bool IsExecuted(ulong value)
    {
        if (value <= Volatile.Read(ref _completedValue)) return true;
        return !_isLost && IsSuccess(vkGetSemaphoreCounterValue(VkDevice, _timeline, out var completed)) && value <= completed;
    }

    /// <summary>
    /// Checks the result of a function that can lose the device, where an exception is not possible.
    /// </summary>
    internal bool IsSuccess(VkResult result)
    {
        if (result == VK_ERROR_DEVICE_LOST) _isLost = true;
        return result == VK_SUCCESS;
    }

    /// <summary>
    /// Disposes an object with the device, because nothing says that the GPU or the window system does not use it any more.
    /// </summary>
    internal void DisposeWithDevice(IDisposable resource)
    {
        lock (_queueLock) _abandoned.Add(resource);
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

    // The references are released outside of the lock, because they can destroy resources
    private void ReleaseCompleted(ulong completedValue)
    {
        while (true)
        {
            PendingReference pending;
            lock (_queueLock)
            {
                if (!_pending.TryPeek(out pending) || pending.Value > completedValue) return;
                _pending.Dequeue();

                // Another thread that sees the queue without the submission can submit the recording again
                pending.Recording?.CompleteSubmission();
            }
            pending.Recording?.Release();
            pending.Semaphore?.ReleaseReference();
        }
    }

    private VkSemaphore CreateTimeline()
    {
        var type = new VkSemaphoreTypeCreateInfo { semaphoreType = VK_SEMAPHORE_TYPE_TIMELINE };
        var info = new VkSemaphoreCreateInfo { pNext = &type };
        vkCreateSemaphore(VkDevice, info, null, out var semaphore).VkCheck("Unable to create a semaphore.");
        return semaphore;
    }

    /// <summary>
    /// True when the device is being disposed: the GPU has finished with everything, or is lost.
    /// </summary>
    internal bool IsIdleForDispose => _isIdleForDispose;

    // It also ends when the device is lost. With another error, nothing says that the GPU does not use the resources any more.
    private void WaitBeforeDispose()
    {
        lock (_disposeLock)
        {
            // Another thread may already be destroying the device
            if (_isIdleForDispose || VkDevice == default) return;

            // A constructor that fails before that has submitted nothing, and nobody could call this again if the wait failed. Later, the caller or other Vulkan code can have used the queue.
            var result = !_isUsable ? VK_SUCCESS : IsFailing(NativeCall.WaitDeviceIdle) ? VK_ERROR_OUT_OF_HOST_MEMORY : vkDeviceWaitIdle(VkDevice);
            if (result != VK_ERROR_DEVICE_LOST) result.VkCheck("Unable to wait for the end of the commands: the device is not disposed.");
            _isIdleForDispose = true;
        }
    }

    private void DestroySubmissions()
    {
        ReleaseCompleted(ulong.MaxValue);
        foreach (var resource in _abandoned) resource.Dispose();

        // What was updated and never submitted
        if (_upload is not null) _endedUploads.Add(_upload);
        foreach (var upload in _endedUploads) upload.Release();
        foreach (var recording in _recordings) recording.Destroy();
        vkDestroySemaphore(VkDevice, _timeline, null);
    }

    /// <summary>
    /// What a submission keeps alive until the GPU has completed it: a recording or a semaphore.
    /// </summary>
    private readonly record struct PendingReference(ulong Value, CommandRecording? Recording, GraphicsSemaphore? Semaphore);
}
