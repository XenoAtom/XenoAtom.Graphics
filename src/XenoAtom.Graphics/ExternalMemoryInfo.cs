// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// What an importer must know of the memory behind an opaque handle: it goes with the handle that <see cref="Texture.ExportMemory"/> returns.
/// </summary>
/// <param name="Size">The size of the memory, in bytes.</param>
/// <param name="MemoryTypeIndex">The index of the Vulkan memory type.</param>
/// <param name="IsDedicated"><c>true</c> when the memory was allocated for this texture only (<c>VkMemoryDedicatedAllocateInfo</c>).</param>
public readonly record struct ExternalMemoryInfo(ulong Size, uint MemoryTypeIndex, bool IsDedicated);
