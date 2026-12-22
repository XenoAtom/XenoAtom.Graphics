// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Runtime.InteropServices;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Closes the handles exported by the library: file descriptors on Linux, NT handles on Windows.
/// </summary>
internal static partial class NativeHandle
{
    public static void Close(nint handle)
    {
        if (OperatingSystem.IsWindows()) CloseHandle(handle);
        else if (handle >= 0) CloseFd((int)handle);
    }

    [LibraryImport("kernel32", EntryPoint = "CloseHandle")]
    private static partial int CloseHandle(nint handle);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int CloseFd(int fd);
}
