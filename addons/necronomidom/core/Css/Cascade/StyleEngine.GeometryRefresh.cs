using System;
using System.Collections.Generic;
using NecronomiDom.Css.Om;
using NecronomiDom.Css.TypedOm;
using NecronomiDom.Css.Values;
using NecronomiDom.Css.Values.Colors;
using NecronomiDom.Dom;

namespace NecronomiDom.Css.Cascade;

public sealed partial class StyleEngine
{
    private readonly record struct GeometryInlineValue(CssDeclaration Declaration, bool Won, long Revision)
    {
        internal GeometryInlineValue(CssDeclaration declaration, bool won)
            : this(declaration, won, ValueRevision(declaration.Value)) { }
        internal bool Matches(CssValue value) =>
            ReferenceEquals(value, Declaration.Value) && Revision == ValueRevision(value);
        private static long ValueRevision(CssValue value) => value switch
        {
            TypedTransformSlot transform => transform.Revision,
            TypedPolygonSlot polygon => polygon.Revision,
            _ => 0
        };
    }
    internal long GeometryRefreshCount { get; private set; }


    private static void CaptureGeometryInline(Entry entry, Dictionary<string, List<Candidate>> groups)
    {
        entry.GeometryInline?.Clear();
        if (entry.Pseudo != null || entry.Element is not HTMLElement html || html.Style.Length == 0 ||
            !entry.InlineGeometryOnly && !HasInlineGeometry(entry.Element)) return;
        entry.GeometryInline ??= new();
        foreach (var declaration in html.Style.Declarations)
        {
            bool won = groups.TryGetValue(declaration.Name, out var candidates) &&
                ReferenceEquals(Winner(candidates), declaration.Value);
            entry.GeometryInline.Add(new(declaration, won));
        }
    }

    /// <summary>Consumes a winning numeric inline-opacity-only change whose existing invalidation
    /// guards prove that no other computed style depends on it. A painter must still retain the
    /// actual opacity group and rebuild for transition or stacking-context changes.</summary>
    public bool TryConsumeInlineOpacityChange(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (!_entries.TryGetValue(element, out var entries) || entries.Normal is not { } entry) return false;
        Refresh(entry);
        if (!entry.InlineOpacityChanged) return false;
        entry.InlineOpacityChanged = false;
        return true;
    }
    /// <summary>Consumes a guarded independent inline transform delta; the layout still admits only an existing carrier.</summary>
    public bool TryConsumeInlineTransformChange(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (!_entries.TryGetValue(element, out var entries) || entries.Normal is not { } entry) return false;
        EnsureSources();
        if (_pendingChanges.Count != 0) FlushChanges();
        if (entry.InlineTransformChanged && entry.GeometryRefreshGeneration == _generation && TryDeferTransform(entry)) { entry.InlineTransformChanged = false; return true; }
        Refresh(entry);
        if (!entry.InlineTransformChanged) return false;
        entry.InlineTransformChanged = false;
        return true;
    }
    // A moving element's style is read far less often than it moves. The entry stays stale, so any read
    // brings the computed value up to date; until then the layout takes the transform from the declaration.
    private static bool TryDeferTransform(Entry entry)
    {
        if (entry.Refreshing || entry.GeometryInline == null || !entry.Element.IsConnected ||
            !Absent(entry, "translate") || !Absent(entry, "rotate") || !Absent(entry, "scale") ||
            entry.Values.GetValueOrDefault("transform-box") is CssKeywordValue { Value: "content-box" or "fill-box" }) return false;
        var current = ((HTMLElement)entry.Element).Style.Declarations;
        int changed = -1;
        for (int i = 0; i < current.Count; i++)
        {
            if (entry.GeometryInline[i].Matches(current[i].Value)) continue;
            if (changed >= 0 || current[i].Name != "transform" || current[i].Value is not TypedTransformSlot) return false;
            changed = i;
        }
        if (changed < 0) return false;
        entry.GeometryInline[changed] = new(current[changed], true);
        entry.DeferredTransform = (TypedTransformSlot)current[changed].Value;
        return true;
        static bool Absent(Entry entry, string property) =>
            entry.Values.GetValueOrDefault(property) is null or CssKeywordValue { Value: "none" };
    }

    /// <summary>The transform and computed origin of an element whose last consumed change no style read has resolved yet.</summary>
    internal bool TryGetDeferredTransform(Element element, out CSSTransformValue transform, out CssValue? origin)
    {
        transform = default; origin = null;
        if (!_entries.TryGetValue(element, out var entries) || entries.Normal is not { DeferredTransform: { } slot } entry) return false;
        transform = slot.Current; origin = entry.Values.GetValueOrDefault("transform-origin");
        return origin != null;
    }

    /// <summary>Consumes a guarded paint-only clip/background delta. Layout must still admit the
    /// existing leaf polygon topology, and the painter must reject transitions or incompatible carriers.</summary>
    public bool TryConsumeInlinePolygonPaintChange(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (!_entries.TryGetValue(element, out var entries) || entries.Normal is not { } entry) return false;
        Refresh(entry);
        if (!entry.InlinePolygonPaintChanged) return false;
        entry.InlinePolygonPaintChanged = false;
        return true;
    }

    /// <summary>Consumes an independent numeric inset delta. Layout must still prove that the
    /// existing absolute subtree changes position only, not size, flow or containing-block topology.</summary>
    public bool TryConsumeInlinePositionChange(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (!_entries.TryGetValue(element, out var entries) || entries.Normal is not { } entry) return false;
        Refresh(entry);
        if (!entry.InlinePositionChanged) return false;
        entry.InlinePositionChanged = false;
        return true;
    }

    private enum InlineCompositorKind { None, Opacity, Transform, PolygonPaint, AbsolutePosition }

    private static InlineCompositorKind InlineCompositorOnlyChange(Entry entry)
    {
        if (entry.Element is not HTMLElement html || entry.GeometryInline == null) return InlineCompositorKind.None;
        var current = html.Style.Declarations;
        if (current.Count != entry.GeometryInline.Count) return InlineCompositorKind.None;
        var kind = InlineCompositorKind.None;
        for (int i = 0; i < current.Count; i++)
        {
            var previous = entry.GeometryInline[i];
            var next = current[i];
            if (next.Name != previous.Declaration.Name || next.Important != previous.Declaration.Important) return InlineCompositorKind.None;
            if (previous.Matches(next.Value)) continue;
            var property = TransformProperty(next.Name) ? InlineCompositorKind.Transform :
                next.Name == "opacity" ? InlineCompositorKind.Opacity :
                next.Name is "clip-path" or "background-color" ? InlineCompositorKind.PolygonPaint :
                next.Name is "left" or "right" or "top" or "bottom" ? InlineCompositorKind.AbsolutePosition : InlineCompositorKind.None;
            if (property == InlineCompositorKind.None || kind != InlineCompositorKind.None && kind != property ||
                !previous.Won || !StableInlineValue(next.Value) || !IndependentGeometry(next.Name, next.Value))
                return InlineCompositorKind.None;
            kind = property;
        }
        return kind;
    }

    // Only a previously winning inline declaration at the identical cascade priority
    // can bypass rule collection. Add/remove/reorder, importance, inheritance, variables,
    // relative units and context-sensitive values use the full existing cascade.
    private bool TryRefreshGeometry(Entry entry)
    {
        var current = ((HTMLElement)entry.Element).Style.Declarations;
        if (entry.GeometryInline == null || current.Count != entry.GeometryInline.Count) return false;
        for (int i = 0; i < current.Count; i++)
        {
            var prior = entry.GeometryInline[i];
            var next = current[i];
            if (next.Name != prior.Declaration.Name || next.Important != prior.Declaration.Important) return false;
            if (prior.Matches(next.Value)) continue;
            if (!prior.Won || !StableInlineValue(next.Value) || !IndependentGeometry(next.Name, next.Value))
                return false;
        }
        bool rtl = entry.Values.GetValueOrDefault("direction") is CssKeywordValue { Value: "rtl" };
        for (int i = 0; i < current.Count; i++)
        {
            var next = current[i];
            if (entry.GeometryInline[i].Matches(next.Value) &&
                (entry.DeferredTransform == null || !ReferenceEquals(entry.DeferredTransform, next.Value))) continue;
            var computed = ComputedValueResolver.Resolve(next.Name, next.Value, default);
            ReplaceGeometryValue(entry, next.Name, computed);
            // The existing cascade exposes physical and logical longhands together.
            string? alias = next.Name switch
            {
                "width" => "inline-size", "height" => "block-size",
                "top" => "inset-block-start", "bottom" => "inset-block-end",
                "left" => rtl ? "inset-inline-end" : "inset-inline-start",
                "right" => rtl ? "inset-inline-start" : "inset-inline-end",
                _ => null
            };
            if (alias != null) ReplaceGeometryValue(entry, alias, computed);
            entry.GeometryInline[i] = new(next, true);
        }
        entry.DeferredTransform = null;
        // CSSOM resolves these against this element's definite width/height even
        // though their computed (Typed OM) values have not changed.
        if (!entry.DeclarationStale)
            foreach (string property in GeometryResolvedProperties)
                if (entry.Values.TryGetValue(property, out var value))
                    entry.Declaration.ReplaceComputedValue(property, ResolvedValue(entry, property, value));
        GeometryRefreshCount++;
        return true;
    }

    private static readonly string[] GeometryResolvedProperties = { "transform", "transform-origin", "perspective-origin" };

    private static void ReplaceGeometryValue(Entry entry, string name, CssValue value)
    {
        entry.Values[name] = value;
        // A stale view rebuilds every slot on its next read; a current one takes just this value.
        if (!entry.DeclarationStale) entry.Declaration.ReplaceComputedValue(name, value);
        if (entry.ComputedDeclaration != null && !entry.ComputedDeclarationStale) entry.ComputedDeclaration.ReplaceComputedValue(name, value);
    }

    private static bool StableInlineValue(CssValue value)
    {
        if (value is TypedTransformSlot typed) return typed.IsIndependentGeometry;
        if (value is TypedPolygonSlot) return true;
        if (IndependentColor(value)) return true;
        if (value is CssKeywordValue || value.GetType() == typeof(CssNumberValue) ||
            value.GetType() == typeof(CssIntegerValue) || value.GetType() == typeof(CssPercentageValue)) return true;
        if (value.GetType() == typeof(CssDimensionValue)) return value is CssDimensionValue { Unit: "px" or "deg" };
        if (value.GetType() == typeof(CssListValue) && value is CssListValue list)
        {
            foreach (var item in list.Items) if (!StableInlineValue(item)) return false;
            return true;
        }
        // Parsed transform functions carry CssValueParser.CanonicalFunction names (translateX, scaleY, skewX ...).
        return value is CssFunctionValue function && function.Name is
            ("matrix" or "translate" or "translateX" or "translateY" or "rotate" or "scale" or "scaleX" or "scaleY"
                or "skew" or "skewX" or "skewY" or "polygon")
            && function.Arguments != null && StableInlineValue(function.Arguments);
    }
    private static bool TransformProperty(string property) =>
        property is "translate" or "rotate" or "scale" or "transform" or "transform-origin";

    // Named/system/current colors and relative-color functions retain their normal context resolution.
    // Literal rgb()/color() also retain a specified-function AST; only its context-free channels qualify.
    private static bool IndependentColor(CssValue value) =>
        value is CssAbsoluteColorValue { Keyword: null, SpecifiedFunction: null or { Origin: null, ContainsMath: false } };

    private static bool IndependentGeometry(string property, CssValue value)
    {
        if (property == "background-color") return IndependentColor(value);
        if (property == "clip-path")
            return value is TypedPolygonSlot ||
                value is CssFunctionValue { Name: "polygon", Arguments: { } points } && StableInlineValue(points);
        // The guarded transform subset contains no inherited or external unit bases.
        if (TransformProperty(property)) return StableInlineValue(value);
        if (property is not ("left" or "right" or "top" or "bottom" or "width" or "height" or "opacity" or "rotate")) return false;
        return value.GetType() == typeof(CssNumberValue) || value.GetType() == typeof(CssIntegerValue) ||
            value.GetType() == typeof(CssPercentageValue) ||
            value.GetType() == typeof(CssDimensionValue) && value is CssDimensionValue { Unit: "px" or "deg" } ||
            value is CssKeywordValue { Value: "auto" or "none" };
    }
}
