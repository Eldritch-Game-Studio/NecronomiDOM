using System;
using System.Collections.Generic;
using NecronomiDom.Css.Selectors;
using NecronomiDom.Dom;

namespace NecronomiDom.Css.Cascade;

/// <summary>
/// Dependency-aware :has() invalidation. Every relative selector of a :has() argument keeps the features that can change
/// its result (<see cref="HasDependency"/>). A mutation touching one records where it happened; the next style read
/// restyles the anchors that position can affect: ancestors for a leading descendant or child combinator, preceding
/// siblings of the element and its ancestors for a leading + or ~. Anchors are filtered by the type, id, class and
/// attribute names of the compound holding the :has().
/// Mutations are tested when they happen, because a removed or later changed element no longer shows what it matched.
/// Relations inside an argument, such as :has(:is(.a .b)), also reach anchors below the changed element; the ordinary
/// subtree invalidation covers those. Arguments without a sound bound restyle everything (StyleEngine.Invalidation.cs).
/// </summary>
public sealed partial class StyleEngine
{
    /// <summary>The compound holding a :has(), and the compounds around it when it is the subject of :is(), :where() or :not().</summary>
    private sealed record HasAnchor(CompoundSelector Compound, HasAnchor? Outer);

    /// <summary>What one relative selector of a :has() argument depends on.</summary>
    private sealed class HasDependency
    {
        internal HasDependency(HasAnchor anchor, ComplexSelector relative) { Anchor = anchor; Relative = relative; }
        internal readonly HasAnchor Anchor;
        internal readonly ComplexSelector Relative;
        internal readonly HashSet<string> Classes = new(StringComparer.OrdinalIgnoreCase);
        internal readonly HashSet<string> Attributes = new(StringComparer.OrdinalIgnoreCase);
        // AnyAttribute excludes class and style, which no pseudo-class reads.
        internal bool AnyAttribute, State, InTreeState, FormState;
        // Any element or text insertion or removal can matter, whatever the inserted or removed nodes match.
        internal bool AnyElement, AnyText;
        internal bool SiblingAnchor, AdjacentAnchor;
        /// <summary>Furthest ancestor level of a changed element at which an anchor, or its next sibling, can be.</summary>
        internal int Levels;
    }
    private readonly List<HasDependency> _hasDependencies = new();
    private readonly HashSet<SelectorList> _scannedHasLists = new();
    private readonly HashSet<(Element Element, HasDependency Dependency)> _pendingHas = new();
    private bool _hasObservesInlineStyle;

    private void RecordHasAttribute(Element element, string name, string? oldValue)
    {
        if (_hasDependencies.Count == 0 || !element.IsConnected) return;
        foreach (var dependency in _hasDependencies)
            if (HasReadsAttribute(dependency, element, name, oldValue)) AddPendingHas(element, dependency);
    }
    private static bool HasReadsAttribute(HasDependency dependency, Element element, string name, string? oldValue)
    {
        switch (name)
        {
            case ":state":
                return dependency.State || dependency.FormState && element.LocalName is "input" or "textarea" or "select" or "option";
            case "class":
                if (dependency.Attributes.Contains(name)) return true;
                if (dependency.Classes.Count == 0) return false;
                string? current = element.GetAttribute("class");
                bool changed = false;
                return ChangesClass(dependency.Classes, oldValue, current, ref changed) || ChangesClass(dependency.Classes, current, oldValue, ref changed);
            case "style":
                return dependency.Attributes.Contains(name);
            default:
                return dependency.AnyAttribute || dependency.Attributes.Contains(name);
        }
    }
    private void RecordHasStructure(Node node, Node? parent, bool removed)
    {
        if (_hasDependencies.Count == 0 || parent is not Element { IsConnected: true } element) return;
        foreach (var dependency in _hasDependencies)
            if (node is Element subtree ? HasReadsSubtree(dependency, subtree, removed) : dependency.AnyText) AddPendingHas(element, dependency);
    }
    private bool HasReadsSubtree(HasDependency dependency, Element root, bool removed)
    {
        if (dependency.AnyElement) return true;
        var compounds = dependency.Relative.Compounds;
        for (Node? node = root; node != null; node = node.NextInTreeOrder(root))
        {
            if (node is not Element element) continue;
            // A change inside the subtree now concerns its former ancestors.
            if (removed && _pendingHas.Contains((element, dependency))) return true;
            if (dependency.InTreeState && (element.PseudoState & InTreeStates) != 0) return true;
            for (int i = 0; i < compounds.Count; i++) if (MayMatch(element, compounds[i])) return true;
        }
        return false;
    }
    private void AddPendingHas(Element element, HasDependency dependency)
    {
        if (!_pendingHas.Add((element, dependency)) || _pendingHas.Count <= MaxPendingChanges) return;
        RestyleAll();
    }

    private void AddHasAnchors(Element changed, HasDependency dependency)
    {
        if (!changed.IsConnected) return;
        if (dependency.SiblingAnchor)
        {
            Element? node = changed;
            for (int level = 0; node != null && level <= dependency.Levels; node = node.ParentElement, level++)
                for (Element? sibling = node.PreviousElementSibling; sibling != null; sibling = sibling.PreviousElementSibling)
                {
                    if (MayAnchor(sibling, dependency.Anchor)) _restyleRoots.Add(SiblingScope(sibling));
                    if (dependency.AdjacentAnchor) break;
                }
            return;
        }
        // The outermost candidate's subtree holds every other one.
        Element? outermost = null, ancestor = changed.ParentElement;
        for (int level = 1; ancestor != null && level <= dependency.Levels; ancestor = ancestor.ParentElement, level++)
            if (MayAnchor(ancestor, dependency.Anchor)) outermost = ancestor;
        if (outermost != null) _restyleRoots.Add(SiblingScope(outermost));
    }
    private static bool MayAnchor(Element element, HasAnchor? anchor)
    {
        for (; anchor != null; anchor = anchor.Outer) if (!MayMatch(element, anchor.Compound)) return false;
        return true;
    }

    /// <summary>Finds every :has() of a selector list. A nested rule's list is expanded, so it repeats its parent's lists;
    /// those were scanned with the parent rule, whose anchors are at least as wide.</summary>
    private void ScanHasSelectors(SelectorList list, HasAnchor? outer = null)
    {
        if (!_scannedHasLists.Add(list)) return;
        foreach (var complex in list.Selectors)
            for (int index = 0; index < complex.Compounds.Count; index++)
            {
                var compound = complex.Compounds[index];
                HasAnchor? anchor = null;
                foreach (var simple in compound.SimpleSelectors)
                {
                    if (simple is not PseudoClassSelector pseudo) continue;
                    if (pseudo.Nth?.Of is { } of) ScanHasSelectors(of);
                    if (pseudo.Arguments == null) continue;
                    anchor ??= new HasAnchor(compound, index == complex.Compounds.Count - 1 ? outer : null);
                    if (pseudo.Name is "is" or "where" or "not") ScanHasSelectors(pseudo.Arguments, anchor);
                    else if (pseudo.Name == "has")
                        foreach (var relative in pseudo.Arguments.Selectors) AddHasDependency(relative, anchor);
                }
            }
    }
    private void AddHasDependency(ComplexSelector relative, HasAnchor anchor)
    {
        var dependency = new HasDependency(anchor, relative);
        dependency.SiblingAnchor = relative.LeadingCombinator is Combinator.AdjacentSibling or Combinator.GeneralSibling;
        dependency.AdjacentAnchor = relative.LeadingCombinator == Combinator.AdjacentSibling;
        if (!dependency.SiblingAnchor) dependency.Levels = relative.LeadingCombinator == Combinator.Child ? 1 : int.MaxValue;
        foreach (var combinator in relative.Combinators)
            switch (combinator)
            {
                case Combinator.Child:
                    if (dependency.Levels != int.MaxValue) dependency.Levels++;
                    break;
                case Combinator.Descendant:
                    dependency.Levels = int.MaxValue;
                    break;
                case Combinator.AdjacentSibling:
                    // Inserting or removing any element changes adjacency.
                    dependency.AnyElement = true;
                    dependency.AdjacentAnchor = false;
                    break;
                case Combinator.GeneralSibling:
                    dependency.AdjacentAnchor = false;
                    break;
                default:
                    _restyleAllOnChange = true;
                    break;
            }
        foreach (var compound in relative.Compounds) ScanHasCompound(dependency, compound);
        if (dependency.Attributes.Contains("style")) _hasObservesInlineStyle = _geometryStyleSensitive = true;
        _hasDependencies.Add(dependency);
    }
    private void ScanHasCompound(HasDependency dependency, CompoundSelector compound)
    {
        foreach (var simple in compound.SimpleSelectors)
            switch (simple)
            {
                case ClassSelector cls: dependency.Classes.Add(cls.ClassName); break;
                case IdSelector: dependency.Attributes.Add("id"); break;
                case AttributeSelector attribute: dependency.Attributes.Add(attribute.Name); break;
                case TypeSelector or UniversalSelector or InvalidSelector: break;
                case PseudoClassSelector pseudo: ScanHasPseudoClass(dependency, pseudo); break;
                default: _restyleAllOnChange = true; break;
            }
    }
    private void ScanHasPseudoClass(HasDependency dependency, PseudoClassSelector pseudo)
    {
        switch (pseudo.Name)
        {
            case "is": case "where": case "not":
                if (pseudo.Arguments != null) ScanHasArguments(dependency, pseudo.Arguments, sibling: false);
                break;
            case "nth-child": case "nth-last-child":
                dependency.AnyElement = true;
                if (pseudo.Nth?.Of is { } of) ScanHasArguments(dependency, of, sibling: true);
                break;
            case "first-child": case "last-child": case "only-child": case "first-of-type": case "last-of-type":
            case "only-of-type": case "nth-of-type": case "nth-last-of-type":
                dependency.AnyElement = true;
                break;
            case "empty":
                dependency.AnyElement = dependency.AnyText = true;
                break;
            case "root": case "scope": case "visited":
                break;
            case "hover": case "active": case "focus-within":
                // The state is held by the element or any descendant of it.
                dependency.State = dependency.InTreeState = true;
                dependency.Levels = int.MaxValue;
                break;
            case "focus": case "focus-visible": case "modal": case "popover-open": case "defined": case "state":
                dependency.State = true;
                break;
            case "link": case "any-link":
                dependency.Attributes.Add("href");
                break;
            case "lang":
                dependency.Attributes.Add("lang");
                dependency.Levels = int.MaxValue;
                break;
            case "dir":
                _directionSensitive = true;
                goto case "checked";
            // Values, options, fieldsets and legends: any attribute, control state or child change around the control.
            case "enabled": case "disabled": case "checked": case "placeholder-shown": case "read-write": case "read-only":
            case "in-range": case "out-of-range":
                dependency.AnyAttribute = dependency.FormState = dependency.AnyElement = dependency.AnyText = true;
                dependency.Levels = int.MaxValue;
                break;
            default:
                _restyleAllOnChange = true;
                break;
        }
    }
    private void ScanHasArguments(HasDependency dependency, SelectorList list, bool sibling)
    {
        bool relational = sibling;
        foreach (var complex in list.Selectors)
        {
            relational |= complex.Compounds.Count > 1;
            foreach (var combinator in complex.Combinators)
                if (combinator is Combinator.AdjacentSibling or Combinator.GeneralSibling) dependency.AnyElement = true;
            foreach (var compound in complex.Compounds) ScanHasCompound(dependency, compound);
        }
        if (!relational) return;
        // The changed element can decide a match elsewhere in its subtree or among its siblings, below or beside anchors
        // that are not its ancestors: ordinary invalidation must treat these features like any other relation.
        dependency.Levels = int.MaxValue;
        if (sibling) _siblingSensitive = true;
        ScanSelectors(list, nested: true);
    }
}
