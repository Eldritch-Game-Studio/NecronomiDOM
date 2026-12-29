#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NecronomiDom.Dom;
using NecronomiDom.Layout;
using NecronomiDom.Paint;

namespace NecronomiDom.Runtime;

public partial class DocumentHost
{
    private readonly HashSet<Element> _inlineStyleChanges = new();
    private readonly List<(Element Element, int Ordinal, double Alpha)> _inlineOpacityUpdates = new();
    private readonly List<(Element Element, int Ordinal, UsedBoxTransform Transform)> _inlineTransformUpdates = new();
    private readonly List<LeafPolygonPaintUpdate> _inlinePolygonPaintUpdates = new();
    private readonly List<AbsolutePositionUpdate> _inlinePositionUpdates = new();
    private readonly HashSet<Element> _numericTextChanges = new();
    private readonly List<NumericTextUpdate> _numericTextUpdates = new();
    // Elements seen since the last layout without a scale transition; only a restyle, which lays out, can add one.
    private readonly HashSet<Element> _untransitionedTransforms = new();
    public int GeometryRevision { get; private set; }

    private bool TryUpdateInlineCompositor()
    {
        if (_invalidation!.StyleSheetsChanged() || Styles.Media.Width != Size.X || Styles.Media.Height != Size.Y)
            return false;
        _inlineOpacityUpdates.Clear(); _inlineTransformUpdates.Clear(); _inlinePolygonPaintUpdates.Clear();
        _inlinePositionUpdates.Clear();
        _numericTextUpdates.Clear();
        try
        {
            foreach (var element in _numericTextChanges)
            {
                if (!_layout!.TryPrepareNumericTextUpdate(element, out var update)) return false;
                _numericTextUpdates.Add(update);
            }
            foreach (var element in _inlineStyleChanges)
            {
                if (!element.IsConnected) return false;
                if (Styles.TryConsumeInlineTransformChange(element))
                {
                    if (!_untransitionedTransforms.Contains(element))
                    {
                        var target = ScaleTransitionStyle.Resolve(Styles.GetComputedValues(element));
                        if (target.Enabled && (target.Duration > 0 || target.Delay > 0)) return false;
                        _untransitionedTransforms.Add(element);
                    }
                    if (_scaleController.Contains(element) || !_layout!.TryPrepareTransformUpdate(element, out int ordinal, out var transform)) return false;
                    _inlineTransformUpdates.Add((element, ordinal, transform));
                    continue;
                }
                if (Styles.TryConsumeInlinePositionChange(element))
                {
                    if (!_layout!.TryPrepareAbsolutePositionUpdate(element, out var update)) return false;
                    _inlinePositionUpdates.Add(update);
                    continue;
                }
                if (Styles.TryConsumeInlinePolygonPaintChange(element))
                {
                    var target = BackgroundColorTransitionStyle.Resolve(Styles.GetComputedStyle(element));
                    if (_backgroundColorController.TryGetBackgroundColor(element, out _) ||
                        target.Enabled && (target.Duration > 0 || target.Delay > 0) ||
                        !_layout!.TryPreparePolygonPaintUpdate(element, out var update)) return false;
                    _inlinePolygonPaintUpdates.Add(update);
                    continue;
                }
                if (!Styles.TryConsumeInlineOpacityChange(element)) return false;
                var style = Styles.GetComputedStyle(element);
                var opacity = OpacityTransitionStyle.Resolve(style);
                if (_opacityController.TryGetOpacity(element, out _) ||
                    opacity.Enabled && (opacity.Duration > 0 || opacity.Delay > 0)) return false;
                int group = -1;
                foreach (var binding in _opacityGroups)
                    if (ReferenceEquals(binding.Element, element)) { group = binding.Ordinal; break; }
                if (group < 0) return false;
                if (opacity.Opacity >= 1)
                {
                    bool independentPhase = false;
                    foreach (var box in DisplayList.Boxes)
                        if (ReferenceEquals(box.Element, element))
                        {
                            independentPhase = BoxTransformResolver.Resolve(Styles.GetComputedValues(element), box.Bounds)
                                .EstablishesContainingBlock || style.GetPropertyValue("position") != "static" ||
                                style.GetPropertyValue("clip-path") != "none";
                            break;
                        }
                    if (!independentPhase) return false;
                }
                _inlineOpacityUpdates.Add((element, group, opacity.Opacity));
            }
            // Prepared leaf paint uses the old absolute bounds. A mixed position/leaf-paint
            // transaction retains the full path rather than apply a stale prepared carrier.
            if (_inlinePositionUpdates.Count != 0 && _inlinePolygonPaintUpdates.Count != 0) return false;
            if (_inlinePolygonPaintUpdates.Count != 0 || _inlinePositionUpdates.Count != 0 || _numericTextUpdates.Count != 0)
            {
                // Text-control selection/caret runs are a separate projection of the layout list.
                // Keep their existing full update path rather than overwrite that borrowed paint.
                foreach (var run in DisplayList.Runs)
                    if (run is TextRun { TextControl: not null } or
                        TextEffectsRun { Text: { TextControl: not null } }) return false;
            }
            bool textChanged = _layout!.ApplyNumericTextUpdates(CollectionsMarshal.AsSpan(_numericTextUpdates));
            if (_inlineTransformUpdates.Count != 0) _layout!.ApplyTransformUpdates(_inlineTransformUpdates);
            bool positionChanged = _inlinePositionUpdates.Count != 0 &&
                _layout!.ApplyAbsolutePositionUpdates(CollectionsMarshal.AsSpan(_inlinePositionUpdates));
            bool clipChanged = false;
            if (_inlinePolygonPaintUpdates.Count != 0)
            {
                clipChanged = _layout!.ApplyPolygonPaintUpdates(CollectionsMarshal.AsSpan(_inlinePolygonPaintUpdates));
                // Validate every native binding before touching it. An incompatible retained
                // carrier falls back to the complete layout/paint path in this same call.
                if (!_paint.TryUpdateRetained(DisplayList, _shaper!, _images!)) return false;
                foreach (var update in _inlinePolygonPaintUpdates)
                    _backgroundColorBefore[update.Element] = update.Fill.Color;
            }
            else if (_inlinePositionUpdates.Count != 0 || textChanged || _inlineTransformUpdates.Count > 1)
            {
                // Each UpdateTransform refits all isolation targets; batch multiple changes into one fit.
                if (!_paint.TryUpdateRetained(DisplayList, _shaper!, _images!)) return false;
            }
            else
                foreach (var update in _inlineTransformUpdates)
                    _paint.UpdateTransform(update.Ordinal, update.Transform.Matrix);
            foreach (var update in _inlineOpacityUpdates)
            {
                _paint.UpdateOpacity(update.Ordinal, (float)update.Alpha);
                _opacityBefore[update.Element] = update.Alpha;
            }
            if (_inlineTransformUpdates.Count != 0 || clipChanged || positionChanged || textChanged)
            {
                GeometryRevision++;
                if (clipChanged || positionChanged || textChanged) _documentInput!.UpdateGeometry(DisplayList, Size.X, Size.Y);
                else _documentInput!.UpdateMovedGeometry(DisplayList, _layout!.MovedBoxes);
            }
            if (textChanged) _shaper!.BeginRetainedTextPass(DisplayList);
            return true;
        }
        finally
        {
            _inlineOpacityUpdates.Clear(); _inlineTransformUpdates.Clear(); _inlinePolygonPaintUpdates.Clear();
            _inlinePositionUpdates.Clear();
            _numericTextUpdates.Clear();
        }
    }
}
