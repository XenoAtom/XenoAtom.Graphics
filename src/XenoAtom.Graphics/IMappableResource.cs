namespace XenoAtom.Graphics
{
    /// <summary>
    /// A resource that can be mapped into CPU-visible memory with <see cref="GraphicsDevice.Map(IMappableResource, MapMode, uint)"/>: a <see cref="DeviceBuffer"/> or a <see cref="Texture"/>.
    /// It cannot be implemented by other code.
    /// </summary>
    public interface IMappableResource
    {
        // It is internal to keep the other assemblies from implementing the interface
        internal GraphicsDeviceObject DeviceObject { get; }
    }
}
