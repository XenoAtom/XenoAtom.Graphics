# XenoAtom.Graphics User Guide

XenoAtom.Graphics is a low-level graphics library for .NET powered by Vulkan 1.3. You create resources and pipelines, record commands and submit them. The library does the parts of Vulkan that are easy to get wrong: memory, descriptors, layouts, barriers, and the lifetime of what the GPU still uses.

- [Getting started](#getting-started)
- [Adapters, devices and features](#adapters-devices-and-features)
- [Resources and lifetime](#resources-and-lifetime)
- [Commands and submissions](#commands-and-submissions)
- [Colors and blending](#colors-and-blending)
- [Synchronization](#synchronization)
- [Swapchains](#swapchains)
- [Writing a swapchain](#writing-a-swapchain)
- [Sharing textures and semaphores](#sharing-textures-and-semaphores)
- [Debugging and measuring](#debugging-and-measuring)
- [Limits](#limits)
- [Migrating from the previous API](#migrating-from-the-previous-api)

## Getting started

You need .NET 11 and a driver for Vulkan 1.3. A software driver such as Lavapipe is enough. No window system is needed.

```console
$ dotnet add package XenoAtom.Graphics
```

**macOS.** The package brings in `XenoAtom.Interop.moltenvk` for Apple silicon and Intel Macs, even through a transitive reference. MoltenVK runs Vulkan on Metal without an SDK or driver installation. Include its Apache-2.0 license (`licenses/LICENSE` in that package) with the licenses of any application that ships it.

The bundled MoltenVK writes only warnings and errors to standard error by default. For startup and device information, enable `GraphicsManagerOptions.Debug` and include `DebugLogLevel.Info` in `DebugLogLevel`. Use `DebugLogLevel.Verbose` for debug messages too. Setting `MVK_CONFIG_LOG_LEVEL` before launch takes precedence over these options. Use `0` for silence, `1` for errors, `2` for warnings and errors, `3` for information or `4` for debug output. The library leaves the process environment unchanged.

The library tries these locations in order.

1. `libvulkan.1.dylib` or `libvulkan.dylib` beside the application.
2. The same loaders in `$VULKAN_SDK/lib`. Install the [Vulkan SDK](https://vulkan.lunarg.com/) and set `VULKAN_SDK` for validation layers or KosmicKrisp. Set `VK_DRIVER_FILES` to the driver manifest to select a driver through the loader.
3. The application's `libMoltenVK.dylib`, including native package assets.
4. The system loader search, then `/usr/local/lib` and `/opt/homebrew/lib`.

If you supply a loader and driver yourself, you can leave MoltenVK out of the build and publish outputs. Set this in the **application** project.

```xml
<PropertyGroup>
  <XenoAtomGraphicsMoltenVK>false</XenoAtomGraphicsMoltenVK>
</PropertyGroup>
```

For a MoltenVK window, use a `CAMetalLayer` and redraw the whole frame. Image age is always zero, waiting for the display is unavailable and premultiplied window alpha falls back to inherited alpha. See [Swapchains](#swapchains). For indexed line and triangle strips, Metal always uses the largest index of the index type to restart the strip.

The shaders are given in SPIR-V. The package [XenoAtom.ShaderCompiler.Build](https://github.com/XenoAtom/XenoAtom.ShaderCompiler) compiles the GLSL or HLSL files of a project during its build, and gives their bytes to the C# code.

This program renders a color to a texture and reads it back:

```csharp
using var manager = GraphicsManager.Create();
using var device = manager.GetBestAdapter().CreateDevice();

var description = TextureDescription.Texture2D(256, 256, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget);
using var target = device.CreateTexture(description);
using var staging = device.CreateTexture(description with { Usage = TextureUsage.Staging });
using var framebuffer = device.CreateFramebuffer(new FramebufferDescription(null, target));

using var commands = device.CreateCommandBuffer();
commands.Begin();
commands.SetFramebuffer(framebuffer);
commands.ClearColorTarget(0, RgbaFloat.Red);
commands.CopyTexture(target, staging);
commands.End();

device.Submit(commands).Wait();

var texels = device.Map<int>(staging, MapMode.Read);
Console.WriteLine($"{texels[0]:x8}"); // ff0000ff
device.Unmap(staging);
```

[VkCube](../src/VkCube/HelloCube.cs) is a complete application with a window, shaders and a depth buffer.

## Adapters, devices and features

`GraphicsManager` owns the Vulkan instance and lists the adapters. `GetBestAdapter` prefers a discrete GPU. An application that must use a given GPU finds it by its identity:

| Method | To find |
|---|---|
| `TryGetAdapterByUuid` | the device of another process or API, by its `DeviceUuid` |
| `TryGetAdapterByLuid` | the device of a Direct3D adapter on Windows |
| `TryGetAdapterByDrmNode` | the device of a file such as `/dev/dri/renderD128` on Linux, by the numbers in `st_rdev` |

A device enables all the features of `GraphicsFeatures.Default` that the adapter supports. State what you cannot work without, so that the creation fails with a clear message, and test the rest with `GraphicsDevice.Features`:

```csharp
using var device = adapter.CreateDevice(new GraphicsDeviceOptions
{
    RequiredFeatures = GraphicsFeatures.IndependentBlend | GraphicsFeatures.MultiDrawIndirect,
    OptionalFeatures = GraphicsFeatures.Default | GraphicsFeatures.RobustBufferAccess,
});
var canUseBC = (device.Features & GraphicsFeatures.TextureCompressionBC) != 0;
```

`RequiredExtensions` and `OptionalExtensions` enable Vulkan extensions that the library does not know, for code that uses `GraphicsDevice.VulkanInfo` to call Vulkan itself.

`GraphicsAdapter.Limits` has the maximum sizes and counts, such as the size of a texture or the textures that a shader can read. `GraphicsDevice.GetPixelFormatSupport` says what is possible with a format.

To start faster, store `GraphicsDevice.GetPipelineCacheData` when the application ends, and give it to `GraphicsDeviceOptions.PipelineCacheData` the next time. Data that is damaged, or that comes from an older version of the library or from another GPU or driver, is ignored: the device starts with an empty cache, and the log says why at the level `Info`. The library finds damage, but not a change that somebody makes on purpose: store the file in a folder that only the user can write.

## Resources and lifetime

A `GraphicsDevice` creates all the objects: buffers, textures, views, samplers, shaders, layouts, resource sets, framebuffers, pipelines, command buffers, semaphores and swapchains.

**Disposal.** Dispose an object as soon as *your* code does not need it any more, without waiting for the GPU. A command buffer, a pending submission or another object that uses it keeps the native resource alive. Two disposals wait: the one of a window swapchain, for its last frames, and the one of the device, for all the work of its queue. Dispose the device last, then the manager.

**Buffers.** `BufferUsage` says how a buffer is used, and where its memory is:

| Usage | Memory | Write it with |
|---|---|---|
| By default | the GPU | `GraphicsDevice.UpdateBuffer`, `CommandBuffer.UpdateBuffer`, shaders |
| `Dynamic` | visible by the CPU, on the GPU when possible | the same, or `Map` |
| `Staging` | the CPU | `Map`, `UpdateBuffer`, `CommandBuffer.CopyBuffer` |

For data that changes at each frame, prefer [transient data](#transient-data) to a dynamic buffer: there is nothing to size, to cycle or to wait for.

**Updates.** `GraphicsDevice.UpdateBuffer` and `UpdateTexture` copy the data at once: the source can be reused after the call. The GPU makes the update before the next submission: the commands already submitted do not see it. The updates of a frame are sent together.

> [!WARNING]
> An update of a `Dynamic` or `Staging` resource writes its memory immediately, as `Map` does. The GPU may still be reading it for an earlier submission: wait for this submission before the update, or use another part of the buffer. `CommandBuffer.UpdateBuffer` and transient data do not have this problem.

**Mapping.** `Map` gives the memory of a staging resource or of a dynamic buffer, and each `Map` needs its `Unmap`. It does not wait for the GPU: before a read, wait for the submission that writes the resource; before a write, wait for the ones that use it. The rows of a staging texture can have padding: read `MappedResource.RowPitch`.

**Depth textures.** Between the CPU and a format with a stencil, the updates and the copies with a staging texture transfer only the depth. A copy between two textures of the GPU has the stencil too. For the CPU, a texel of `D24_UNorm_S8_UInt` is 4 bytes with the depth in the 24 low bits, and a texel of `D32_Float_S8_UInt` is one `float`.

**Resource sets.** A `ResourceLayout` describes what a slot of a pipeline expects, and a `ResourceSet` holds the resources for it. A set does not change after its creation. Create the ones that you use again, and give the rest directly to `SetGraphicsResources` or `SetComputeResources`.

```csharp
using var layout = device.CreateResourceLayout(new ResourceLayoutDescription(
    new ResourceLayoutElementDescription("Texture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
    new ResourceLayoutElementDescription("Sampler", ResourceKind.Sampler, ShaderStages.Fragment)));
using var set = device.CreateResourceSet(new ResourceSetDescription(layout, texture, device.LinearSampler));
```

**Arrays of textures.** A draw can choose among many textures when an element of the layout has a `Count`. The resources of the array follow each other in the set:

```glsl
#extension GL_EXT_nonuniform_qualifier : require
layout(set = 0, binding = 0) uniform sampler Sampler;
layout(set = 0, binding = 1) uniform texture2D Textures[];
...
Color = texture(nonuniformEXT(sampler2D(Textures[nonuniformEXT(Index)], Sampler)), Position);
```

```csharp
var limits = device.Adapter.Limits;
var size = Math.Min(1000u, Math.Min(limits.MaxTexturesPerStage, limits.MaxTexturesPerPipeline));
size = Math.Min(size, limits.MaxResourcesPerStage - 1); // The color target counts, and so do the buffers and the other textures, but not the samplers
using var layout = device.CreateResourceLayout(new ResourceLayoutDescription(
    new ResourceLayoutElementDescription("Sampler", ResourceKind.Sampler, ShaderStages.Fragment),
    new ResourceLayoutElementDescription("Textures", ResourceKind.TextureReadOnly, ShaderStages.Fragment) { Count = size }));
BindableResource[] resources = [device.LinearSampler, .. textures]; // At most `size` textures
using var set = device.CreateResourceSet(new ResourceSetDescription(layout, resources));
```

Vulkan 1.3 guarantees only a few textures and an index that is a constant of the shader. For the rest, test the features:

| Feature | What it allows |
|---|---|
| `SampledImageArrayDynamicIndexing` | an index that is the same for the whole draw |
| `SampledImageArrayNonUniformIndexing` | an index for each vertex or fragment, with `nonuniformEXT` |
| `RuntimeSizedArrays` | an array without a size in the shader |
| `PartiallyBoundArrays` | places without a texture (`default`), and fewer resources than the array has, at its end. The shader must not read them |

Write `nonuniformEXT` both around the index and around the `sampler2D`, as above. Without the second one, the shader compiles and works with some drivers only.

Without `PartiallyBoundArrays`, fill the empty places with any texture. When the limits are lower than what you need, make several draws.

The library does not know which textures a shader reads: each one of the array counts as read by each draw or dispatch. So the barriers are right for all of them, and a texture of the array cannot be a target of the current framebuffer, even when the shader does not read it: leave its place empty during this pass. The cost for the CPU grows with the array, so do not make it larger than needed.

**Planar video textures.** `PixelFormat.NV12` and `PixelFormat.P010` store 4:2:0 video frames in two planes: a full-size luma plane (plane 0) and a half-size interleaved chroma plane (plane 1). They require a 2D sampled texture with even dimensions, a single mip level and a single sample. Shaders cannot read a planar texture as a whole: create a view for each plane with `GraphicsDevice.CreatePlaneView(texture, plane, arrayLayer)`. Plane 0 is read as `R8_UNorm` (NV12) or `R16_UNorm` (P010), and plane 1 as `R8_G8_UNorm` or `R16_G16_UNorm` with the 10-bit values kept in the high bits. External planar textures are acquired and released as a whole image; `Texture.PlaneCount` still counts DMA-BUF memory planes.

**Threads.** Call `GetSwapchainFormats` on the window thread. Other members of the manager, adapters and device can be called from any thread, except disposal of the device and manager. One thread at a time can use a command buffer or a swapchain, except for [`TryWaitForPresent`](#swapchains), which any thread can call.

## Commands and submissions

A `CommandBuffer` records between `Begin` and `End`. As soon as the recording is submitted, the next one can begin: the same object serves all the frames, and it does not allocate managed memory once it has reached its size.

```csharp
commands.Begin();
commands.SetFramebuffer(framebuffer);
commands.SetFullViewports();
commands.ClearColorTarget(0, RgbaFloat.Black);
commands.SetPipeline(pipeline);
commands.SetGraphicsResourceSet(0, materials);
commands.SetVertexBuffer(0, vertices);
commands.SetIndexBuffer(indices, IndexFormat.UInt16);
commands.DrawIndexed(36);
commands.End();

SubmissionToken token = device.Submit(commands);
```

There is no render pass to begin or to end. The library begins one at the first draw to a framebuffer, and ends it when a command needs it. Keep the draws to one framebuffer together, and put the copies, the updates and the dispatches before them: each one between two draws splits the pass.

A pass loads the targets and stores them when it ends. To change a small part of a large target, call `SetRenderArea` after `SetFramebuffer`: the draws and the clears change nothing outside of this area, and many GPUs load and store only what is inside. It holds until the next `SetFramebuffer`. The scissor rectangles still apply inside of it.

To record with several threads, give each thread a command buffer and submit them together: they execute in the order of the submission.

The flags of `Begin` say how a recording is submitted: once (`OneTime`), again when the GPU has completed it (`None`), or again while the GPU still executes it (`Simultaneous`).

`Submit` returns a `SubmissionToken`, which costs nothing to keep. `IsCompleted` and `Wait` say when the GPU has completed the submission. The device releases what the completed submissions used at each new submission. An application that stops submitting for some time can call `Refresh`.

The memory of the updates and of the transient data is kept for the next recordings, up to 64 MB for each of the two. The device releases what 120 submissions and 10 seconds have not used, or 120 submissions alone when there is no space left for the next recordings. An application that stops submitting keeps this memory.

### Transient data

`WriteTransient` and `AllocateTransient` give memory that lives as long as the recording. The GPU reads it without a copy:

```csharp
commands.SetPipeline(pipeline);
commands.SetGraphicsResources(0, commands.WriteTransient(worldViewProjection), texture, device.LinearSampler);

var range = commands.AllocateTransient(6 * 16, out Span<byte> bytes);
MemoryMarshal.Cast<byte, Vector4>(bytes).Fill(Vector4.One);
commands.SetVertexBuffer(0, range);
commands.Draw(6);
```

A range is valid only in the recording that allocated it, which is checked.

### Reusing a part of a buffer or of a texture

The library keeps the resources of a recording alive, but it does not know which part of them the shaders read. Do not write a place of an atlas, or of a buffer shared by many draws, again while a recording can still read it. A `SubmissionToken` is not enough for that: the recording may be submitted later, several times, or never. `CurrentRecording` gives a token for the recording itself:

```csharp
// Before the recording: find a page that nothing can read any more
foreach (var page in pages) page.Readers.RemoveAll(static reader => reader.IsReleased);
var freePage = pages.Find(static page => page.Readers.Count == 0) ?? AddPage();

// In each recording whose draws read this page
freePage.Readers.Add(commands.CurrentRecording);
```

The recordings are not released in the order in which they began, so keep the token of each one that reads the page, not only of the last one.

`IsReleased` is true once the command buffer has let go of the recording and the GPU has completed all its submissions. The command buffer lets go of it at its next `Begin`, or with `Reset` or `Dispose`: a recording that is never submitted is then released at once. When several command buffers take turns, call `Reset` on the ones that wait for a long time.

A token costs nothing to keep, and a check does not call the driver: it sees what the last submission, wait or `Refresh` has seen.

## Colors and blending

A `BlendAttachmentDescription` says how a color target combines what a fragment shader writes, the source, with what it already has, the destination. The presets are:

| Preset | Result | The shader writes |
|---|---|---|
| `OverrideBlend` | source | any color |
| `PremultipliedAlphaBlend` | source + destination × (1 - source alpha) | a color already multiplied by its alpha |
| `AlphaBlend` | source × source alpha + destination × (1 - source alpha) | a color that is not multiplied |
| `AdditiveBlend` | source × source alpha + destination | a color that is not multiplied |

Only `PremultipliedAlphaBlend` gives a target that can itself be drawn on another one with the same preset: `AlphaBlend` also multiplies the alpha by itself.

**Two sources.** A fragment shader can write a second color for the factors of the blending. The text for the sub-pixels of a screen needs it, because each channel has its own coverage:

```glsl
layout(location = 0, index = 0) out vec4 Color;    // The premultiplied color, multiplied by the coverage
layout(location = 0, index = 1) out vec4 Coverage; // The alpha of the color, multiplied by the coverage of each channel
```

```csharp
var canUseTwoSources = (device.Features & GraphicsFeatures.DualSourceBlend) != 0;
var text = new BlendAttachmentDescription(true,
    BlendFactor.One, BlendFactor.InverseSource1Color, BlendFunction.Add,
    BlendFactor.One, BlendFactor.InverseSource1Alpha, BlendFunction.Add);
```

A pipeline that blends with the second color has a single color target.

**Linear blending.** The GPU converts the colors of an `SRgb` format: the shaders read and write linear colors, and the blending is linear. White with an alpha of 50 % on black gives the byte 188 in a target with sRGB, and 128 without it. When a texture has only the format without sRGB, for example because a display or another process gave it, render it through its sRGB counterpart:

```csharp
var description = TextureDescription.Texture2D(256, 256, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.RenderTarget | TextureUsage.MutableFormat);
using var texture = device.CreateTexture(description);
using var framebuffer = device.CreateFramebuffer(new FramebufferDescription(null,
    [new FramebufferAttachmentDescription(texture, 0) { Format = PixelFormat.B8_G8_R8_A8_UNorm_SRgb }]));
```

`Framebuffer.OutputDescription`, with which the pipelines are created, has the format of the target. To read the texture in another format, give this format to a `TextureView`. The formats have the same size and the same components, and the texture needs `TextureUsage.MutableFormat`.

**Alpha without a meaning.** The alpha of a texture that a display or another process wrote can have any value. Read such a texture through a view with a swizzle, which gives an alpha of 1 to the shaders:

```csharp
using var view = device.CreateTextureView(new TextureViewDescription(texture) { Swizzle = TextureSwizzle.Opaque });
```

A `TextureSwizzle` can also exchange the components or replace them by 0 or 1. A view that has one can only be read: it cannot be a `ResourceKind.TextureReadWrite`.

## Synchronization

The commands see all that the previous ones wrote, in the same command buffer and in those submitted before. The library follows the use of each resource, and records the barriers and the layout transitions with the precise stages. There is no API for them, with one exception.

> [!IMPORTANT]
> The draws to the same framebuffer are not ordered between them when their shaders write the same storage buffer or storage texture. Call `CommandBuffer.InsertStorageBarrier` between two draws when the second one needs what the first one wrote. It is not needed between dispatches, nor between a dispatch and a draw.

The submissions of a device execute in their order. A `GraphicsSemaphore` is only for the outside: another device, API or process, or a display.

- A **timeline** semaphore has a value that increases. The GPU and the CPU can both signal it and wait for it.
- A **binary** semaphore has one signal for one wait.

`SubmitDescription` gives the semaphores to a submission:

```csharp
using var timeline = device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));

device.Submit(new SubmitDescription
{
    CommandBuffers = [commands],
    WaitSemaphores = [new SemaphoreOperation(timeline, 1)],
    SignalSemaphores = [new SemaphoreOperation(timeline, 2)],
});

timeline.Signal(1); // The GPU was waiting for the CPU
timeline.Wait(2, Timeout.InfiniteTimeSpan);
```

> [!WARNING]
> A submission that waits for a timeline value blocks the ones that follow it, `WaitForIdle` and the disposal of the device, until something signals the value. Until then, Vulkan does not allow to use a binary semaphore signaled by one of them: its wait, its export as a sync file and the present of the frame throw, and can be tried again later.

## Swapchains

A frame is an `Acquire`, one submission that renders to the framebuffer of the swapchain, and a `Present`:

```csharp
var description = new SwapchainDescription(SwapchainSource.CreateWin32(hwnd, NativeLibrary.GetMainProgramHandle()), window.Width, window.Height, PixelFormat.D32_Float_S8_UInt, true);
var swapchain = device.CreateSwapchain(description);
var mustResize = false; // The window also sets it when its size changes

while (window.IsOpen)
{
    if (mustResize || swapchain.State == SwapchainState.NeedsResize)
    {
        swapchain.Resize(window.Width, window.Height);
        mustResize = false;
        if (swapchain.State == SwapchainState.NeedsResize)
        {
            window.WaitForEvents(); // Minimized: there is nothing to draw
            continue;
        }
    }

    var status = swapchain.Acquire();
    if (status is SwapchainStatus.Success or SwapchainStatus.Suboptimal)
    {
        mustResize |= status == SwapchainStatus.Suboptimal; // The present can succeed all the same
        commands.Begin();
        commands.SetFramebuffer(swapchain.Framebuffer);
        commands.ClearColorTarget(0, RgbaFloat.CornflowerBlue);
        commands.End();

        device.Submit(commands, swapchain);
        status = swapchain.Present();
    }

    switch (status)
    {
        case SwapchainStatus.Suboptimal: // Shown, but not at the best size
        case SwapchainStatus.OutOfDate: // Not shown
            mustResize = true;
            break;
        case SwapchainStatus.SurfaceLost:
            swapchain.Dispose();
            swapchain = device.CreateSwapchain(description with { Width = window.Width, Height = window.Height });
            break;
    }
}
swapchain.Dispose();
```

`Acquire` with a time limit can also return `Timeout`: try again later. `Resize` and `CreateSwapchain` throw a `GraphicsException` when the surface is lost during the call, or when the window does not exist any more.

- `Framebuffer` is another one after each `Acquire`: read it for each frame. Pipelines are created with `OutputDescription`.
- `State` says where the swapchain is. It is `NeedsResize` when no image can be acquired, for example while the window is minimized (the size is 0). `Width`, `Height` and `ImageCount` are then still those of the last images.
- Dispose the swapchain before the window. The disposal waits for the last frames and frees the window, even when command buffers have used the images. If `IsWindowInUse` is still true, after a failure or a lost device, dispose the device too before the window.
- `Resize` to a size that is not empty, the first `Acquire` after a change of `SyncToVerticalBlank` or `PreferredFormat`, and the disposal end the use of the images: a recording that has used one is lost, and its next command throws. Begin a new one for each frame, and let no other thread record with these images during these calls.
- On Windows, call the swapchain from the thread of the window. The driver can send messages to the window during these calls, which never end if this thread waits for the one that makes them.
- On macOS, pass a pointer to a `CAMetalLayer` to `SwapchainSource.CreateMetalLayer`, not a window or view. Keep the layer alive just like the window. Query and present on the window thread. Set the size in pixels, including the scale of the layer.
- `SwapchainSource` creates the surface of a Win32, Xlib or Wayland window. `CreateHeadless` gives a surface that nothing shows, for tests. With Xlib, call `XInitThreads` before any other function of Xlib. The display and the window belong to you, and must live longer than the swapchain.
- With `SyncToVerticalBlank`, each frame is shown and `Acquire` waits for the display. Without it, a new frame replaces the one that waits or is shown at once, with a possible tearing, when the system can.

**Transparent windows.** By default the window system ignores the alpha of the images. To see what is behind the window, set `Alpha` of the description:

```csharp
using var swapchain = device.CreateSwapchain(description with { Alpha = SwapchainAlpha.Premultiplied, ColorSrgb = false });
if (swapchain.ActiveAlpha != SwapchainAlpha.Premultiplied) UseAnOpaqueBackground();
```

- `ActiveAlpha` says what the surface does, which can be something else. With `Inherited`, an attribute of the window decides.
- The window must allow transparency too: a layer and a window that are not opaque on macOS, a visual with an alpha on X11.
- Window systems multiply and mix the stored numbers, so premultiply after the encoding for sRGB. A view ending in `_SRgb` encodes after the shader has multiplied, and makes soft edges too bright.

**Colors.** `device.Adapter.GetSwapchainFormats(source)` lists native image formats and color spaces in pairs. It works before and after creating the swapchain. The list describes the surface, not the light the screen can emit.

```csharp
var wanted = new SwapchainFormat(PixelFormat.R16_G16_B16_A16_Float, SwapchainColorSpace.ScRgb);
using var swapchain = device.CreateSwapchain(description with { PreferredFormat = wanted });
if (swapchain.Acquire() is SwapchainStatus.Success or SwapchainStatus.Suboptimal)
{
    var fallback = swapchain.ActiveFormat != wanted;
    Render(swapchain.ActiveFormat.Value, swapchain.OutputDescription, fallback);
    swapchain.Present();
}
```

- An exact match uses the requested format for both image and view. A missing or null preference keeps the original sRGB choice: `PreferBgraOrder` and `ColorSrgb`. The latter asks for an sRGB render view for [linear blending](#colors-and-blending), even on a UNorm image. If that path also fails, creation throws.
- On a screen change set `swapchain.PreferredFormat` before the next acquire. Use `Resize` to recheck an unchanged preference, even at the same size. `ActiveFormat` is null until images exist. Check it after each acquire.
- sRGB and Display P3 use the sRGB curve. A view ending in `_SRgb` already encodes linear output. With Rec. 2020, 1 is 10,000 cd/m² for PQ or relative peak white for HLG. Use 10-bit UNorm or RGBA16F for PQ and HLG. Prefer RGBA16F on KosmicKrisp because only float enables extended range on the layer.
- With scRGB on [Windows](https://learn.microsoft.com/windows/win32/direct3darticles/high-dynamic-range), 1 encodes 80 cd/m² in HDR mode and normal screen white in SDR mode. On macOS, 1 means normal screen white without EDR metadata. With metadata, [KosmicKrisp](https://github.com/LunarG/KosmicKrisp/blob/adad2398e9916187715a8e79e698ad8d1da69eb6/src/vulkan/wsi/wsi_common_metal_layer.m#L263-L266) enables system tone mapping for linear float content and sets the optical output scale to 1. Each linear unit then represents 1 cd/m² on the reference display before tone mapping.
- Headroom is peak luminance divided by normal white. On Windows divide `AdvancedColorInfo.MaxLuminanceInNits` by `SdrWhiteLevelInNits`. On macOS read `NSScreen.maximumExtendedDynamicRangeColorComponentValue`. On Wayland, when [`color-management-v1`](https://wayland.app/protocols/color-management-v1#wp_image_description_info_v1) provides the output image description, divide the target maximum (`target_luminance.max_lum`) by reference white (`luminances.reference_lum`). This is an estimate. A PQ description can specify 10,000 cd/m² even on a much dimmer screen. X11 has no standard live value.
- The library enables `VK_EXT_swapchain_colorspace` and `VK_EXT_hdr_metadata` when available. Without the first, only sRGB pairs are available. `TrySetHdrMetadata` returns false without an active HDR pair or metadata support. Leave unknown values at zero. Resizing with the same pair reapplies the metadata even after a failed attempt. Changing the active pair discards it.
- On KosmicKrisp call `TrySetHdrMetadata` before `Acquire`, which requests the [next drawable from the layer](https://developer.apple.com/documentation/quartzcore/cametallayer/edrmetadata). To set metadata for a new `PreferredFormat`, call `Resize` first and check `ActiveFormat`. The application still converts the colors.

**Partial frames.** An image that comes back still has an older frame. `ImageAge` says how many frames ago it was presented, so that a user interface draws only what has changed since:

```csharp
changes.Add(areaOfThisFrame); // One area per frame that is presented, the last one is the current frame
var age = swapchain.ImageAge;
if (age == 0 || age > changes.Count)
{
    DrawAll(commands);
}
else
{
    for (var i = 1; i <= age; i++)
    {
        var area = changes[^i];
        commands.SetRenderArea(area.X, area.Y, area.Width, area.Height);
        DrawAll(commands);
    }
}
```

The age is 0 when the content is not certain, for example for a new image, or after a present that has failed: draw everything. It is always 0 in a window with MoltenVK, whose images change their texture at each `Acquire`: each frame is then drawn completely. The images can come back in any order. The draws and `ClearColorTarget` only change the pixels of the [render area](#commands-and-submissions), so the same code draws all of a frame or a part of it. Skip what lies outside of the area to save the time of these draws.

**Presentation timing.** Set `GraphicsDeviceOptions.EnablePresentTiming` to read when previous frames reached the display. Missing extensions never prevent device creation. On `SurfaceSwapchain`, `TimingStage` reports the display stage available on the active surface (`FirstPixelVisible`, `FirstPixelOut`, `DriverReported`, or `None`), `LastPresentId` gives the monotonic identifier of the last successful `Present`, and `ReadPresentTimings` drains unread samples without waiting:

```csharp
Span<PresentTiming> timings = stackalloc PresentTiming[8];
int count = swapchain.ReadPresentTimings(timings);
for (var i = 0; i < count; i++)
{
    var sample = timings[i];
    var age = Stopwatch.GetElapsedTime(sample.Timestamp);
}
```

- Each `PresentTiming.Timestamp` is converted to the clock of `Stopwatch.GetTimestamp()` using calibrated timestamps (`VK_KHR_calibrated_timestamps`) when needed. Samples that have no display timestamp or cannot be converted to the `Stopwatch` clock are omitted.
- The library prefers `VK_EXT_present_timing` (with `VK_KHR_present_id2`, `VK_KHR_get_surface_capabilities2` and `VK_KHR_calibrated_timestamps`), choosing `FirstPixelVisible` over `FirstPixelOut`, and falls back to `VK_GOOGLE_display_timing` (`DriverReported`). GPU completion and dequeue stages are never reported as display times.
- Unread timings are kept in a bounded buffer that drops the oldest entries when full, so presenting without reading never stalls. Call `LastPresentId`, `TimingStage` and `ReadPresentTimings` on the swapchain thread.

**Low latency.** With `SyncToVerticalBlank`, finished frames wait in a queue for the display, and each one adds a refresh between an input and the screen. To have at most one frame in this queue, set `GraphicsDeviceOptions.EnablePresentWait` and wait for the last present before reading the input of the next frame:

```csharp
if (swapchain.TryWaitForPresent(swapchain.LastPresentId, TimeSpan.FromMilliseconds(50)) || !window.IsVisible)
{
    ReadInput();
    RenderFrame(); // Acquire, Submit and Present
}
```

- `TryWaitForPresent` returns `false` only when the present still waits for the display after the timeout. `TimeSpan.Zero` asks without waiting, and there is no unlimited wait: the window system can keep a present for as long as the window is hidden or minimized.
- It returns `true` when this present or a later one is on the display, and also when nothing will say it: after a `Resize` that replaced its images, when the surface is out of date or lost, or when the wait is not supported. The loop goes on, and `Acquire` reports what is wrong. An identifier that was not presented yet throws.
- Any thread can call it while another one uses or disposes the swapchain, for example to wake the window thread up. A call that replaces the images, or the disposal, ends these waits: it can block a few milliseconds for that.
- `CanWaitForPresent` says whether the active surface supports it. The library uses `VK_KHR_present_wait2` with `VK_KHR_present_id2`, or `VK_KHR_present_wait` with `VK_KHR_present_id`. It works with and without `EnablePresentTiming`. The time between the light of the screen and the end of the wait depends on the driver.
- With MoltenVK, `CanWaitForPresent` is `false` and `TryWaitForPresent` returns `true` at once, although the driver has these extensions: its wait ends when the GPU has finished the frame, before the display shows it. The times of `ReadPresentTimings` do come from the display there. KosmicKrisp waits for the display.
- `PreferMinimumImageCount` of the description asks for the smallest count of images that the surface allows, instead of one more. This also shortens the queue, without any extension, but `Acquire` waits longer and a late frame is more often shown one refresh later. `ImageCount` says what the driver gave.

The device needs `GraphicsFeatures.Presentation` for these surfaces, which is enabled when the system has it. A swapchain written outside of the library does not need it.

## Writing a swapchain

`Swapchain` is an abstract class. Derive from it to present to something that Vulkan does not know: a compositor of your own, a display, a video encoder, a memory that another process reads. The code that renders does not see the difference.

The base class checks the order of the calls, creates the framebuffers and the depth texture, transfers the images between the device and the target, orders the submission with the semaphores, and keeps the images alive while something uses them. The derived class says which image is free, and gives it to the target:

| Method | Role |
|---|---|
| `ResizeCore` | Creates the images, prepares the target, then calls `SetImages` |
| `AcquireCore` | Finds a free image, and the semaphore to wait for if the target may still read it |
| `GetPresentSemaphore` | Optional: the semaphore that the frame signals for the target |
| `RecordPresentCore` | Optional: commands after the ones of the frame, for example a copy, in the command buffer of `GetPresentCommandBuffer` |
| `PresentCore` | Gives the image to the target |
| `CancelAcquireCore` | Optional: takes back an image that is not presented |
| `DisposeCore` | Optional: disposes what the derived class owns |

The methods are called by the thread that uses the swapchain, and no lock is held.

### Copy the images to the CPU

This one works with any driver, Lavapipe included. The target never sees the textures, so they are ordinary ones:

```csharp
sealed class MemorySwapchain : Swapchain
{
    private const int FrameCount = 2;
    private readonly Texture?[] _staging = new Texture?[FrameCount];
    private readonly Action<MappedResource> _show;
    private int _next;

    public MemorySwapchain(GraphicsDevice device, uint width, uint height, Action<MappedResource> show) : base(device)
    {
        _show = show;
        Resize(width, height);
    }

    protected override void ResizeCore(uint width, uint height)
    {
        var description = TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.RenderTarget);
        var images = new SwapchainImage[FrameCount];
        for (var i = 0; i < FrameCount; i++)
        {
            _staging[i]?.Dispose();
            _staging[i] = Device.CreateTexture(description with { Usage = TextureUsage.Staging });
            images[i] = new SwapchainImage(Device.CreateTexture(description));
        }
        SetImages(images, PixelFormat.D32_Float_S8_UInt, null);
    }

    protected override SwapchainStatus AcquireCore(TimeSpan timeout, out SwapchainAcquisition acquisition)
    {
        acquisition = new SwapchainAcquisition(_next) { IsContentKept = true }; // Always free: PresentCore waits for the GPU
        _next = (_next + 1) % FrameCount;
        return SwapchainStatus.Success;
    }

    protected override void RecordPresentCore(int imageIndex)
        => GetPresentCommandBuffer().CopyTexture(GetImage(imageIndex), _staging[imageIndex]!);

    protected override SwapchainStatus PresentCore(int imageIndex, SubmissionToken submission)
    {
        submission.Wait();
        var staging = _staging[imageIndex]!;
        _show(Device.Map(staging, MapMode.Read));
        Device.Unmap(staging);
        return SwapchainStatus.Success;
    }

    protected override void DisposeCore()
    {
        foreach (var staging in _staging) staging?.Dispose();
    }
}
```

### Share the images with a compositor

Without a copy, the target reads the memory of the textures. The images are sent once, then each frame sends a fence and receives another one. This is the part that matters, for dma-buf images and sync files. `_compositor` is your protocol:

```csharp
sealed class SharedSwapchain(GraphicsDevice device, ICompositor compositor) : Swapchain(device)
{
    private const int FrameCount = 3;
    private readonly ICompositor _compositor = compositor;
    private readonly Frame[] _frames = new Frame[FrameCount];
    private int _surface;
    private int _next;

    protected override void ResizeCore(uint width, uint height)
    {
        var description = TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.RenderTarget);
        var export = new TextureExportDescription(ExternalMemoryHandleType.DmaBuf) { DrmFormatModifiers = _compositor.Modifiers };

        // How the compositor finds each image
        var state = new ExternalTextureState(TextureLayout.General, ExternalTextureOwner.Foreign);

        var surface = _surface + 1;
        var textures = new Texture?[FrameCount];
        try
        {
            for (var i = 0; i < FrameCount; i++)
            {
                _frames[i].Acquired ??= Device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary));
                _frames[i].Rendered ??= Device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary) { ExportType = ExternalSemaphoreHandleType.SyncFd });

                var texture = textures[i] = Device.CreateExportableTexture(description, export);
                var planes = new TexturePlaneLayout[texture.PlaneCount];
                for (var plane = 0; plane < planes.Length; plane++) planes[plane] = texture.GetPlaneLayout(plane);
                var fd = texture.ExportMemory(out _);
                try
                {
                    _compositor.Attach(surface, i, fd, texture.DrmFormatModifier, planes); // Duplicates the descriptor
                }
                finally
                {
                    _compositor.Close(fd);
                }
            }

            // Last: from here, the images belong to the base class
            SetImages(Array.ConvertAll(textures, texture => new SwapchainImage(texture!, state) { AcquireState = state }), null, null);
        }
        catch
        {
            _compositor.Detach(surface);
            foreach (var texture in textures) texture?.Dispose();
            throw;
        }
        _surface = surface;

        // The compositor shows these images until the first frame of the next surface
        _compositor.WhenReleased(surface, HoldImages());
    }

    protected override SwapchainStatus AcquireCore(TimeSpan timeout, out SwapchainAcquisition acquisition)
    {
        acquisition = default;
        ref var frame = ref _frames[_next];

        // The GPU has completed the last use of the image: its semaphores are free
        if (!frame.LastUse.Wait(timeout)) return SwapchainStatus.Timeout;

        // The compositor gives the image back with a fence, -1 when it has already finished
        if (!_compositor.TryGetRelease(_surface, _next, timeout, out var fence)) return SwapchainStatus.Timeout;
        try
        {
            frame.Acquired!.ImportHandle(ExternalSemaphoreHandleType.SyncFd, fence);
        }
        finally
        {
            _compositor.Close(fence);
        }

        acquisition = new SwapchainAcquisition(_next, frame.Acquired!) { IsContentKept = true };
        _next = (_next + 1) % FrameCount;
        return SwapchainStatus.Success;
    }

    protected override SemaphoreOperation? GetPresentSemaphore(int imageIndex) => _frames[imageIndex].Rendered!;

    protected override SwapchainStatus PresentCore(int imageIndex, SubmissionToken submission)
    {
        _frames[imageIndex].LastUse = submission;
        var fence = _frames[imageIndex].Rendered!.ExportHandle();
        try
        {
            _compositor.Commit(_surface, imageIndex, fence); // Duplicates the descriptor
        }
        finally
        {
            _compositor.Close(fence);
        }
        return SwapchainStatus.Success;
    }

    protected override void CancelAcquireCore(int imageIndex, SubmissionToken submission) => _frames[imageIndex].LastUse = submission;

    protected override void DisposeCore()
    {
        foreach (var frame in _frames)
        {
            frame.Acquired?.Dispose();
            frame.Rendered?.Dispose();
        }
    }

    private struct Frame
    {
        public GraphicsSemaphore? Acquired;
        public GraphicsSemaphore? Rendered;
        public SubmissionToken LastUse;
    }
}
```

What to decide in a real one:

- **Resize.** The target can show an old image until the first frame with the new ones. `HoldImages` keeps the images of the last `SetImages` alive: dispose its result when the target says that it has finished, or when it never had one of these images to show.
- **Shutdown.** `DisposeCore` stops the target. If the target may go on after it, because it is in another process or could not be stopped, let an object that lives longer dispose the result of `HoldImages`, before the disposal of the device.
- **Abandoned frames.** A `Resize` or a disposal can come after `Acquire` or after the submission. The base class consumes the signals of the semaphores that nobody waits for, then calls `CancelAcquireCore`: the semaphores and the image are free when the token that it receives is completed.
- **Images from elsewhere.** When the display allocates the images (with GBM for example), import them: see `ImportTexture` below. Give what must live as long as the images to the last parameter of `SetImages`: it is disposed when the GPU and the target have both finished with them.
- **Partial frames.** `ImageAge` is 0 until the implementation says that nothing but the frames writes to the images: with `SwapchainAcquisition.IsContentKept`, and for the external ones with the `AcquireState` in which the target gives them back. The base class counts the frames.
- **Linear colors.** When the target wants images without sRGB, create them with `TextureUsage.MutableFormat`, and give the format with sRGB to `SetImages`: the framebuffers have it, and the images keep theirs.
- **Errors.** When `ResizeCore` throws, the swapchain has nothing to acquire until the next `Resize`. Call `SetImages` last, so that the target already knows the images; until then the textures are yours to dispose. When `PresentCore` throws, the image is still submitted and `Present` can be called again. Call `Fault` first when the target is lost: the swapchain can then only be disposed. The base class does it when the fence of the frame was already exported.

Two complete implementations are in [XenoAtom.Graphics.Swapchain.Tests](../src/XenoAtom.Graphics.Swapchain.Tests): [SoftwareSwapchain](../src/XenoAtom.Graphics.Swapchain.Tests/SoftwareSwapchain.cs), and [SharedSwapchain](../src/XenoAtom.Graphics.Swapchain.Tests/SharedSwapchain.cs) with its [Compositor](../src/XenoAtom.Graphics.Swapchain.Tests/Compositor.cs) on a second device. They use only the public API.

## Sharing textures and semaphores

An external texture is shared with another device, API or process:

| Method | The memory |
|---|---|
| `CreateExportableTexture` | is allocated by the device, and `Texture.ExportMemory` gives a handle to it |
| `ImportTexture` | comes from an external handle, including one exported by another Vulkan device |
| `WrapTexture` | belongs to a `VkImage` of the same device that other code created and destroys |

| Handle | Understood by | Feature |
|---|---|---|
| `DmaBuf` | other drivers, GPUs and displays on Linux | `ExternalMemoryDmaBuf`, and `DrmFormatModifier` for the tiled images |
| `OpaqueFd` | the same driver and device on Linux | `ExternalMemoryFd` |
| `OpaqueWin32` | the same driver and device on Windows | `ExternalMemoryWin32` |
| `D3D11Texture` | Direct3D 11 NT handles on Windows (import only) | `ExternalMemoryWin32`, and `Win32KeyedMutex` for keyed mutex handovers |
| `IOSurface` | Metal, Core Video and CPU access on macOS with MoltenVK | `MetalObjects` |
| `MTLSharedEvent` | Metal shared events for timeline semaphores on macOS with MoltenVK | `MetalObjects` |

`GraphicsAdapter.TryGetExternalTextureProperties` says whether a description can be exported or imported, and `GraphicsAdapter.GetDrmFormatModifiers` lists the modifiers of a format.

The library cannot know what the other side does with the texture. A submission says when the device receives it and when it gives it back, with the Vulkan layout and the owner on the other side. Between the two, the texture is used like any other one:

```csharp
var plane = new TexturePlaneLayout(Offset: 0, RowPitch: stride);
using var image = device.ImportTexture(
    TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.Sampled),
    TextureImportDescription.FromDmaBuf(fd, modifier, plane));

var outside = new ExternalTextureState(TextureLayout.General, ExternalTextureOwner.Foreign);
device.Submit(new SubmitDescription
{
    CommandBuffers = [commands],
    WaitSemaphores = [producerDone],
    SignalSemaphores = [consumerDone],
    AcquiredTextures = [new ExternalTextureTransfer(image, outside)],
    ReleasedTextures = [new ExternalTextureTransfer(image, outside)],
});
```

- `ExternalTextureOwner.Foreign` is another GPU, a display or the CPU. `External` is another Vulkan device with the same driver. `None` changes only the layout.
- Acquire a texture with `ExternalTextureState.Discarded` when its content is not needed, such as before its first use.
- The texture can stay with the device for several submissions: acquire it in the first one, and release it in the last one. A command buffer that uses a texture that is not acquired is refused.
- An external texture has only the usages that you ask for. Add `TransferSource` or `TransferDestination` to copy it. A layout outside, such as `TextureLayout.TransferSource`, needs its usage too.
- With `TextureUsage.MutableFormat`, the texture can be read and rendered in its format with or without sRGB, and in no other one.
- The images of a swapchain are transferred by the swapchain only: a submission that lists one of them is refused.

**Direct3D 11 frames.** Import a shared Direct3D 11 texture created with `D3D11_RESOURCE_MISC_SHARED_NTHANDLE` through `TextureImportDescription.FromD3D11Texture(ntHandle)` (legacy KMT handles are not supported). Hand over the texture in `TextureLayout.General` (or `ExternalTextureState.Discarded` on acquire) and synchronize either with a shared timeline fence (`ExternalSemaphoreHandleType.D3D11Fence` on `GraphicsSemaphore.ImportHandle`) or with a keyed mutex (`ExternalTextureTransfer.AcquireKeyed` and `ReleaseKeyed`, requiring `GraphicsFeatures.Win32KeyedMutex` and a Direct3D texture created with `D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX | D3D11_RESOURCE_MISC_SHARED_NTHANDLE`).

```csharp
// Import once, then close the NT handles
using var frame = device.ImportTexture(nv12, TextureImportDescription.FromD3D11Texture(textureHandle));
using var y = device.CreatePlaneView(frame, 0, slice);
using var uv = device.CreatePlaneView(frame, 1, slice);

// Handover with a keyed mutex (throws TimeoutException if the driver reports VK_TIMEOUT on submit)
device.Submit(new SubmitDescription
{
    CommandBuffers = [commands],
    AcquiredTextures = [ExternalTextureTransfer.AcquireKeyed(frame, key: 1, TimeSpan.FromMilliseconds(100))],
    ReleasedTextures = [ExternalTextureTransfer.ReleaseKeyed(frame, key: 2)],
});

// Or handover with a shared Direct3D 11/12 timeline fence
using var fence = device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
fence.ImportHandle(ExternalSemaphoreHandleType.D3D11Fence, fenceHandle);
var d3dOwner = (device.Features & GraphicsFeatures.ForeignQueueFamily) != 0 ? ExternalTextureOwner.Foreign : ExternalTextureOwner.External;
var d3dState = new ExternalTextureState(TextureLayout.General, d3dOwner);
device.Submit(new SubmitDescription
{
    CommandBuffers = [commands],
    WaitSemaphores = [new SemaphoreOperation(fence, producerValue)],
    AcquiredTextures = [new ExternalTextureTransfer(frame, d3dState)],
    ReleasedTextures = [new ExternalTextureTransfer(frame, d3dState)],
    SignalSemaphores = [new SemaphoreOperation(fence, consumerValue)],
});
```

**Metal frames on macOS.** Check `GraphicsFeatures.MetalObjects` (`VK_EXT_metal_objects`). MoltenVK supports both import and export of IOSurfaces and Metal shared events. KosmicKrisp supports Metal heaps through `VK_EXT_external_memory_metal` and lacks IOSurface and shared event support. On that driver, lock the surface on the CPU and upload its planes with `UpdateTexture`.

Import a live `IOSurfaceRef` and an idle `id<MTLSharedEvent>` once. The import preserves the event value and replaces the native `VkSemaphore` behind `GraphicsSemaphore.Handle`. For each frame, wait for the producer’s value, sample the image and signal a higher value. Use `ExternalTextureOwner.External` with `TextureLayout.General` for the handover.

```csharp
var description = TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.Sampled);
using var image = device.ImportTexture(description, TextureImportDescription.FromIOSurface(ioSurface));
using var timeline = device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
timeline.ImportHandle(ExternalSemaphoreHandleType.MTLSharedEvent, sharedEvent);

// Record commands that sample image, then submit them.
var outside = new ExternalTextureState(TextureLayout.General, ExternalTextureOwner.External);
device.Submit(new SubmitDescription
{
    CommandBuffers = [commands],
    WaitSemaphores = [new(timeline, producerValue)],
    AcquiredTextures = [new(image, outside)],
    ReleasedTextures = [new(image, outside)],
    SignalSemaphores = [new(timeline, consumerValue)]
});
```

- Use one mip level, layer and sample. For BGRA8, RGBA8 and RGBA16F, match the size, bytes per pixel and pixel format. Rows may have whole-pixel padding. MoltenVK exports surfaces without a pixel format code, so pass the format along with the reference.
- For NV12, use `CreatePlaneView` for Y and UV. [MoltenVK 1.4.2](https://github.com/KhronosGroup/MoltenVK/blob/v1.4.2/MoltenVK/MoltenVK/GPUObjects/MVKImage.mm#L1088-L1136) requires six bytes per 2×2 element and a 2×2 element on the UV plane. Surfaces it exports have this layout. A typical Core Video NV12 buffer describes 1×1 elements and needs a CPU upload instead.
- To produce frames, use `CreateExportableTexture` with `new TextureExportDescription(ExternalMemoryHandleType.IOSurface)` and call `ExportMemory(out _)`. Set `SemaphoreDescription.ExportType` to `ExternalSemaphoreHandleType.MTLSharedEvent` on a timeline semaphore and call `ExportHandle()`.
- For CPU access, wait for the submission that released the surface, then use `IOSurfaceLock` and `IOSurfaceUnlock`. Respect the row pitch of each plane. Unlock before the next acquire.

**Semaphores.** `ExportHandle` and `ImportHandle` share a semaphore. A sync file (`SyncFd`) is one signal of a binary semaphore: export it after the submission that signals it, and import it before the submission that waits for it, at each frame. The semaphore that imports it must be unsignaled, and not shared by an opaque handle. An opaque handle (`OpaqueFd`, `OpaqueWin32`) or a Direct3D fence (`D3D11Fence`) is the semaphore itself: share it once. The device then cannot see what the other side submits: before you use a binary semaphore whose signal depends on a value of a shared timeline, be sure that the other side has submitted the signal of this value.

**Handles.** Each call to `ExportMemory` or `ExportHandle` gives you an owned handle. Close file descriptors and Windows handles. Release each exported `IOSurfaceRef` with `CFRelease` and each exported `MTLSharedEvent` with `objc_release`. Imports borrow your handle for the duration of `ImportTexture` or `ImportHandle`. The library duplicates or retains what it keeps, so you can close or release your reference after the call.

## Debugging and measuring

`new GraphicsManagerOptions(debug: true)` enables the names and the labels of the objects for tools such as RenderDoc, and the Khronos validation layer when it is installed ([Vulkan SDK](https://vulkan.lunarg.com/), or the package `vulkan-validationlayers` on Linux). The messages go to the console or to your callback. Without this layer, nothing checks the calls to Vulkan, and one warning of the kind `DebugLogKind.Validation` says so. `SynchronizationValidation` checks the barriers too, and is slower. A warning says when the layer is too old for it.

```csharp
var options = new GraphicsManagerOptions(debug: true) { SynchronizationValidation = true };
using var manager = GraphicsManager.Create(options);
```

- To validate MoltenVK through a loader, select its driver manifest with `VK_DRIVER_FILES` and use a layer built with `VK_KHR_portability_subset` support. If the layer reports that extension as unknown, point `VK_LAYER_PATH` at a compatible layer directory. The macOS 1.4.309 layer supports it.
- `GraphicsDeviceObject.Name` names an object. `PushDebugGroup`, `PopDebugGroup` and `InsertDebugMarker` label the commands.
- `TimestampQueryPool` and `CommandBuffer.WriteTimestamp` measure GPU time. MoltenVK can signal submission completion before its [Metal completion handler](https://github.com/KhronosGroup/MoltenVK/blob/v1.4.2/MoltenVK/MoltenVK/Commands/MVKCommandBuffer.mm#L1326-L1339) makes the timestamps available to the CPU. If `TryGetTimestamp` returns `false` after the token completes, keep the query and try again later.
- `GraphicsDevice.GetMemoryStatistics` gives the memory that the resources use, and the memory reserved from the driver.
- The library throws a `GraphicsException` for a wrong use or a failure of the driver. A `GraphicsDeviceLostException` means that the GPU was reset or removed: dispose the device and all its objects, and create them again.

**Other Vulkan code.** `GraphicsDevice.VulkanInfo` gives the native handles. Call the functions of the queue inside of `VulkanInfo.LockGraphicsQueue`, because Vulkan does not allow two threads to use it. `VulkanInfo.GetRestingImageLayout` is the layout of a texture between the submissions, in which native commands find it and must leave it. `CommandBuffer.Handle` lets them record in a command buffer of the library.

## Limits

- There is one queue, which does the graphics, the compute, the copies and the presentation.
- There is no hardware YCbCr sampler conversion: read `PixelFormat.NV12` and `PixelFormat.P010` planes separately through `GraphicsDevice.CreatePlaneView` and convert to RGB in the shader.
- With NVIDIA driver 610.88 on Windows, a shared Direct3D 11 texture in `PixelFormat.NV12` with 64 x 64 pixels has wrong chroma in Vulkan. With 64 x 1024 pixels, it is right.
- A dma-buf has one file descriptor for all its planes.
- Vulkan says when a present is finished only with `VK_EXT_swapchain_maintenance1` or `VK_KHR_swapchain_maintenance1`. Without them, the library destroys the old images of a window when the queue has completed the work submitted until their replacement. This is the usual way, but Vulkan does not guarantee that it is enough. A validation layer older than 1.4.321 does not know the second extension, so it is not used there.
- There is no tessellation and no ASTC compression.

## Migrating from the previous API

The versions up to 0.12 have the API of Veldrid. What changes without an error of the compiler:

- **Features.** A device enables `GraphicsFeatures.Default`, and not all that the adapter has. Ask for the other ones.
- **Views.** A `TextureView` with another format needs a texture created with `TextureUsage.MutableFormat`.
- **Synchronization.** `Submit` returns a token instead of signaling a fence. There is no wait for any of several tokens: wait for each one, or signal a timeline semaphore.
- **Lifetime.** There is no `DisposeWhenIdle`: `Dispose` does not wait, except for the device and a window swapchain, and the resource lives as long as the GPU uses it.
- **Layouts.** The library makes all the transitions. Native code finds a texture in the layout of `VulkanInfo.GetRestingImageLayout`.
- **Windows.** The format of a surface is the one that the system prefers: create the pipelines with `Swapchain.OutputDescription`. With `SyncToVerticalBlank`, the presentation is strictly in order and never tears, even when a frame is late.
- **Checks.** Many wrong uses that Vulkan left undefined now throw: textures of an invalid shape or usage, copies and draws out of a buffer, push constants out of the declared ranges, views and shaders that do not match.

What is renamed or removed:

| Before | Now |
|---|---|
| `CommandBufferPool`, `PoolManager` | `GraphicsDevice.CreateCommandBuffer`: there is no pool to manage |
| `SubmitCommands` | `Submit` |
| `Fence`, `ResetFence`, `WaitForFence` | `SubmissionToken`, or a timeline `GraphicsSemaphore` |
| `SwapBuffers` | `Swapchain.Acquire`, `GraphicsDevice.Submit(commands, swapchain)` and `Swapchain.Present` |
| `BackendInfo` | `VulkanInfo` |
| `GetVkImageLayout` | `VulkanInfo.GetRestingImageLayout` |
| `OverrideImageLayout`, `TransitionImageLayout` | removed, see **Layouts** above. For a shared texture, `SubmitDescription.AcquiredTextures` and `ReleasedTextures` |
| `CreateTexture` with a native image | `WrapTexture` |
| `GraphicsDeviceFeatures`, a class | the flags `GraphicsFeatures`. The sizes of the subgroups are in `GraphicsAdapter` |
| `VulkanManagerOptions`, `VulkanDeviceOptions` | the fields of `GraphicsManagerOptions` and `GraphicsDeviceOptions` |
| `GraphicsQueryPool`, `WriteTimestampQuery` | `TimestampQueryPool`, `WriteTimestamp` |
| `DumpStatistics` | `GetMemoryStatistics` |
| `VertexElementSemantic` | removed: Vulkan uses the location of the element |
| `OutputDescription.ColorAttachments`, an array | a read-only span: the description never changes |
| `BlendStateDescription.SingleOverrideBlend` and the others, fields | properties, which give a new value at each call |
| `BlendAttachmentDescription.Disabled`, `BlendStateDescription.SingleDisabled` | `OverrideBlend`, `SingleOverrideBlend`: they give the same result, and no longer enable the blending |
| `ShaderDescription.Debug` | removed: it had no effect |
| the tessellation stages, `TextureCompressionASTC` | removed: they were not complete |
