using System;
using System.Collections.Generic;
using NecronomiDom.Dom;
using NecronomiDom.Paint;

namespace NecronomiDom.Layout;

public sealed partial class FlowLayout
{
    private readonly Dictionary<Element, LayoutHitClip?> _descendantClips = new();
    private readonly Dictionary<Element, Affine2D> _worldTransforms = new();
    // Only pointer queries read clips, so moved boxes rebuild theirs together at the next one.
    private readonly List<int> _staleClips = new();
    private bool[] _staleClipMarks = Array.Empty<bool>();
    private void MoveHitGeometryAt(int index)
    {
        var box = _result.Boxes[index];
        if (box.UsedGeometry is not { } geometry) return;
        var ancestorTransform = Affine2D.Identity;
        for (var parent = box.Element.ParentElement; parent != null; parent = parent.ParentElement)
            if (_worldTransforms.TryGetValue(parent, out ancestorTransform)) break;
            else ancestorTransform = Affine2D.Identity;
        var worldTransform = geometry.Transform.Matrix == Affine2D.Identity
            ? ancestorTransform : Affine2D.Compose(ancestorTransform, geometry.Transform.Matrix);
        _worldTransforms[box.Element] = worldTransform;
        bool moved = worldTransform != Affine2D.Identity;
        box.HitTransform = moved ? LayoutHitTransform.From(worldTransform) : null;
        box.VisualBounds = moved ? worldTransform.TransformBounds(box.Bounds) : box.Bounds;
        box.StaleClip = this;
        if (_staleClipMarks.Length < _result.Boxes.Count) Array.Resize(ref _staleClipMarks, _result.Boxes.Count);
        if (!_staleClipMarks[index]) { _staleClipMarks[index] = true; _staleClips.Add(index); }
    }
    internal void CompleteStaleClips()
    {
        if (_staleClips.Count == 0) return;
        // Paint order, as in the full pass: a box links to its ancestors' refreshed clips.
        _staleClips.Sort();
        foreach (int index in _staleClips) { _staleClipMarks[index] = false; CompleteHitGeometryAt(index); }
        _staleClips.Clear();
    }
    private void CompleteHitGeometry(Element? changedRoot = null)
    {
        if (changedRoot != null) CompleteStaleClips();
        if (changedRoot == null) { _descendantClips.Clear(); _worldTransforms.Clear(); }
        for (int i = 0; i < _result.Boxes.Count; i++)
        {
            // Retained changes preserve unchanged ancestor links as inputs.
            if (changedRoot == null || changedRoot.Contains(_result.Boxes[i].Element)) CompleteHitGeometryAt(i);
        }
    }
    private void CompleteHitGeometryAt(int index)
    {
        var box = _result.Boxes[index];
        box.StaleClip = null;
        if (box.UsedGeometry is not { } geometry) return;
        LayoutHitClip? inherited = null;
        var ancestorTransform = Affine2D.Identity;
        for (var parent = box.Element.ParentElement; parent != null; parent = parent.ParentElement)
            if (_descendantClips.TryGetValue(parent, out inherited))
            { ancestorTransform = _worldTransforms[parent]; break; }
        var worldTransform = geometry.Transform.Matrix == Affine2D.Identity
            ? ancestorTransform : Affine2D.Compose(ancestorTransform, geometry.Transform.Matrix);
        _worldTransforms[box.Element] = worldTransform;
        LayoutHitTransform? hitTransform = worldTransform == Affine2D.Identity ? null : LayoutHitTransform.From(worldTransform);
        if (geometry.Mode == PositionedMode.Absolute) inherited = inherited?.ForAbsolute(geometry.ContainingElement);
        LayoutHitClip? own = geometry.Polygon == null ? inherited : new LayoutHitClip(inherited,
            box.Element, box.Bounds, geometry.Polygon, 0, false, transform: hitTransform);
        // The element's rounded border edge limits its own hit area, not overflowing children.
        // Descendants inherit the padding-edge overflow clip separately below.
        var self = HasCorners(geometry.BorderRadii)
            ? new LayoutHitClip(own, box.Element, box.Bounds, null, 0, false, corners: geometry.BorderRadii, transform: hitTransform) : own;
        var visualBounds = hitTransform == null ? box.Bounds : worldTransform.TransformBounds(box.Bounds);
        if (!SameHitGeometry(box, self, hitTransform, visualBounds))
        { box.HitClip = self; box.HitTransform = hitTransform; box.VisualBounds = visualBounds; }
        var context = geometry.Context;
        _descendantClips[box.Element] = context.ClipsX || context.ClipsY
            ? new LayoutHitClip(own, box.Element, context.ClipBounds, null, context.ClipRadius, true, context.ClipsX, context.ClipsY,
                corners: EllipticalOverflow(context) ? context.ClipRadii : null, transform: hitTransform)
            : own;
    }
    internal static bool SameHitGeometry(LayoutBox box, LayoutHitClip? clip, in LayoutHitTransform? transform, in Rect visualBounds)
    {
        // The cached inverse is a value type. Keep transformed records on their original rebuild path.
        if (!ReferenceEquals(box.HitClip, clip) || box.HitTransform.HasValue || transform.HasValue) return false;
        Rect current = box.VisualBounds;
        return Same(current.X, visualBounds.X) && Same(current.Y, visualBounds.Y)
            && Same(current.Width, visualBounds.Width) && Same(current.Height, visualBounds.Height);
        static bool Same(double first, double second) =>
            BitConverter.DoubleToInt64Bits(first) == BitConverter.DoubleToInt64Bits(second);
    }
}
