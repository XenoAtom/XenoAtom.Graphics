// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Diagnostics;

namespace XenoAtom.Graphics;

/// <summary>
/// The display timestamp of a previous <see cref="Swapchain.Present"/> on a <see cref="SurfaceSwapchain"/>.
/// </summary>
/// <param name="PresentId">The <see cref="SurfaceSwapchain.LastPresentId"/> assigned to the present.</param>
/// <param name="Timestamp">The timestamp of the display event on the clock of <see cref="Stopwatch.GetTimestamp"/>.</param>
/// <param name="Stage">The presentation stage that produced <paramref name="Timestamp"/>.</param>
public readonly record struct PresentTiming(ulong PresentId, long Timestamp, PresentStage Stage);
