# XenoAtom.Graphics [![ci](https://github.com/XenoAtom/XenoAtom.Graphics/actions/workflows/ci.yml/badge.svg)](https://github.com/XenoAtom/XenoAtom.Graphics/actions/workflows/ci.yml) [![NuGet](https://img.shields.io/nuget/v/XenoAtom.Graphics.svg)](https://www.nuget.org/packages/XenoAtom.Graphics/)

<img align="right" width="256px" height="256px" src="https://raw.githubusercontent.com/XenoAtom/XenoAtom.Graphics/main/img/XenoAtom.Graphics.png">

**XenoAtom.Graphics** is a low-level graphics library for .NET powered by Vulkan.

It is a fork of the excellent [Veldrid](https://github.com/veldrid/veldrid) library, rewritten for Vulkan 1.3 only with the [XenoAtom.Interop.vulkan](https://github.com/XenoAtom/XenoAtom.Interop/tree/main/src/vulkan) bindings.

## ✨ Features

- **Modern Vulkan**: dynamic rendering, synchronization2 and timeline semaphores. There is no render pass, fence or image layout to manage.
- **Automatic synchronization**: the library finds the barriers and the layout transitions of the graphics, compute and copy commands, also between the submissions.
- **Safe lifetimes**: dispose a resource at any time. It is destroyed when the GPU and the command buffers do not use it any more.
- **No managed allocation** to record, update and submit once the application runs steadily, with transient memory for the data of a frame.
- **Memory pools** that follow the budget of the driver and release what is not used.
- **Feature negotiation**: require the features that you need, and test the optional ones.
- **Swapchains**: sRGB, Display P3 and HDR on supporting surfaces. Use Win32, Xlib, Wayland, a macOS Metal layer, a headless surface or [your own](https://github.com/XenoAtom/XenoAtom.Graphics/blob/main/doc/readme.md#writing-a-swapchain), written on the public API. A wait for the display keeps the latency low. The age of each image tells what to draw again, and a render area limits the pass to it.
- **Ready for 2D**: premultiplied alpha, blending with two sources for the text on sub-pixels, linear blending in textures without sRGB, views that ignore the alpha, and arrays of textures.
- **Interop**: import and export of textures (dma-buf with DRM format modifiers, opaque file descriptors, Windows handles and macOS IOSurfaces) and of semaphores (sync files, opaque handles and Metal shared events).
- **No window system needed**, and software drivers such as Lavapipe work.
- Compatible with NativeAOT and trimming, for `net11.0`+.

```csharp
using var manager = GraphicsManager.Create();
using var device = manager.GetBestAdapter().CreateDevice();
using var swapchain = device.CreateSwapchain(new SwapchainDescription(SwapchainSource.CreateWin32(hwnd, NativeLibrary.GetMainProgramHandle()), 1280, 720, null, true));
using var commands = device.CreateCommandBuffer();

if (swapchain.Acquire() is SwapchainStatus.Success or SwapchainStatus.Suboptimal)
{
    commands.Begin();
    commands.SetFramebuffer(swapchain.Framebuffer);
    commands.ClearColorTarget(0, RgbaFloat.CornflowerBlue);
    commands.End();
    device.Submit(commands, swapchain);
    swapchain.Present();
}
```

The [guide](https://github.com/XenoAtom/XenoAtom.Graphics/blob/main/doc/readme.md#swapchains) has the complete loop, for a window that is resized, minimized or lost.

## macOS

The NuGet package includes [MoltenVK](https://github.com/KhronosGroup/MoltenVK) for Apple silicon and Intel Macs. No Vulkan installation is needed. MoltenVK logs only warnings and errors by default. Set `MVK_CONFIG_LOG_LEVEL=3` before launch to see its startup and device information.

On MoltenVK, redraw the whole window each frame. Waiting for the display is unavailable and premultiplied window alpha falls back to inherited alpha.

To use KosmicKrisp or validation layers, install the [Vulkan SDK](https://vulkan.lunarg.com/) and set `VULKAN_SDK`. A Vulkan loader beside your application takes priority over the SDK and bundled MoltenVK. To omit MoltenVK, set `<XenoAtomGraphicsMoltenVK>false</XenoAtomGraphicsMoltenVK>` in the application project, even when another package brings in XenoAtom.Graphics. See the [driver search order](https://github.com/XenoAtom/XenoAtom.Graphics/blob/main/doc/readme.md#getting-started).

## 📃 User Guide

For more details on how to use XenoAtom.Graphics, please visit the [user guide](https://github.com/XenoAtom/XenoAtom.Graphics/blob/main/doc/readme.md).

## 🏗️ Build

You need to install the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0). Then from the root folder:

```console
$ dotnet build src -c Release
```

## 🪪 License

This software is released under the [BSD-2-Clause license](https://opensource.org/licenses/BSD-2-Clause).

The license includes the original MIT license from [Veldrid](https://github.com/veldrid/veldrid/blob/master/LICENSE).

If you ship MoltenVK, include its Apache-2.0 license with your application licenses. It is in `licenses/LICENSE` in the `XenoAtom.Interop.moltenvk` package.

## 🤗 Authors

Alexandre Mutel aka [xoofx](https://xoofx.github.io).

[Eric Mellino](https://github.com/mellinoe) for the original Veldrid code.
