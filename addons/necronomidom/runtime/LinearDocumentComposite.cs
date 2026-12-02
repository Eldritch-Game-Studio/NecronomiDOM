#nullable enable
using Godot;

namespace NecronomiDom.Runtime;

/// <summary>Linear-light source-over, including the already rendered scene. Input remains on DocumentHost.</summary>
[GodotClass]
internal partial class LinearDocumentComposite : PolygonComposite
{
    private static readonly StringName DestinationLinearParameter = new("destination_linear");
    private bool? _destinationLinear;

    /// <summary>The scene-colour read uses integral device bounds, with a two-pixel guard for the renderer's
    /// position/extent conversion. BackBufferCopy clips the guarded region to the physical destination.</summary>
    private readonly BackBufferCopy _sceneCopy;

    /// <summary><paramref name="sceneCopy"/> must be a sibling drawn before this composite, in the same viewport.
    /// Its transform is neutralized without making it top-level (which would change draw order).</summary>
    internal LinearDocumentComposite(BackBufferCopy sceneCopy)
    {
        LinearTarget = true;
        CompositeMaterial.Shader = WebPaintShaders.LinearDocument;
        _sceneCopy = sceneCopy;
        _sceneCopy.CopyMode = BackBufferCopy.CopyModeEnum.Rect;
        _sceneCopy.Visible = false;
    }

    protected override void ConfigureDeviceCoverage()
    {
        bool linear = GetViewport().UseHdr2D;
        if (_destinationLinear == linear) return;
        CompositeMaterial.SetShaderParameter(DestinationLinearParameter, linear);
        _destinationLinear = linear;
    }

    protected override void DeviceCoverageChanged(Rect2 local, bool painted)
    {
        if (painted)
        {
            // Keep both Rect and its effective canvas transform in device space. Inverse-transforming the
            // quad into CSS space loses copy texels through float round trips and integer truncation;
            // renderers that consume the untransformed copy rectangle also require physical coordinates.
            Transform2D transform = _sceneCopy.GetViewportTransform().AffineInverse();
            if (_sceneCopy.GetGlobalTransform() != transform) _sceneCopy.GlobalTransform = transform;
            Rect2 copy = DevicePaintBounds.Grow(2);
            if (_sceneCopy.Rect != copy) _sceneCopy.Rect = copy;
        }
        if (_sceneCopy.Visible != painted) _sceneCopy.Visible = painted;
    }
}
