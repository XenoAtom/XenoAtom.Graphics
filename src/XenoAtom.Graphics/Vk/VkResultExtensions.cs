// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Diagnostics.CodeAnalysis;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// The check of the results of Vulkan. It is in the namespace of the library, and not in <c>Vk</c>, so that the compiler prefers it to the one of <see cref="vulkan"/>, whose
/// exception does not belong to the public API.
/// </summary>
internal static class VkResultExtensions
{
    /// <summary>
    /// Throws when a function has failed. For the functions that can lose the device, see <see cref="GraphicsDevice.CheckDeviceResult"/>.
    /// </summary>
    /// <exception cref="GraphicsException">The result is an error.</exception>
    public static void VkCheck(this VkResult result, string message)
    {
        if (result < VK_SUCCESS) Throw(result, message);
    }

    [DoesNotReturn]
    private static void Throw(VkResult result, string message)
    {
        if (result == VK_ERROR_INCOMPATIBLE_DRIVER)
        {
            message += " The Vulkan loader could not find a compatible Vulkan 1.3 driver.";
            if (OperatingSystem.IsMacOS()) message += " Ship MoltenVK with the application or check VULKAN_SDK and VK_DRIVER_FILES.";
        }
        throw new GraphicsException($"{message} ({result})");
    }
}
