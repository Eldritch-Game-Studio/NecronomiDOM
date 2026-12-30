using System;
using System.Collections.Generic;
using NecronomiDom.Css.Om;
using NecronomiDom.Css.Syntax;
using NecronomiDom.Css.Values;
using NecronomiDom.Dom;

namespace NecronomiDom.Css.Cascade;

public sealed partial class StyleEngine
{
    private bool _geometryStyleSensitive;

    // These affect used geometry/paint, not inherited font/color/custom values. Layout still runs normally:
    // descendant percentages resolve against the new boxes, and em values keep the unchanged inherited font.
    private static bool GeometryProperty(string name) => name is "left" or "right" or "top" or "bottom" or
        "width" or "height" or "translate" or "rotate" or "scale" or "transform" or "transform-origin" or "opacity" or "display" or
        "clip-path" or "background-color";

    private static bool HasInlineGeometry(Element element)
    {
        if (element is not HTMLElement html) return false;
        var declarations = html.Style.Declarations;
        for (int i = 0; i < declarations.Count; i++)
            if (GeometryProperty(declarations[i].Name)) return true;
        return false;
    }

    private static bool InlineGeometryOnly(Element element)
    {
        if (element is not HTMLElement html) return false;
        var declarations = html.Style.Declarations;
        for (int i = 0; i < declarations.Count; i++)
            if (!GeometryProperty(declarations[i].Name)) return false;
        return true;
    }

    // Container dimensions participate in descendants' computed cq* values, not just their used boxes.
    private static bool DefinesQueryContainer(Entry entry) =>
        entry.Values.TryGetValue("container-type", out var value) &&
        value is not CssKeywordValue { Value: "normal" };

    private static bool InlineGeometryOnlyChange(Entry entry)
    {
        // Preserve the existing own-entry invalidation for added/removed geometry declarations,
        // including a previously empty inline style. Scalar refresh still requires matching snapshots.
        if (entry.InlineGeometryOnly && InlineGeometryOnly(entry.Element)) return true;
        if (entry.Element is not HTMLElement html || entry.GeometryInline == null) return false;
        var current = html.Style.Declarations;
        if (current.Count != entry.GeometryInline.Count) return false;
        for (int i = 0; i < current.Count; i++)
        {
            var before = entry.GeometryInline[i].Declaration;
            var after = current[i];
            if (before.Name != after.Name || before.Important != after.Important) return false;
            if (!ReferenceEquals(before.Value, after.Value) && !GeometryProperty(after.Name)) return false;
        }
        return true;
    }

    private bool TryInvalidateInlineGeometry(Element element)
    {
        if (_geometryStyleSensitive || ValueContext != null || ContainerEnvironment != null ||
            !_entries.TryGetValue(element, out var entries) || entries.Normal == null ||
            DefinesQueryContainer(entries.Normal) || !InlineGeometryOnlyChange(entries.Normal) ||
            !InlineDisplayUnchanged(entries.Normal) || DescendantDependsOnGeometry(element)) return false;
        bool canRefresh = entries.Normal.Generation == _generation || entries.Normal.GeometryRefreshGeneration == _generation;
        var compositor = InlineCompositorOnlyChange(entries.Normal);
        // An originating element is the inheritance parent of its own generated pseudos.
        // Their paint must also update when they explicitly inherit opacity.
        foreach (var pseudo in entries.Pseudos.Values)
            if (pseudo.ReadsParentGeometry) compositor = InlineCompositorKind.None;
        // Inherited paint can already require a full compute. Geometry still cannot change
        // matched selectors here, so retain any valid rule collection for that fallback.
        entries.MarkStale(reuseRules: true, generation: _generation);
        if (canRefresh) entries.Normal.GeometryRefreshGeneration = _generation;
        entries.Normal.InlineOpacityChanged = canRefresh && compositor == InlineCompositorKind.Opacity;
        entries.Normal.InlineTransformChanged = canRefresh && compositor == InlineCompositorKind.Transform;
        entries.Normal.InlinePolygonPaintChanged = canRefresh && compositor == InlineCompositorKind.PolygonPaint;
        entries.Normal.InlinePositionChanged = canRefresh && compositor == InlineCompositorKind.AbsolutePosition;
        return true;
    }

    // A changed display declaration changes descendants' computed blockification, not just used boxes.
    // Keep scalar animation fast when an unchanged inline display accompanies width/opacity/etc.
    private static bool InlineDisplayUnchanged(Entry entry)
    {
        CssDeclaration? before = null, after = null;
        if (entry.GeometryInline != null)
            for (int i = 0; i < entry.GeometryInline.Count; i++)
                if (entry.GeometryInline[i].Declaration.Name == "display") { before = entry.GeometryInline[i].Declaration; break; }
        var current = ((HTMLElement)entry.Element).Style.Declarations;
        for (int i = 0; i < current.Count; i++)
            if (current[i].Name == "display") { after = current[i]; break; }
        return ReferenceEquals(before?.Value, after?.Value) && before?.Important == after?.Important;
    }

    private bool DescendantDependsOnGeometry(Node node)
    {
        for (Node? child = node.FirstChild; child != null; child = child.NextSibling)
        {
            if (child is Element element && _entries.TryGetValue(element, out var entries))
            {
                if (entries.Normal is { } normal && (normal.ReadsParentGeometry || DefinesQueryContainer(normal))) return true;
                foreach (var pseudo in entries.Pseudos.Values)
                    if (pseudo.ReadsParentGeometry) return true;
            }
            if (DescendantDependsOnGeometry(child)) return true;
        }
        return false;
    }

    private void ScanGeometryRule(CSSRule rule)
    {
        if (_geometryStyleSensitive) return;
        if (rule is CSSContainerRule or CSSPropertyRule) { _geometryStyleSensitive = true; return; }
        var declarations = rule switch
        {
            CSSStyleRule style => style.Style.Declarations,
            CSSNestedDeclarations nested => nested.Style.Declarations,
            _ => null
        };
        if (declarations == null) return;
        for (int i = 0; i < declarations.Count; i++)
            if (ReadsAttribute(declarations[i].Value)) { _geometryStyleSensitive = true; return; }
    }

    private static bool InlineReadsAttribute(Node node)
    {
        if (node is not HTMLElement { Style.Declarations: var declarations }) return false;
        for (int i = 0; i < declarations.Count; i++) if (ReadsAttribute(declarations[i].Value)) return true;
        return false;
    }
    private static bool ReadsAttribute(CssValue value)
    {
        switch (value)
        {
            case CssUnparsedValue unparsed: return ReadsAttribute(unparsed.Tokens);
            case CssPendingSubstitutionValue pending: return ReadsAttribute(pending.Tokens);
            case CssFunctionValue function:
                return function.Name.Equals("attr", StringComparison.OrdinalIgnoreCase) ||
                    function.Arguments != null && ReadsAttribute(function.Arguments);
            case CssBlockValue { Content: { } content }: return ReadsAttribute(content);
            case CssListValue list:
                for (int i = 0; i < list.Items.Count; i++) if (ReadsAttribute(list.Items[i])) return true;
                return false;
            case CssKeywordValue or CssNumberValue or CssDimensionValue or CssPercentageValue or CssStringValue or CssUrlValue:
                return false;
            // Other value families (colors, images, math) may embed attr(). Scan only when sheets change.
            default: return value.Serialize().Contains("attr(", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool ReadsAttribute(IReadOnlyList<ComponentValue> tokens)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] is FunctionValue function && (function.Name.Equals("attr", StringComparison.OrdinalIgnoreCase) ||
                ReadsAttribute(function.Arguments))) return true;
            if (tokens[i] is SimpleBlock block && ReadsAttribute(block.Value)) return true;
        }
        return false;
    }
}
