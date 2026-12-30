// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Runtime.InteropServices;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// The functions of the extensions that share memory and semaphores. Each one is null when the feature that needs it is not enabled.
/// </summary>
internal sealed class ExternalFunctions
{
    public readonly PFN_vkExportMetalObjectsEXT vkExportMetalObjectsEXT;
    public readonly PFN_vkGetMemoryFdKHR vkGetMemoryFdKHR;
    public readonly PFN_vkGetMemoryFdPropertiesKHR vkGetMemoryFdPropertiesKHR;
    public readonly PFN_vkGetMemoryWin32HandleKHR vkGetMemoryWin32HandleKHR;
    public readonly PFN_vkGetMemoryWin32HandlePropertiesKHR vkGetMemoryWin32HandlePropertiesKHR;
    public readonly PFN_vkGetImageDrmFormatModifierPropertiesEXT vkGetImageDrmFormatModifierPropertiesEXT;
    public readonly PFN_vkGetSemaphoreFdKHR vkGetSemaphoreFdKHR;
    public readonly PFN_vkImportSemaphoreFdKHR vkImportSemaphoreFdKHR;
    public readonly PFN_vkGetSemaphoreWin32HandleKHR vkGetSemaphoreWin32HandleKHR;
    public readonly PFN_vkImportSemaphoreWin32HandleKHR vkImportSemaphoreWin32HandleKHR;

    public ExternalFunctions(VkDevice device, GraphicsFeatures features)
    {
        if ((features & GraphicsFeatures.MetalObjects) != 0)
        {
            vkExportMetalObjectsEXT = vkGetDeviceProcAddr<PFN_vkExportMetalObjectsEXT>(device);
        }
        if ((features & (GraphicsFeatures.ExternalMemoryFd | GraphicsFeatures.ExternalMemoryDmaBuf)) != 0)
        {
            vkGetMemoryFdKHR = vkGetDeviceProcAddr<PFN_vkGetMemoryFdKHR>(device);
            vkGetMemoryFdPropertiesKHR = vkGetDeviceProcAddr<PFN_vkGetMemoryFdPropertiesKHR>(device);
        }
        if ((features & GraphicsFeatures.ExternalMemoryWin32) != 0)
        {
            vkGetMemoryWin32HandleKHR = vkGetDeviceProcAddr<PFN_vkGetMemoryWin32HandleKHR>(device);
            vkGetMemoryWin32HandlePropertiesKHR = vkGetDeviceProcAddr<PFN_vkGetMemoryWin32HandlePropertiesKHR>(device);
        }
        if ((features & GraphicsFeatures.DrmFormatModifier) != 0)
        {
            vkGetImageDrmFormatModifierPropertiesEXT = vkGetDeviceProcAddr<PFN_vkGetImageDrmFormatModifierPropertiesEXT>(device);
        }
        if ((features & GraphicsFeatures.ExternalSemaphoreFd) != 0)
        {
            vkGetSemaphoreFdKHR = vkGetDeviceProcAddr<PFN_vkGetSemaphoreFdKHR>(device);
            vkImportSemaphoreFdKHR = vkGetDeviceProcAddr<PFN_vkImportSemaphoreFdKHR>(device);
        }
        if ((features & GraphicsFeatures.ExternalSemaphoreWin32) != 0)
        {
            vkGetSemaphoreWin32HandleKHR = vkGetDeviceProcAddr<PFN_vkGetSemaphoreWin32HandleKHR>(device);
            vkImportSemaphoreWin32HandleKHR = vkGetDeviceProcAddr<PFN_vkImportSemaphoreWin32HandleKHR>(device);
        }
    }
}

/// <summary>
/// The file descriptors given to Vulkan. A successful import takes its descriptor, so that it always gets a duplicate.
/// </summary>
internal static partial class FileDescriptor
{
    private const int F_DUPFD_CLOEXEC = 1030;
    private const int SEEK_END = 2;

    /// <summary>
    /// Duplicates a descriptor, to be closed by the caller or taken by Vulkan.
    /// </summary>
    public static int Duplicate(nint fd)
    {
        var duplicate = Control(checked((int)fd), F_DUPFD_CLOEXEC, 0);
        if (duplicate < 0) throw new GraphicsException($"Unable to duplicate the file descriptor {fd} (errno {Marshal.GetLastPInvokeError()}).");
        return duplicate;
    }

    /// <summary>
    /// Gets the size of a dma-buf.
    /// </summary>
    public static ulong GetSize(nint fd)
    {
        var size = Seek(checked((int)fd), 0, SEEK_END);
        if (size < 0) throw new GraphicsException($"Unable to get the size of the dma-buf {fd} (errno {Marshal.GetLastPInvokeError()}).");
        return (ulong)size;
    }

    [LibraryImport("libc", EntryPoint = "close")]
    public static partial int Close(int fd);

    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static partial int Control(int fd, int command, nint argument);

    [LibraryImport("libc", EntryPoint = "lseek", SetLastError = true)]
    private static partial nint Seek(int fd, nint offset, int origin);
}
