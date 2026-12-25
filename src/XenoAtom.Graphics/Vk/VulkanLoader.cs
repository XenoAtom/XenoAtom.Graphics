// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using XenoAtom.Interop;

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// Finds the Vulkan loader on macOS: the Vulkan SDK and Homebrew install it in folders where the system does not search the libraries of a .NET application.
/// </summary>
/// <remarks>It belongs in the resolver of <c>XenoAtom.Interop.vulkan</c>: remove it once the binding searches these folders.</remarks>
internal static class VulkanLoader
{
    /// <summary>
    /// Must be called before the first native call. An application that has set its own resolver keeps it.
    /// </summary>
    public static void Register()
    {
        if (OperatingSystem.IsMacOS()) vulkan.VulkanDllImporterResolver ??= Resolve;
    }

    /// <summary>
    /// Gets the folders to search after the one of the application, the best first. <c>null</c> stands for the search of the system.
    /// </summary>
    /// <param name="sdkFolder">The value of the variable <c>VULKAN_SDK</c>.</param>
    internal static IEnumerable<string?> GetFolders(string? sdkFolder)
    {
        // A relative path would load a library from the current directory
        if (Path.IsPathFullyQualified(sdkFolder ?? "")) yield return Path.Combine(sdkFolder!, "lib");
        yield return null;
        yield return "/usr/local/lib";
        yield return "/opt/homebrew/lib";
    }

    private static nint Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        // An application that has its own loader does not depend on what is installed
        if (TryLoad(null, assembly, DllImportSearchPath.AssemblyDirectory, out var library)) return library;
        foreach (var folder in GetFolders(Environment.GetEnvironmentVariable("VULKAN_SDK")))
        {
            if (TryLoad(folder, assembly, searchPath, out library)) return library;
        }
        return 0;
    }

    private static bool TryLoad(string? folder, Assembly assembly, DllImportSearchPath? searchPath, out nint library)
    {
        // The second one is a link for the compilers, which some installations have alone
        foreach (var name in (ReadOnlySpan<string>)["libvulkan.1.dylib", "libvulkan.dylib"])
        {
            if (folder is null ? NativeLibrary.TryLoad(name, assembly, searchPath, out library) : NativeLibrary.TryLoad(Path.Combine(folder, name), out library)) return true;
        }
        library = 0;
        return false;
    }
}
