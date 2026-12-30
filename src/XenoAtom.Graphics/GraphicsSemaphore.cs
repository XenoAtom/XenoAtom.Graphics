// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// Orders the submissions of a <see cref="GraphicsDevice"/> with the ones of another device, API or process, or with a display. The submissions of one device do not need it: they
/// are already ordered.
/// </summary>
/// <remarks>
/// <para>It owns the native semaphore. It can be disposed as soon as it is submitted: the native semaphore lives until the GPU has completed the submissions that use it.</para>
/// <para>All the members can be used from any thread.</para>
/// </remarks>
public sealed unsafe class GraphicsSemaphore : GraphicsDeviceObject
{
    /// <summary>
    /// What the library knows of a binary semaphore. It is protected by the lock of the queue.
    /// </summary>
    internal enum PayloadKind : byte
    {
        /// <summary>A wait would never end.</summary>
        Unsignaled,

        /// <summary>A submission signals it, or it was signaled by the outside.</summary>
        Signaled,

        /// <summary>It is shared by an opaque handle: the other side can signal it and wait for it.</summary>
        Shared,

        /// <summary>An export failed: the driver does not say what happened to the signal.</summary>
        Faulted
    }

    /// <summary>
    /// The part of the state that a submission changes.
    /// </summary>
    internal struct SubmissionState
    {
        public PayloadKind Payload;

        // The signal is the one of an imported sync file, and not of the semaphore itself
        public bool IsTemporary;

        // The last submission that signals the semaphore, or 0 when the signal comes from the outside or is consumed
        public ulong SignalSubmission;

        // The last submission that uses the semaphore
        public ulong LastSubmission;

        // The last submission that waits for the semaphore
        public ulong LastWaitSubmission;

        // The highest values that the submissions set in a timeline semaphore, and wait for
        public ulong LastSignalValue;
        public ulong LastWaitValue;
    }

    internal VkSemaphore VkSemaphore { get; private set; }
    private readonly ExternalSemaphoreHandleType? _exportType;

    // All of this is protected by the lock of the queue
    private SubmissionState _state;
    private bool _isWin32HandleExported;
    private bool _isImported;

    // The last kind of handle that the driver can import in this semaphore
    private ExternalSemaphoreHandleType? _importableType;
    private int _hostWaitCount;

    // The values that the pending submissions will set in a timeline semaphore, in increasing order. It can also contain values that are already reached.
    private readonly List<(ulong Value, ulong Submission)> _pendingSignals = new();

    // The values of a timeline semaphore that submissions wait for, in the order of the submissions. It can also contain submissions that are already completed.
    private readonly List<(ulong Value, ulong Submission)> _pendingWaits = new();

    internal GraphicsSemaphore(GraphicsDevice device, in SemaphoreDescription description) : base(device)
    {
        Kind = description.Kind;
        _exportType = description.ExportType;
        try
        {
            if (_exportType is { } exportType)
            {
                if (exportType == ExternalSemaphoreHandleType.D3D11Fence && Kind != SemaphoreKind.Timeline)
                {
                    throw new InvalidOperationException("A Direct3D fence can be exported only from a timeline semaphore.");
                }
                if (exportType == ExternalSemaphoreHandleType.MTLSharedEvent && Kind != SemaphoreKind.Timeline)
                {
                    throw new InvalidOperationException("A Metal shared event can be exported only from a timeline semaphore.");
                }
                ThrowIfNotSupported(exportType);
                if (!device.Adapter.GetExternalSemaphoreProperties(Kind, exportType).IsExportable)
                {
                    throw new GraphicsException($"The device cannot export a {Kind} semaphore as {exportType}.");
                }
            }

            var type = new VkSemaphoreTypeCreateInfo { semaphoreType = Kind == SemaphoreKind.Timeline ? VK_SEMAPHORE_TYPE_TIMELINE : VK_SEMAPHORE_TYPE_BINARY, initialValue = Kind == SemaphoreKind.Timeline ? description.InitialValue : 0 };
            var export = new VkExportSemaphoreCreateInfo();
            var metal = new VkExportMetalObjectCreateInfoEXT { exportObjectType = VK_EXPORT_METAL_OBJECT_TYPE_METAL_SHARED_EVENT_BIT_EXT };
            if (_exportType == ExternalSemaphoreHandleType.MTLSharedEvent)
            {
                type.pNext = &metal;
            }
            else if (_exportType is { } handleType)
            {
                export.handleTypes = GraphicsAdapter.ToVulkan(handleType);
                type.pNext = &export;
            }
            var info = new VkSemaphoreCreateInfo { pNext = &type };
            device.CheckDeviceResult(vkCreateSemaphore(device.VkDevice, info, null, out var semaphore), "Unable to create a semaphore.");
            VkSemaphore = semaphore;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the native <c>VkSemaphore</c>, owned by this object. Importing a Metal shared event replaces this handle.
    /// </summary>
    public nint Handle => VkSemaphore.Value.Handle;

    /// <summary>
    /// Gets the kind of the semaphore.
    /// </summary>
    public SemaphoreKind Kind { get; }

    /// <summary>
    /// Gets the current value of a timeline semaphore.
    /// </summary>
    /// <exception cref="InvalidOperationException">The semaphore is a binary one.</exception>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    /// <exception cref="ObjectDisposedException">The semaphore is disposed.</exception>
    public ulong Value
    {
        get
        {
            ThrowIfNotTimeline();
            AddReference();
            try
            {
                lock (Device.QueueLock) return GetCurrentValue();
            }
            finally
            {
                ReleaseReference();
            }
        }
    }

    /// <summary>
    /// Sets the value of a timeline semaphore from the CPU.
    /// </summary>
    /// <param name="value">The new value, above the current one and below the ones that the pending submissions will set.</param>
    /// <remarks>
    /// When a pending submission will set a higher value, something must keep it after this signal: this submission or an earlier one waits for a value, of this semaphore or of another one,
    /// that the CPU has not set yet. If it waits for a semaphore shared by an opaque handle, be sure that the other side does not signal it before the end of this call.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The semaphore is a binary one, or a pending submission can set a higher value at any time.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The value is not above the current one, not below the ones of the pending submissions, or too far from the current one.</exception>
    /// <exception cref="GraphicsException">The driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The semaphore is disposed.</exception>
    public void Signal(ulong value)
    {
        ThrowIfNotTimeline();
        AddReference();
        try
        {
            lock (Device.QueueLock)
            {
                var current = GetCurrentValue();
                RemoveReachedSignals(current);
                if (value <= current || (_pendingSignals.Count > 0 && value >= _pendingSignals[0].Value)) ThrowInvalidValue(value);
                if (_pendingSignals.Count > 0 && !Device.HasUnresolvedWait(_pendingSignals[0].Submission, includesShared: true))
                {
                    throw new InvalidOperationException("The CPU cannot signal a value while a pending submission, which waits for nothing that the CPU does, can set a higher one at any time.");
                }
                ThrowIfTooFar(value, current);
                var info = new VkSemaphoreSignalInfo { semaphore = VkSemaphore, value = value };
                Device.CheckDeviceResult(vkSignalSemaphore(Device.VkDevice, info), "Unable to signal a semaphore.");
            }
        }
        finally
        {
            ReleaseReference();
        }
    }

    /// <summary>
    /// Waits on the CPU until a timeline semaphore has a value.
    /// </summary>
    /// <param name="value">The value to wait for.</param>
    /// <param name="timeout">The maximum time to wait. <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> to wait without a limit.</param>
    /// <returns><c>true</c> if the semaphore has the value or a higher one, <c>false</c> if the time is over.</returns>
    /// <exception cref="InvalidOperationException">The semaphore is a binary one.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The timeout is negative.</exception>
    /// <exception cref="GraphicsDeviceLostException">The device is lost.</exception>
    /// <exception cref="ObjectDisposedException">The semaphore is disposed.</exception>
    public bool Wait(ulong value, TimeSpan timeout)
    {
        ThrowIfNotTimeline();
        var nanoseconds = Util.ToNanoseconds(timeout);

        // The semaphore can be disposed during the wait, but it cannot become another one
        AddReference();
        lock (Device.QueueLock) _hostWaitCount++;
        try
        {
            var semaphore = VkSemaphore;
            var info = new VkSemaphoreWaitInfo { semaphoreCount = 1, pSemaphores = &semaphore, pValues = &value };
            var result = vkWaitSemaphores(Device.VkDevice, info, nanoseconds);
            if (result == VK_TIMEOUT) return false;
            Device.CheckDeviceResult(result, "Unable to wait for a semaphore.");
            return true;
        }
        finally
        {
            lock (Device.QueueLock) _hostWaitCount--;
            ReleaseReference();
        }
    }

    /// <summary>
    /// Exports the semaphore with the handle type of <see cref="SemaphoreDescription.ExportType"/>.
    /// </summary>
    /// <returns>
    /// The handle, to be closed by the caller. Release each exported <c>MTLSharedEvent</c> with <c>objc_release</c>.
    /// For <see cref="ExternalSemaphoreHandleType.SyncFd"/>, it can be -1: the signal is already done and there is nothing to wait for.
    /// </returns>
    /// <remarks>
    /// <para>A sync file is one signal of the semaphore: it is exported after the submission that signals it, each time. The semaphore is then unsignaled, as after a wait, and can be
    /// signaled again.</para>
    /// <para>An opaque handle is the semaphore itself: it is exported once, and the values or the signals are then shared.</para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The semaphore was not created to be exported or is itself imported, a sync file is imported in it, a thread waits for it, no submission signals it (sync file), the submission waits for a timeline value that nothing has submitted yet
    /// (sync file, see <see cref="GraphicsDevice.Submit(in SubmitDescription)"/>), or the export of its Windows handle was already tried.
    /// </exception>
    /// <exception cref="GraphicsException">The driver failed. A semaphore whose sync file cannot be exported can then only be disposed.</exception>
    /// <exception cref="ObjectDisposedException">The semaphore is disposed.</exception>
    public nint ExportHandle()
    {
        ThrowIfDisposed();
        if (_exportType is not { } exportType) throw new InvalidOperationException($"The semaphore was not created with {nameof(SemaphoreDescription)}.{nameof(SemaphoreDescription.ExportType)}.");

        AddReference();
        try
        {
            lock (Device.QueueLock) return ExportHandle(exportType);
        }
        finally
        {
            ReleaseReference();
        }
    }

    // The caller has the lock of the queue
    private nint ExportHandle(ExternalSemaphoreHandleType exportType)
    {
        // The driver may not be able to export the handle type of the import in another one
        if (_isImported || _state.IsTemporary) throw new InvalidOperationException("An imported semaphore cannot be exported.");
        if (_hostWaitCount != 0) throw new InvalidOperationException("A thread waits for the semaphore.");
        if (exportType == ExternalSemaphoreHandleType.SyncFd)
        {
            ThrowIfFaulted();
            if (_state.Payload != PayloadKind.Signaled || _state.SignalSubmission == 0) throw new InvalidOperationException("A sync file can be exported only after the submission that signals the semaphore.");
            if (Device.HasUnresolvedWait(_state.SignalSubmission, includesShared: false))
            {
                throw new InvalidOperationException("A sync file cannot be exported while its submission, or an earlier one, waits for a timeline value that nothing has submitted yet.");
            }
        }

        nint handle;
        VkResult result;
        if (exportType == ExternalSemaphoreHandleType.MTLSharedEvent)
        {
            var shared = new VkExportMetalSharedEventInfoEXT { semaphore = VkSemaphore };
            var objects = new VkExportMetalObjectsInfoEXT { pNext = &shared };
            Device.ExternalFunctions.vkExportMetalObjectsEXT.Invoke(Device.VkDevice, &objects);
            if (shared.mtlSharedEvent.Value == null) throw new GraphicsException("The driver did not export a Metal shared event.");
            handle = MetalObjects.objc_retain((nint)shared.mtlSharedEvent.Value);
            result = VK_SUCCESS;
        }
        else if (exportType is ExternalSemaphoreHandleType.OpaqueWin32 or ExternalSemaphoreHandleType.D3D11Fence)
        {
            if (_isWin32HandleExported) throw new InvalidOperationException("The Windows handle of a semaphore can be exported only once: duplicate it with DuplicateHandle.");
            var info = new VkSemaphoreGetWin32HandleInfoKHR { semaphore = VkSemaphore, handleType = GraphicsAdapter.ToVulkan(exportType) };

            // Vulkan allows a single call, even when it fails
            _isWin32HandleExported = true;
            result = Device.ExternalFunctions.vkGetSemaphoreWin32HandleKHR.Invoke(Device.VkDevice, &info, &handle);
        }
        else
        {
            var info = new VkSemaphoreGetFdInfoKHR { semaphore = VkSemaphore, handleType = GraphicsAdapter.ToVulkan(exportType) };
            int fd;
            result = Device.ExternalFunctions.vkGetSemaphoreFdKHR.Invoke(Device.VkDevice, &info, &fd);
            handle = fd;
        }

        if (exportType == ExternalSemaphoreHandleType.SyncFd)
        {
            _state.Payload = result == VK_SUCCESS ? PayloadKind.Unsignaled : PayloadKind.Faulted;
        }
        else if (result == VK_SUCCESS)
        {
            _state.Payload = PayloadKind.Shared;
        }
        Device.CheckDeviceResult(result, "Unable to export a semaphore.");
        return handle;
    }

    /// <summary>
    /// Imports a semaphore of another device, API or process.
    /// </summary>
    /// <param name="handleType">The kind of the handle.</param>
    /// <param name="handle">The handle. It still belongs to the caller, who can close it after this call. For a sync file, it can be -1: a signal that is already done.</param>
    /// <remarks>
    /// <para>A sync file gives one signal to a binary semaphore, for the next submission that waits for it. Then the semaphore can import another one, once this submission is completed.</para>
    /// <para>A Metal shared event must be a live <c>id&lt;MTLSharedEvent&gt;</c>. Import it in a timeline semaphore while the event is idle.
    /// This replaces <see cref="Handle"/> and preserves the event value. The caller can release its reference after the call.</para>
    /// <para>An opaque handle makes this semaphore the same as the exported one, which must have the same <see cref="Kind"/>.</para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// A submission that uses the semaphore is not completed, a thread waits for it, or a sync file is imported in a semaphore that is a timeline one, is already signaled or is shared by
    /// an opaque handle, or a Metal shared event or Direct3D fence is imported in a binary semaphore.
    /// </exception>
    /// <exception cref="GraphicsException">The feature that the handle requires is not enabled, the adapter cannot import it in this kind of semaphore, or the driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The semaphore is disposed.</exception>
    public void ImportHandle(ExternalSemaphoreHandleType handleType, nint handle)
    {
        ThrowIfDisposed();
        if (handleType == ExternalSemaphoreHandleType.D3D11Fence && Kind != SemaphoreKind.Timeline)
        {
            throw new InvalidOperationException("A Direct3D fence can be imported only in a timeline semaphore.");
        }
        if (handleType == ExternalSemaphoreHandleType.MTLSharedEvent && Kind != SemaphoreKind.Timeline)
        {
            throw new InvalidOperationException("A Metal shared event can be imported only in a timeline semaphore.");
        }
        ThrowIfNotSupported(handleType);
        var isSyncFile = handleType == ExternalSemaphoreHandleType.SyncFd;
        if (isSyncFile && Kind != SemaphoreKind.Binary) throw new InvalidOperationException("A sync file can be imported only in a binary semaphore.");

        AddReference();
        try
        {
            lock (Device.QueueLock)
            {
                ThrowIfFaulted();
                if (_importableType != handleType)
                {
                    if (!Device.Adapter.GetExternalSemaphoreProperties(Kind, handleType).IsImportable) throw new GraphicsException($"The adapter cannot import {nameof(ExternalSemaphoreHandleType)}.{handleType} in a {Kind} semaphore.");
                    _importableType = handleType;
                }
                if (!Device.IsCompleted(_state.LastSubmission)) throw new InvalidOperationException("A submission that uses the semaphore is not completed.");
                if (_hostWaitCount != 0) throw new InvalidOperationException("A thread waits for the semaphore.");

                // The wait for a sync file gives back to the semaphore the state that it had before the import: only an unsignaled one is useful
                if (isSyncFile && _state.Payload != PayloadKind.Unsignaled) throw new InvalidOperationException("A sync file cannot be imported in a semaphore that is already signaled, or shared by an opaque handle.");

                VkResult result;
                if (handleType == ExternalSemaphoreHandleType.MTLSharedEvent)
                {
                    ImportSharedEvent(handle);
                    result = VK_SUCCESS;
                }
                else if (handleType is ExternalSemaphoreHandleType.OpaqueWin32 or ExternalSemaphoreHandleType.D3D11Fence)
                {
                    if (handle == 0 || handle == -1) throw new GraphicsException("The Windows handle is invalid.");
                    var info = new VkImportSemaphoreWin32HandleInfoKHR { semaphore = VkSemaphore, handleType = GraphicsAdapter.ToVulkan(handleType), handle = handle };
                    result = Device.ExternalFunctions.vkImportSemaphoreWin32HandleKHR.Invoke(Device.VkDevice, &info);
                    if (result == VK_ERROR_INVALID_EXTERNAL_HANDLE && handleType == ExternalSemaphoreHandleType.D3D11Fence)
                    {
                        throw new GraphicsException("The Windows handle is not a valid shared Direct3D fence handle.");
                    }
                }
                else
                {
                    // A successful import takes the descriptor
                    var fd = isSyncFile && handle == -1 ? -1 : FileDescriptor.Duplicate(handle);
                    var info = new VkImportSemaphoreFdInfoKHR { semaphore = VkSemaphore, handleType = GraphicsAdapter.ToVulkan(handleType), fd = fd };
                    if (isSyncFile) info.flags = VK_SEMAPHORE_IMPORT_TEMPORARY_BIT;
                    result = Device.ExternalFunctions.vkImportSemaphoreFdKHR.Invoke(Device.VkDevice, &info);
                    if (result != VK_SUCCESS && fd >= 0) FileDescriptor.Close(fd);
                }
                Device.CheckDeviceResult(result, "Unable to import a semaphore.");
                if (isSyncFile)
                {
                    _state.Payload = PayloadKind.Signaled;
                    _state.IsTemporary = true;
                    _state.SignalSubmission = 0;
                }
                else
                {
                    // What is known of the previous semaphore does not hold for this one
                    _state = new SubmissionState { Payload = PayloadKind.Shared, LastSubmission = _state.LastSubmission };
                    _pendingSignals.Clear();
                    _pendingWaits.Clear();
                    _isImported = true;
                }
            }
        }
        finally
        {
            ReleaseReference();
        }
    }

    // VK_EXT_metal_objects imports at creation only. The queue lock and the checks above exclude pending uses.
    private void ImportSharedEvent(nint handle)
    {
        if (handle is 0 or -1) throw new GraphicsException("The Metal shared event is invalid.");
        var shared = new VkImportMetalSharedEventInfoEXT { mtlSharedEvent = (void*)handle };
        // Vulkan writes initialValue to the event even when importing a populated timeline.
        var type = new VkSemaphoreTypeCreateInfo
        {
            pNext = &shared, semaphoreType = VK_SEMAPHORE_TYPE_TIMELINE, initialValue = MetalObjects.GetSignaledValue(handle)
        };
        var info = new VkSemaphoreCreateInfo { pNext = &type };
        Device.CheckDeviceResult(vkCreateSemaphore(Device.VkDevice, info, null, out var replacement), "Unable to import a Metal shared event.");
        var old = VkSemaphore;
        VkSemaphore = replacement;
        vkDestroySemaphore(Device.VkDevice, old, null);
        if (Name is { } name && Device.Adapter.Manager.IsDebugEnabled) SetNativeName(name);
    }

    /// <summary>
    /// Changes the state for a submission that waits for the semaphore, and returns the old one. The caller has the lock of the queue, and a reference on the semaphore.
    /// </summary>
    /// <param name="submission">The number of the submission.</param>
    /// <param name="value">The value of a timeline semaphore. A value that is already passed is replaced by the current one, because Vulkan limits the distance between them.</param>
    /// <param name="isResolved">False when nothing submitted by this device will end the wait: the CPU has to do it, or the other side of a shared semaphore.</param>
    internal SubmissionState PrepareWait(ulong submission, ref ulong value, out bool isResolved)
    {
        ThrowIfDisposed();
        var state = _state;
        isResolved = true;
        if (Kind == SemaphoreKind.Timeline)
        {
            var current = GetCurrentValue();
            value = Math.Max(value, current);
            ThrowIfTooFar(value, current);

            isResolved = value <= Math.Max(current, _state.LastSignalValue);
            _pendingWaits.Add((value, submission));
            _state.LastWaitValue = Math.Max(_state.LastWaitValue, value);
        }
        else
        {
            ThrowIfFaulted();
            if (_state.Payload == PayloadKind.Unsignaled) throw new GraphicsException("A submission cannot wait for a binary semaphore that nothing signals.");
            if (_state.LastWaitSubmission == submission) throw new GraphicsException("A submission cannot wait twice for a binary semaphore.");
            ThrowIfSignalIsBlocked();
            if (_state.Payload == PayloadKind.Signaled) _state.Payload = PayloadKind.Unsignaled;
            _state.IsTemporary = false;
            _state.SignalSubmission = 0;
        }
        _state.LastWaitSubmission = submission;
        _state.LastSubmission = submission;
        return state;
    }

    /// <summary>
    /// Changes the state for a submission that signals the semaphore, after its waits, and returns the old one. The caller has the lock of the queue, and a reference on the semaphore.
    /// </summary>
    internal SubmissionState PrepareSignal(ulong submission, ulong value)
    {
        ThrowIfDisposed();
        var state = _state;
        if (_state.SignalSubmission == submission) throw new GraphicsException("A submission cannot signal a semaphore twice.");
        if (Kind == SemaphoreKind.Timeline)
        {
            // The semaphore already has the values of the waits when the signal is executed
            var current = GetCurrentValue();
            if (value <= current || value <= _state.LastSignalValue || value <= _state.LastWaitValue) ThrowInvalidValue(value);
            ThrowIfTooFar(value, current);
            RemoveReachedSignals(current);
            _pendingSignals.Add((value, submission));
            _state.LastSignalValue = value;
        }
        else
        {
            ThrowIfFaulted();
            if (_state.Payload == PayloadKind.Signaled) throw new GraphicsException("A binary semaphore that is already signaled must be waited for, or exported as a sync file, before the next signal.");
            if (_state.Payload == PayloadKind.Unsignaled) _state.Payload = PayloadKind.Signaled;
        }
        _state.SignalSubmission = submission;
        _state.LastSubmission = submission;
        return state;
    }

    /// <summary>
    /// Restores the state when the submission failed. The caller has the lock of the queue.
    /// </summary>
    internal void Restore(in SubmissionState state)
    {
        while (_pendingWaits.Count > 0 && _pendingWaits[^1].Submission == _state.LastSubmission) _pendingWaits.RemoveAt(_pendingWaits.Count - 1);
        if (_state.LastSignalValue != state.LastSignalValue) _pendingSignals.RemoveAt(_pendingSignals.Count - 1);
        _state = state;
    }

    /// <summary>
    /// Checks that the signal of a binary semaphore does not depend on a timeline value that nothing has submitted: Vulkan does not allow to use it before. The caller has the lock of the queue.
    /// </summary>
    internal void ThrowIfSignalIsBlocked()
    {
        if (Device.HasUnresolvedWait(_state.SignalSubmission, includesShared: false))
        {
            throw new GraphicsException("A binary semaphore cannot be used while the submission that signals it, or an earlier one, waits for a timeline value that nothing has submitted yet.");
        }
    }

    /// <summary>
    /// Gets the value of a timeline semaphore. The caller has the lock of the queue, and a reference on the semaphore.
    /// </summary>
    internal ulong GetCurrentValue()
    {
        Device.CheckDeviceResult(vkGetSemaphoreCounterValue(Device.VkDevice, VkSemaphore, out var value), "Unable to get the value of a semaphore.");
        return value;
    }

    private void RemoveReachedSignals(ulong current)
    {
        var count = 0;
        while (count < _pendingSignals.Count && _pendingSignals[count].Value <= current) count++;
        _pendingSignals.RemoveRange(0, count);
    }

    private void ThrowIfTooFar(ulong value, ulong current)
    {
        // The distance counts from the values that the pending submissions wait for and signal too
        var lowest = current;
        var highest = _pendingSignals.Count == 0 ? current : Math.Max(current, _pendingSignals[^1].Value);
        var completedCount = 0;
        while (completedCount < _pendingWaits.Count && Device.IsCompleted(_pendingWaits[completedCount].Submission)) completedCount++;
        _pendingWaits.RemoveRange(0, completedCount);
        foreach (var wait in _pendingWaits)
        {
            lowest = Math.Min(lowest, wait.Value);
            highest = Math.Max(highest, wait.Value);
        }

        var maximum = Device.Adapter.MaxTimelineValueDifference;
        if ((value > lowest && value - lowest > maximum) || (highest > value && highest - value > maximum))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, $"The value of a timeline semaphore cannot be more than {maximum} away from the current one and from the pending ones.");
        }
    }

    /// <summary>
    /// Changes the state of a semaphore that the window system signals, or waits for.
    /// </summary>
    internal void SetSignaled(bool isSignaled)
    {
        lock (Device.QueueLock)
        {
            _state.Payload = isSignaled ? PayloadKind.Signaled : PayloadKind.Unsignaled;
            _state.SignalSubmission = 0;
        }
    }

    /// <summary>
    /// True when the signal of the last submission was taken by an export.
    /// </summary>
    internal bool IsConsumed
    {
        get
        {
            lock (Device.QueueLock) return Kind == SemaphoreKind.Binary && _state.Payload is PayloadKind.Unsignaled or PayloadKind.Faulted;
        }
    }

    /// <summary>
    /// True when an opaque handle shares the semaphore. The caller has the lock of the queue.
    /// </summary>
    internal bool IsShared => _state.Payload == PayloadKind.Shared;

    /// <summary>
    /// The count of threads that wait for the semaphore, for the tests.
    /// </summary>
    internal int HostWaitCount
    {
        get
        {
            lock (Device.QueueLock) return _hostWaitCount;
        }
    }

    /// <summary>
    /// True when a binary semaphore is unsignaled, and no pending submission uses it.
    /// </summary>
    internal bool IsFree
    {
        get
        {
            lock (Device.QueueLock) return _state.Payload == PayloadKind.Unsignaled && Device.IsCompleted(_state.LastSubmission);
        }
    }

    private protected override void SetNativeName(string name)
    {
        lock (Device.QueueLock) Device.SetNativeName(VK_OBJECT_TYPE_SEMAPHORE, Handle, name);
    }

    internal override void DestroyNative() => vkDestroySemaphore(Device.VkDevice, VkSemaphore, null);

    private void ThrowIfNotSupported(ExternalSemaphoreHandleType handleType)
    {
        var feature = GraphicsAdapter.GetRequiredFeature(handleType);
        if ((Device.Features & feature) == 0)
        {
            var extension = handleType == ExternalSemaphoreHandleType.MTLSharedEvent ? " (VK_EXT_metal_objects on macOS)" : "";
            throw new GraphicsException($"{nameof(ExternalSemaphoreHandleType)}.{handleType} requires {nameof(GraphicsFeatures)}.{feature}{extension}.");
        }
    }

    private void ThrowIfNotTimeline()
    {
        ThrowIfDisposed();
        if (Kind != SemaphoreKind.Timeline) throw new InvalidOperationException("Only a timeline semaphore has a value.");
    }

    private static void ThrowInvalidValue(ulong value) => throw new ArgumentOutOfRangeException(nameof(value), value, "The value of a timeline semaphore must increase.");

    private void ThrowIfFaulted()
    {
        if (_state.Payload == PayloadKind.Faulted) throw new GraphicsException("The export of the semaphore failed: it can only be disposed.");
    }
}
