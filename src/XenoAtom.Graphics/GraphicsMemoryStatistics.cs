// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// The device memory used by the resources of a <see cref="GraphicsDevice"/>: see <see cref="GraphicsDevice.GetMemoryStatistics"/>.
/// </summary>
/// <param name="AllocationCount">The number of resources with memory.</param>
/// <param name="UsedBytes">The size of the memory of these resources, with their alignment.</param>
/// <param name="NativeAllocationCount">The number of native allocations (<c>VkDeviceMemory</c>) that hold them.</param>
/// <param name="ReservedBytes">The size of the native allocations.</param>
public readonly record struct GraphicsMemoryStatistics(int AllocationCount, ulong UsedBytes, int NativeAllocationCount, ulong ReservedBytes);
