// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// The extension that waits until a present is on the display.
/// </summary>
internal enum PresentWaitKind
{
    None,

    /// <summary><c>VK_KHR_present_wait</c>, with <c>VK_KHR_present_id</c>. Nothing says whether a surface supports it.</summary>
    PresentWait,

    /// <summary><c>VK_KHR_present_wait2</c>, with <c>VK_KHR_present_id2</c>. Each surface says whether it supports it.</summary>
    PresentWait2
}
