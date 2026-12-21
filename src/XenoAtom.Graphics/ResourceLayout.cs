using System;

namespace XenoAtom.Graphics
{
    /// <summary>
    /// A device resource which describes the layout and kind of <see cref="IBindableResource"/> objects available
    /// to a shader set.
    /// See <see cref="ResourceLayoutDescription"/>.
    /// </summary>
    public abstract class ResourceLayout : GraphicsDeviceObject
    {
        internal readonly ResourceLayoutDescription Description;
        internal readonly uint DynamicBufferCount;

        internal ResourceLayout(GraphicsDevice device, in ResourceLayoutDescription description) : base(device)
        {
            Description = description;
            foreach (ResourceLayoutElementDescription element in description.Elements)
            {
                if ((element.Options & ResourceLayoutElementOptions.DynamicBinding) != 0)
                {
                    DynamicBufferCount += 1;
                }
            }
        }
    }
}
