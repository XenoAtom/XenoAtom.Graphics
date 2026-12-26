// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// A bounded ring buffer of unread <see cref="PresentTiming"/> samples kept in strictly ascending <see cref="PresentTiming.PresentId"/> order.
/// Drops the oldest unread sample when full, and drops late samples whose ID is not newer than the last drained sample.
/// </summary>
internal sealed class PresentTimingRingBuffer
{
    private readonly PresentTiming[] _items;
    private int _head;
    private int _count;
    private ulong _lastDrainedPresentId;

    public PresentTimingRingBuffer(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _items = new PresentTiming[capacity];
    }

    public int Count => _count;

    public void Push(PresentTiming item)
    {
        // A sample from a retired swapchain that completes after a newer ID was already returned to the caller is dropped
        // so ReadPresentTimings stays strictly ascending.
        if (item.PresentId <= _lastDrainedPresentId) return;

        // Fast path: empty or strictly newer than the tail (the steady-state case).
        if (_count == 0)
        {
            _items[_head] = item;
            _count = 1;
            return;
        }

        var tailIndex = (_head + _count - 1) % _items.Length;
        var tailId = _items[tailIndex].PresentId;
        if (item.PresentId > tailId)
        {
            if (_count == _items.Length)
            {
                _items[_head] = item;
                _head = (_head + 1) % _items.Length;
                return;
            }

            _items[(_head + _count) % _items.Length] = item;
            _count++;
            return;
        }

        if (item.PresentId == tailId) return;

        // Slow path (cross-resize out-of-order arrival while newer IDs are still buffered): insert in sorted PresentId order.
        var insertPos = _count;
        while (insertPos > 0)
        {
            var prev = _items[(_head + insertPos - 1) % _items.Length].PresentId;
            if (prev == item.PresentId) return;
            if (prev < item.PresentId) break;
            insertPos--;
        }

        if (_count == _items.Length)
        {
            // Full: an item older than everything currently buffered is immediately evicted.
            if (insertPos == 0) return;

            // Overwrite the oldest entry by shifting [1..insertPos) left by 1, then placing item at insertPos - 1.
            for (var i = 0; i < insertPos - 1; i++)
            {
                _items[(_head + i) % _items.Length] = _items[(_head + i + 1) % _items.Length];
            }
            _items[(_head + insertPos - 1) % _items.Length] = item;
            return;
        }

        // Not full: shift [insertPos.._count) right by 1.
        for (var i = _count; i > insertPos; i--)
        {
            _items[(_head + i) % _items.Length] = _items[(_head + i - 1) % _items.Length];
        }
        _items[(_head + insertPos) % _items.Length] = item;
        _count++;
    }

    public int Drain(Span<PresentTiming> destination)
    {
        var toCopy = Math.Min(_count, destination.Length);
        if (toCopy == 0) return 0;

        var firstPart = Math.Min(toCopy, _items.Length - _head);
        _items.AsSpan(_head, firstPart).CopyTo(destination);
        var secondPart = toCopy - firstPart;
        if (secondPart > 0)
        {
            _items.AsSpan(0, secondPart).CopyTo(destination[firstPart..]);
        }

        _lastDrainedPresentId = destination[toCopy - 1].PresentId;
        _head = (_head + toCopy) % _items.Length;
        _count -= toCopy;
        return toCopy;
    }
}
