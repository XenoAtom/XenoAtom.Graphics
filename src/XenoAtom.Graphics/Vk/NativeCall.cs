// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// The native calls whose failure is tested: see <see cref="GraphicsDevice.FailingCall"/>.
/// </summary>
internal enum NativeCall
{
    None,
    CreateUploadBuffer,
    BeginCommandBuffer,
    EndCommandBuffer,
    ResetCommandPool,
    AllocateDescriptorSet,
    WaitDeviceIdle,
    QueueSubmit,
    QueueSubmitTimeout,
    QueuePresent,
    CreateSwapchain,
    WaitForPresents,
    WaitForPresentTimeout,
    WaitForPresentOutOfDate
}
