// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// What a device can do with a handle of a semaphore: see <see cref="GraphicsAdapter.GetExternalSemaphoreProperties"/>.
/// </summary>
/// <param name="IsImportable"><c>true</c> when a handle can be imported.</param>
/// <param name="IsExportable"><c>true</c> when a semaphore can be exported.</param>
public readonly record struct ExternalSemaphoreProperties(bool IsImportable, bool IsExportable);
