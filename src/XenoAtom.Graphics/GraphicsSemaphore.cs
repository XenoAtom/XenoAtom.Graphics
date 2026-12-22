// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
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

        // The last submission that signals the semaphore, or 0 when the signal comes from the outside
        public ulong SignalSubmission;

        // The last submission that uses the semaphore
        public ulong LastSubmission;

        // The highest value that the submissions set in a timeline semaphore
        public ulong LastSignalValue;
    }

    internal readonly VkSemaphore VkSemaphore;
    private readonly ExternalSemaphoreHandleType? _exportType;
    private SubmissionState _state;
    private bool _isWin32HandleExported;

    internal GraphicsSemaphore(GraphicsDevice device, in SemaphoreDescription description) : base(device)
    {
        Kind = description.Kind;
        _exportType = description.ExportType;
        try
        {
            if (_exportType is { } exportType)
            {
                ThrowIfNotSupported(exportType);
                if (!device.Adapter.GetExternalSemaphoreProperties(Kind, exportType).IsExportable)
                {
                    throw new GraphicsException($"The device cannot export a {Kind} semaphore as {exportType}.");
                }
            }

            var type = new VkSemaphoreTypeCreateInfo { semaphoreType = Kind == SemaphoreKind.Timeline ? VK_SEMAPHORE_TYPE_TIMELINE : VK_SEMAPHORE_TYPE_BINARY, initialValue = Kind == SemaphoreKind.Timeline ? description.InitialValue : 0 };
            var export = new VkExportSemaphoreCreateInfo { pNext = &type };
            if (_exportType is not null) export.handleTypes = GraphicsAdapter.ToVulkan(_exportType.Value);
            var info = new VkSemaphoreCreateInfo { pNext = _exportType is null ? &type : &export };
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
    /// Gets the native <c>VkSemaphore</c>.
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
            Device.CheckDeviceResult(vkGetSemaphoreCounterValue(Device.VkDevice, VkSemaphore, out var value), "Unable to get the value of a semaphore.");
            return value;
        }
    }

    /// <summary>
    /// Sets the value of a timeline semaphore from the CPU.
    /// </summary>
    /// <param name="value">The new value, above the current one and below the ones that the pending submissions will set.</param>
    /// <exception cref="InvalidOperationException">The semaphore is a binary one.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The value is not above the current one, or not below the one of a pending submission.</exception>
    /// <exception cref="GraphicsException">The driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The semaphore is disposed.</exception>
    public void Signal(ulong value)
    {
        ThrowIfNotTimeline();
        lock (Device.QueueLock)
        {
            var isLastPending = !Device.IsCompleted(_state.SignalSubmission);
            if (value <= Value || (isLastPending && value >= _state.LastSignalValue)) ThrowInvalidValue(value);
            var info = new VkSemaphoreSignalInfo { semaphore = VkSemaphore, value = value };
            Device.CheckDeviceResult(vkSignalSemaphore(Device.VkDevice, info), "Unable to signal a semaphore.");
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
        var semaphore = VkSemaphore;
        var info = new VkSemaphoreWaitInfo { semaphoreCount = 1, pSemaphores = &semaphore, pValues = &value };
        var result = vkWaitSemaphores(Device.VkDevice, info, Util.ToNanoseconds(timeout));
        if (result == VK_TIMEOUT) return false;
        Device.CheckDeviceResult(result, "Unable to wait for a semaphore.");
        return true;
    }

    /// <summary>
    /// Exports the semaphore with the handle type of <see cref="SemaphoreDescription.ExportType"/>.
    /// </summary>
    /// <returns>
    /// The handle, to be closed by the caller. For <see cref="ExternalSemaphoreHandleType.SyncFd"/>, it can be -1: the signal is already done and there is nothing to wait for.
    /// </returns>
    /// <remarks>
    /// <para>A sync file is one signal of the semaphore: it is exported after the submission that signals it, each time. The semaphore is then unsignaled, as after a wait, and can be
    /// signaled again.</para>
    /// <para>An opaque handle is the semaphore itself: it is exported once, and the values or the signals are then shared.</para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The semaphore was not created to be exported, no submission signals it (sync file), the submission waits for a timeline value that nothing has submitted yet (sync file), or its
    /// Windows handle was already exported.
    /// </exception>
    /// <exception cref="GraphicsException">The driver failed. A semaphore whose sync file cannot be exported can then only be disposed.</exception>
    /// <exception cref="ObjectDisposedException">The semaphore is disposed.</exception>
    public nint ExportHandle()
    {
        ThrowIfDisposed();
        if (_exportType is not { } exportType) throw new InvalidOperationException($"The semaphore was not created with {nameof(SemaphoreDescription)}.{nameof(SemaphoreDescription.ExportType)}.");

        lock (Device.QueueLock)
        {
            if (exportType == ExternalSemaphoreHandleType.SyncFd)
            {
                ThrowIfFaulted();
                if (_state.Payload != PayloadKind.Signaled) throw new InvalidOperationException("A sync file can be exported only after the submission that signals the semaphore.");
                if (Device.HasUnresolvedWait(_state.SignalSubmission))
                {
                    throw new InvalidOperationException("A sync file cannot be exported while its submission, or an earlier one, waits for a timeline value that nothing has submitted yet.");
                }
            }

            nint handle;
            VkResult result;
            if (exportType == ExternalSemaphoreHandleType.OpaqueWin32)
            {
                if (_isWin32HandleExported) throw new InvalidOperationException("The Windows handle of a semaphore can be exported only once: duplicate it with DuplicateHandle.");
                var info = new VkSemaphoreGetWin32HandleInfoKHR { semaphore = VkSemaphore, handleType = GraphicsAdapter.ToVulkan(exportType) };
                result = Device.ExternalFunctions.vkGetSemaphoreWin32HandleKHR.Invoke(Device.VkDevice, &info, &handle);
                _isWin32HandleExported = result == VK_SUCCESS;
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
    }

    /// <summary>
    /// Imports a semaphore of another device, API or process.
    /// </summary>
    /// <param name="handleType">The kind of the handle.</param>
    /// <param name="handle">The handle. It still belongs to the caller, who can close it after this call. For a sync file, it can be -1: a signal that is already done.</param>
    /// <remarks>
    /// <para>A sync file gives one signal to a binary semaphore, for the next submission that waits for it. Then the semaphore can import another one, once this submission is completed.</para>
    /// <para>An opaque handle makes this semaphore the same as the exported one, which must have the same <see cref="Kind"/>.</para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">A submission that uses the semaphore is not completed, or a sync file is imported in a timeline semaphore.</exception>
    /// <exception cref="GraphicsException">The feature that the handle requires is not enabled, or the driver failed.</exception>
    /// <exception cref="ObjectDisposedException">The semaphore is disposed.</exception>
    public void ImportHandle(ExternalSemaphoreHandleType handleType, nint handle)
    {
        ThrowIfDisposed();
        ThrowIfNotSupported(handleType);
        var isSyncFile = handleType == ExternalSemaphoreHandleType.SyncFd;
        if (isSyncFile && Kind != SemaphoreKind.Binary) throw new InvalidOperationException("A sync file can be imported only in a binary semaphore.");

        lock (Device.QueueLock)
        {
            ThrowIfFaulted();
            if (!Device.IsCompleted(_state.LastSubmission)) throw new InvalidOperationException("A submission that uses the semaphore is not completed.");

            VkResult result;
            if (handleType == ExternalSemaphoreHandleType.OpaqueWin32)
            {
                var info = new VkImportSemaphoreWin32HandleInfoKHR { semaphore = VkSemaphore, handleType = GraphicsAdapter.ToVulkan(handleType), handle = handle };
                result = Device.ExternalFunctions.vkImportSemaphoreWin32HandleKHR.Invoke(Device.VkDevice, &info);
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
            _state.Payload = isSyncFile ? PayloadKind.Signaled : PayloadKind.Shared;
            _state.SignalSubmission = 0;
        }
    }

    /// <summary>
    /// Changes the state for a submission that waits for the semaphore, and returns the old one. The caller has the lock of the queue.
    /// </summary>
    internal SubmissionState PrepareWait(ulong submission)
    {
        ThrowIfDisposed();
        var state = _state;
        if (Kind == SemaphoreKind.Binary)
        {
            ThrowIfFaulted();
            if (_state.Payload == PayloadKind.Unsignaled) throw new GraphicsException("A submission cannot wait for a binary semaphore that nothing signals.");
            if (_state.Payload == PayloadKind.Signaled) _state.Payload = PayloadKind.Unsignaled;
        }
        _state.LastSubmission = submission;
        return state;
    }

    /// <summary>
    /// Changes the state for a submission that signals the semaphore, and returns the old one. The caller has the lock of the queue.
    /// </summary>
    internal SubmissionState PrepareSignal(ulong submission, ulong value)
    {
        ThrowIfDisposed();
        var state = _state;
        if (Kind == SemaphoreKind.Timeline)
        {
            ThrowIfNotIncreasing(value);
            _state.LastSignalValue = value;
            _state.SignalSubmission = submission;
        }
        else
        {
            ThrowIfFaulted();
            if (_state.Payload == PayloadKind.Signaled) throw new GraphicsException("A binary semaphore that is already signaled must be waited for, or exported as a sync file, before the next signal.");
            if (_state.Payload == PayloadKind.Unsignaled) _state.Payload = PayloadKind.Signaled;
            _state.SignalSubmission = submission;
        }
        _state.LastSubmission = submission;
        return state;
    }

    /// <summary>
    /// Restores the state when the submission failed. The caller has the lock of the queue.
    /// </summary>
    internal void Restore(in SubmissionState state) => _state = state;

    /// <summary>
    /// Says whether a value is reached, or will be by what is submitted. The caller has the lock of the queue.
    /// </summary>
    internal bool IsValueSubmitted(ulong value)
    {
        if (_state.LastSignalValue >= value) return true;
        Device.CheckDeviceResult(vkGetSemaphoreCounterValue(Device.VkDevice, VkSemaphore, out var current), "Unable to get the value of a semaphore.");
        return current >= value;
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
    /// True when no pending submission uses the semaphore.
    /// </summary>
    internal bool IsFree
    {
        get
        {
            lock (Device.QueueLock) return Device.IsCompleted(_state.LastSubmission);
        }
    }

    private protected override void SetNativeName(string name) => Device.SetNativeName(VK_OBJECT_TYPE_SEMAPHORE, Handle, name);

    internal override void DestroyNative() => vkDestroySemaphore(Device.VkDevice, VkSemaphore, null);

    private void ThrowIfNotSupported(ExternalSemaphoreHandleType handleType)
    {
        var feature = GraphicsAdapter.GetRequiredFeature(handleType);
        if ((Device.Features & feature) == 0) throw new GraphicsException($"{nameof(ExternalSemaphoreHandleType)}.{handleType} requires {nameof(GraphicsFeatures)}.{feature}.");
    }

    private void ThrowIfNotTimeline()
    {
        ThrowIfDisposed();
        if (Kind != SemaphoreKind.Timeline) throw new InvalidOperationException("Only a timeline semaphore has a value.");
    }

    private void ThrowIfNotIncreasing(ulong value)
    {
        if (IsValueSubmitted(value)) ThrowInvalidValue(value);
    }

    private static void ThrowInvalidValue(ulong value) => throw new ArgumentOutOfRangeException(nameof(value), value, "The value of a timeline semaphore must increase.");

    private void ThrowIfFaulted()
    {
        if (_state.Payload == PayloadKind.Faulted) throw new GraphicsException("The export of the semaphore failed: it can only be disposed.");
    }
}
