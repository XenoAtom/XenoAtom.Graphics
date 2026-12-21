// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// An array of null-terminated UTF-8 strings in native memory, for the lifetime of a native call.
/// </summary>
internal readonly unsafe struct NativeStringArray : IDisposable
{
    public NativeStringArray(IReadOnlyCollection<string> strings)
    {
        Pointer = (byte**)NativeMemory.AllocZeroed((nuint)strings.Count + 1, (nuint)sizeof(byte*));
        foreach (var item in strings)
        {
            Pointer[Count++] = (byte*)Marshal.StringToCoTaskMemUTF8(item);
        }
    }

    public byte** Pointer { get; }

    public uint Count { get; }

    public void Dispose()
    {
        for (uint i = 0; i < Count; i++)
        {
            Marshal.FreeCoTaskMem((nint)Pointer[i]);
        }
        NativeMemory.Free(Pointer);
    }
}
