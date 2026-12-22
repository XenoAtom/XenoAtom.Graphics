// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// Controls how the texels of a texture are read by a shader. See <see cref="SamplerDescription"/>.
/// </summary>
public sealed unsafe class Sampler : GraphicsDeviceObject
{
    internal readonly VkSampler VkSampler;

    internal Sampler(GraphicsDevice device, in SamplerDescription description) : base(device)
    {
        try
        {
            VkFormats.GetFilterParams(description.Filter, out var minFilter, out var magFilter, out var mipmapMode);
            var info = new VkSamplerCreateInfo
            {
                addressModeU = VkFormats.VdToVkSamplerAddressMode(description.AddressModeU),
                addressModeV = VkFormats.VdToVkSamplerAddressMode(description.AddressModeV),
                addressModeW = VkFormats.VdToVkSamplerAddressMode(description.AddressModeW),
                minFilter = minFilter,
                magFilter = magFilter,
                mipmapMode = mipmapMode,
                compareEnable = description.ComparisonKind != null,
                compareOp = description.ComparisonKind is { } comparison ? VkFormats.VdToVkCompareOp(comparison) : VK_COMPARE_OP_NEVER,
                anisotropyEnable = description.Filter == SamplerFilter.Anisotropic,
                maxAnisotropy = description.MaximumAnisotropy,
                minLod = description.MinimumLod,
                maxLod = description.MaximumLod,
                mipLodBias = description.LodBias,
                borderColor = VkFormats.VdToVkSamplerBorderColor(description.BorderColor)
            };
            vkCreateSampler(device.VkDevice, info, null, out var sampler).VkCheck("Unable to create a sampler.");
            VkSampler = sampler;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private protected override void SetNativeName(string name) => Device.SetNativeName(VK_OBJECT_TYPE_SAMPLER, VkSampler.Value.Handle, name);

    internal override void DestroyNative() => vkDestroySampler(Device.VkDevice, VkSampler, null);
}
