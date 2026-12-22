// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// A shader module, for the creation of a <see cref="Pipeline"/>. It can be disposed once the pipelines are created. See <see cref="ShaderDescription"/>.
/// </summary>
public sealed unsafe class Shader : GraphicsDeviceObject
{
    // Pinned, and ended by a zero
    private readonly byte[] _entryPoint;

    internal readonly VkShaderModule VkShaderModule;

    internal Shader(GraphicsDevice device, in ShaderDescription description) : base(device)
    {
        Stage = description.Stage;

        // The caller's bytes may move or go away
        var name = description.EntryPoint.Bytes;
        _entryPoint = GC.AllocateArray<byte>(name.Length + 1, pinned: true);
        name.CopyTo(_entryPoint);
        try
        {
            fixed (byte* code = description.ShaderBytes)
            {
                var info = new VkShaderModuleCreateInfo { codeSize = (nuint)description.ShaderBytes.Length, pCode = (uint*)code };
                vkCreateShaderModule(device.VkDevice, info, null, out var module).VkCheck("Unable to create a shader module.");
                VkShaderModule = module;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the stage of the shader.
    /// </summary>
    public ShaderStages Stage { get; }

    /// <summary>
    /// Gets the name of the entry point of the shader.
    /// </summary>
    public ReadOnlySpanUtf8 EntryPoint => new(_entryPoint.AsSpan(0, _entryPoint.Length - 1));

    // Valid as long as the shader
    internal byte* NativeEntryPoint => (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(_entryPoint));

    private protected override void SetNativeName(string name) => Device.SetNativeName(VK_OBJECT_TYPE_SHADER_MODULE, VkShaderModule.Value.Handle, name);

    internal override void DestroyNative() => vkDestroyShaderModule(Device.VkDevice, VkShaderModule, null);
}
