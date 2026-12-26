// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Generic;
using System.Threading;

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// Gives small numbers to the living objects of a device, the lowest free one first, so that they can index an array.
/// </summary>
internal sealed class ObjectIdAllocator
{
    private readonly Lock _lock = new();
    private readonly PriorityQueue<int, int> _free = new();
    private int _count;

    public int Allocate()
    {
        lock (_lock)
        {
            if (_free.TryDequeue(out var id, out _)) return id;

            // There is always room for all the ids, so that Free does not allocate
            _free.EnsureCapacity(_count + 1);
            return _count++;
        }
    }

    public void Free(int id)
    {
        lock (_lock)
        {
            _free.Enqueue(id, id);
        }
    }
}
