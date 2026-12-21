
namespace XenoAtom.Graphics;

public readonly record struct GraphicsVersion(int Major, int Minor, int Subminor, int Patch)
{
    public static GraphicsVersion Unknown => default;

    public bool IsKnown => this != Unknown;

    public override string ToString()
    {
        return $"{Major}.{Minor}.{Subminor}.{Patch}";
    }
}