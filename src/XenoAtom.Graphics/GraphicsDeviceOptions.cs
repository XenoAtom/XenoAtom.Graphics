// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;

namespace XenoAtom.Graphics;

/// <summary>
/// The options used to create a <see cref="GraphicsDevice"/>.
/// </summary>
public struct GraphicsDeviceOptions
{
    /// <summary>
    /// Initializes a new instance with the default options: no required feature or extension, and <see cref="GraphicsFeatures.Default"/> as the
    /// optional features.
    /// </summary>
    public GraphicsDeviceOptions()
    {
        OptionalFeatures = GraphicsFeatures.Default;
        RequiredExtensions = [];
        OptionalExtensions = [];
    }

    /// <summary>
    /// The features that the device must have. The creation of the device throws when the adapter does not support one of them.
    /// </summary>
    public GraphicsFeatures RequiredFeatures;

    /// <summary>
    /// The features enabled when the adapter supports them. The default is <see cref="GraphicsFeatures.Default"/>.
    /// <see cref="GraphicsDevice.Features"/> says which ones are enabled.
    /// </summary>
    public GraphicsFeatures OptionalFeatures;

    /// <summary>
    /// The names of the Vulkan device extensions that the device must have, besides the ones of the features. The creation of the device throws when
    /// the adapter does not support one of them.
    /// </summary>
    /// <remarks>
    /// Prefer <see cref="RequiredFeatures"/> for what a feature covers: the extension of a feature enables this feature too. For an extension that is a part of Vulkan 1.3, only the
    /// features that Vulkan requires with it are enabled, not its optional ones. The other extensions are only enabled: the caller also names the extensions that they depend on.
    /// </remarks>
    public string[] RequiredExtensions;

    /// <summary>
    /// The names of the Vulkan device extensions enabled when the adapter supports them. <see cref="GraphicsDevice.EnabledExtensions"/> says
    /// which ones are enabled.
    /// </summary>
    public string[] OptionalExtensions;

    /// <summary>
    /// Indicates whether a bottom-to-top-increasing clip space Y direction is preferred, instead of the top-to-bottom one of
    /// Vulkan. The viewports are then flipped by the command buffers.
    /// </summary>
    public bool PreferStandardClipSpaceYDirection;

    /// <summary>
    /// What <see cref="GraphicsDevice.GetPipelineCacheData"/> returned in an earlier run, so that the driver does not compile the same pipelines again. It can be released once
    /// the device is created.
    /// </summary>
    /// <remarks>
    /// <para>Data that is damaged, or that comes from an older version of the library, from another GPU or from another version of the driver, is ignored: the device starts with an empty cache, and
    /// <see cref="GraphicsManagerOptions.DebugLog"/> receives one message that says why, when the options ask for the level <see cref="DebugLogLevel.Info"/>.</para>
    /// <para>The library finds damage with a hash, but not a change that somebody makes on purpose, and the driver trusts the data: store it in a folder that only the user can write.</para>
    /// </remarks>
    public ReadOnlyMemory<byte> PipelineCacheData;

    /// <summary>
    /// Enables reading presentation timings on <see cref="SurfaceSwapchain"/> when the adapter and surface support them.
    /// </summary>
    /// <remarks>
    /// When <c>true</c> and <see cref="GraphicsFeatures.Presentation"/> is enabled, the device negotiates <c>VK_EXT_present_timing</c>
    /// (with <c>VK_KHR_present_id2</c> and <c>VK_KHR_calibrated_timestamps</c>) and <c>VK_GOOGLE_display_timing</c> when available.
    /// Missing extensions never cause device creation to fail.
    /// </remarks>
    public bool EnablePresentTiming;

    /// <summary>
    /// Enables <see cref="SurfaceSwapchain.TryWaitForPresent"/> when the adapter and surface support it.
    /// </summary>
    /// <remarks>
    /// When <c>true</c> and <see cref="GraphicsFeatures.Presentation"/> is enabled, the device uses <c>VK_KHR_present_wait2</c> (with <c>VK_KHR_present_id2</c>), or
    /// <c>VK_KHR_present_wait</c> (with <c>VK_KHR_present_id</c>) when only this one is available. Missing extensions never cause device creation to fail:
    /// <see cref="SurfaceSwapchain.CanWaitForPresent"/> says whether a swapchain has it. MoltenVK has the extensions, but they are not used: their wait does not follow the display.
    /// </remarks>
    public bool EnablePresentWait;

    /// <summary>
    /// A test sets it, to have an adapter without <c>VK_KHR_present_wait2</c>.
    /// </summary>
    internal bool IgnoresPresentWait2;

    /// <summary>
    /// A callback that receives the objects created by the <see cref="GraphicsDevice"/>. This can be used to track their lifetime.
    /// </summary>
    public Action<GraphicsObject>? OnResourceCreated;
}
