
namespace XenoAtom.Graphics;

/// <summary>
/// A version of Vulkan or of a driver.
/// </summary>
/// <param name="Major">The major number.</param>
/// <param name="Minor">The minor number.</param>
/// <param name="Subminor">The subminor number.</param>
/// <param name="Patch">The patch number.</param>
public readonly record struct GraphicsVersion(int Major, int Minor, int Subminor, int Patch)
{
    /// <summary>
    /// Gets the version used when there is none.
    /// </summary>
    public static GraphicsVersion Unknown => default;

    /// <summary>
    /// Gets a value indicating whether this is a version, and not <see cref="Unknown"/>.
    /// </summary>
    public bool IsKnown => this != Unknown;

    /// <inheritdoc />
    public override string ToString()
    {
        return $"{Major}.{Minor}.{Subminor}.{Patch}";
    }
}