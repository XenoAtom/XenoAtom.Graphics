namespace XenoAtom.Graphics;

/// <summary>
/// Specifies the stages of a graphics pipeline.
/// </summary>
public enum GraphicsPipelineStage
{
    /// <summary>
    /// The top of the pipeline.
    /// </summary>
    TopOfPipe = 0,
    /// <summary>
    /// The bottom of the pipeline.
    /// </summary>
    BottomOfPipe = 1,
    /// <summary>
    /// The stage of the pipeline where vertex shading occurs.
    /// </summary>
    VertexShader = 2,
    /// <summary>
    /// The stage of the pipeline where geometry shading occurs.
    /// </summary>
    GeometryShader = 3,
    /// <summary>
    /// The stage of the pipeline where fragment shading occurs.
    /// </summary>
    FragmentShader = 4,
    /// <summary>
    /// The stage of the pipeline where early fragment tests (depth and stencil tests before fragment shading) occur.
    /// </summary>
    EarlyFragmentTests = 5,
    /// <summary>
    /// The stage of the pipeline where late fragment tests (depth and stencil tests after fragment shading) occur.
    /// </summary>
    LateFragmentTests = 6,
    /// <summary>
    /// The stage of the pipeline where color attachment output occurs.
    /// </summary>
    ColorAttachmentOutput = 7,
    /// <summary>
    /// The stage of the pipeline where compute shading occurs.
    /// </summary>
    ComputeShader = 8,
    /// <summary>
    /// The stage of the pipeline where transfer operations occur.
    /// </summary>
    Transfer = 9,
    /// <summary>
    /// The stage of the pipeline where all graphics pipeline stages occur.
    /// </summary>
    AllGraphics = 10,
    /// <summary>
    /// The stage of the pipeline where all commands occur.
    /// </summary>
    AllCommands = 11
}
