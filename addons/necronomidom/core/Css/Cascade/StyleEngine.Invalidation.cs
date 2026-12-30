using System;
using System.Collections.Generic;
using NecronomiDom.Css.Om;
using NecronomiDom.Css.Selectors;
using NecronomiDom.Dom;

namespace NecronomiDom.Css.Cascade
{
    /// <summary>
    /// Subtree style invalidation. A computed style depends only on the element's own attributes and state, its
    /// ancestors and the root, so a DOM change restyles one subtree instead of the whole document: the changed element,
    /// widened to its parent for sibling-dependent selectors, to the owning select for option selectedness, to the nearest
    /// dir=auto/bdi ancestor for :dir(), and to the outermost ancestor whose :hover/:active/:focus-within compound it can
    /// match. :has() arguments restyle the anchors a change can affect (StyleEngine.HasInvalidation.cs). Selector features
    /// without a sound subtree bound (form-owner validity/default, unknown pseudo-classes) and shadow trees restyle
    /// everything; an inline style change is exempt from the former unless a :has() argument reads the style attribute.
    /// Changes are recorded as they happen and resolved at the next style read, against the then-current selectors.
    /// A change whose restyle region already lies inside a pending inserted or child-changed ancestor's region is absorbed
    /// when recorded (see <see cref="Absorbed"/>), so a batch built under one parent stays one subtree restyle.
    /// </summary>
    public sealed partial class StyleEngine
    {
        private enum ChangeKind : byte { Element, Class, Inert, InlineStyle, State, Children, Inserted, Removed }
        private readonly record struct PendingChange(Node Node, Node? OldParent, ChangeKind Kind);
        private const ElementPseudoState InTreeStates = ElementPseudoState.Hover | ElementPseudoState.Active | ElementPseudoState.Focus;
        private readonly List<PendingChange> _pendingChanges = new();
        private readonly HashSet<Element> _pendingChildren = new(), _pendingInserted = new();
        private readonly HashSet<Element> _restyleRoots = new();
        private readonly List<SheetSource> _previousSources = new();
        private readonly List<CompoundSelector> _inTreeCompounds = new();
        private bool _hasShadowTrees, _restyleAllOnChange, _siblingSensitive, _inTreeUnbounded, _directionSensitive;
        private bool _invalidationFeaturesDirty, _classAttributeSensitive, _inertAttributeSensitive;
        // Classes some selector tests on an element other than the one it matches (ancestor, sibling, argument, scope or
        // nesting context). Changing only other classes can change the element's own rules, never another element's.
        private readonly HashSet<string> _nonSubjectClasses = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Distinct change roots a reader has not drained yet; a larger backlog collapses into one full restyle.
        /// This bounds bookkeeping, not correctness: changes nested in a pending subtree are absorbed before they count.</summary>
        private const int MaxPendingChanges = 1024;

        private void RecordChange(Node node, ChangeKind kind, Node? oldParent = null)
        {
            // Detached trees hold no current styles that matter; their elements restyle when inserted.
            if (!(oldParent ?? node).IsConnected) return;
            // Repeated writes to one element (style animation, typed OM) record once and stay allocation-free.
            if (_pendingChanges.Count > 0 && _pendingChanges[^1] == new PendingChange(node, oldParent, kind)) return;
            if (node is Element element && Absorbed(element, kind)) return;
            if (_pendingChanges.Count >= MaxPendingChanges) { RestyleAll(); return; }
            _pendingChanges.Add(new PendingChange(node, oldParent, kind));
            if (node is Element root)
            {
                if (kind == ChangeKind.Children) _pendingChildren.Add(root);
                else if (kind == ChangeKind.Inserted) _pendingInserted.Add(root);
            }
        }

        /// <summary>
        /// Whether a pending record already restyles everything this one would, at whatever read resolves both.
        /// Children(q) restyles at least q's subtree and q's direction scope; Inserted(a) at least a's subtree.
        /// An element inserted below either restyles only its own subtree, unless it already holds :hover/:active/:focus
        /// (later state changes are recorded as State and resolved on their own). A child change of x below a pending
        /// Children(q) widens at most to x's parent and to the nearest dir=auto/bdi ancestor, both inside q's subtree or
        /// q's own direction scope; options and select optgroups widen to their select, which may lie above q.
        /// Moving an absorbed node away records its own removal and insertion, so the coverage holds at the read.
        /// </summary>
        private bool Absorbed(Element element, ChangeKind kind)
        {
            if (_pendingChildren.Count == 0 && _pendingInserted.Count == 0) return false;
            switch (kind)
            {
                case ChangeKind.Inserted:
                    for (Element? ancestor = element.ParentElement; ancestor != null; ancestor = ancestor.ParentElement)
                        if (_pendingChildren.Contains(ancestor) || _pendingInserted.Contains(ancestor)) return !HoldsInTreeState(element);
                    return false;
                case ChangeKind.Children:
                    if (_pendingChildren.Contains(element)) return true;
                    if (element is HTMLOptionElement || element.LocalName == "optgroup") return false;
                    for (Element? ancestor = element.ParentElement; ancestor != null; ancestor = ancestor.ParentElement)
                        if (_pendingChildren.Contains(ancestor)) return true;
                    return false;
                default:
                    return false;
            }
        }

        private void FlushChanges()
        {
            if (_hasShadowTrees || _restyleAllOnChange && PendingBeyondInlineStyle()) { RestyleAll(); return; }
            bool reuseRules = IncrementalReconciliation && !_geometryStyleSensitive && ValueContext == null && ContainerEnvironment == null;
            foreach (var change in _pendingChanges)
            {
                switch (change.Kind)
                {
                    case ChangeKind.InlineStyle:
                        if (TryInvalidateInlineGeometry((Element)change.Node)) break;
                        if (reuseRules)
                        {
                            // No selector can observe this inline change; inheritance reaches descendants, not siblings.
                            MarkSubtreeStale((Element)change.Node, reuseRules: true);
                            break;
                        }
                        goto case ChangeKind.Element;
                    case ChangeKind.Class:
                        var classed = (Element)change.Node;
                        // Classify every class record, even when rules cannot be reused: it advances the flushed class.
                        if (ClassChangeStaysOnElement(classed, out bool unchanged) && (unchanged || reuseRules))
                        {
                            if (unchanged) break;
                            // Descendants keep their rules and only inherit again; the element itself re-matches.
                            MarkSubtreeStale(classed, reuseRules: true);
                            if (_entries.TryGetValue(classed, out var own)) own.MarkStale();
                            break;
                        }
                        goto case ChangeKind.Element;
                    case ChangeKind.Inert:
                        // Inertness is behaviour, not style: only a selector that names the attribute or an attr() can
                        // observe it. Owners toggle it on whole documents, where a restyle costs a full cascade.
                        if (_inertAttributeSensitive || _geometryStyleSensitive || InlineReadsAttribute(change.Node)) goto case ChangeKind.Element;
                        break;
                    case ChangeKind.Element:
                        var element = (Element)change.Node;
                        _restyleRoots.Add(SiblingScope(FormScope(element)));
                        AddDirectionScope(element.ParentElement);
                        break;
                    case ChangeKind.State:
                        if (_inTreeUnbounded) { RestyleAll(); return; }
                        _restyleRoots.Add(SiblingScope(FormScope(InTreeScope((Element)change.Node))));
                        break;
                    case ChangeKind.Children:
                        if (change.Node is Element parent) { _restyleRoots.Add(SiblingScope(FormScope(parent))); AddDirectionScope(parent); }
                        // Document, shadow root or adopted-sheet owner; detached fragments restyle when inserted.
                        else if (change.Node.IsConnected) { RestyleAll(); return; }
                        break;
                    case ChangeKind.Inserted:
                        if (change.Node is not Element inserted) break;
                        _restyleRoots.Add(inserted);
                        if (HoldsInTreeState(inserted))
                        {
                            if (_inTreeUnbounded) { RestyleAll(); return; }
                            _restyleRoots.Add(SiblingScope(InTreeScope(inserted)));
                        }
                        break;
                    case ChangeKind.Removed:
                        if (change.Node is not Element removed) break;
                        _restyleRoots.Add(removed);
                        // Former ancestors lose :hover/:active/:focus-within held, or cleared before the removal, inside it.
                        if (change.OldParent is Element oldParent && (HoldsInTreeState(removed) || HasPendingState(removed)))
                        {
                            if (_inTreeUnbounded) { RestyleAll(); return; }
                            _restyleRoots.Add(SiblingScope(InTreeScope(oldParent)));
                        }
                        break;
                }
            }
            foreach (var (element, dependency) in _pendingHas) AddHasAnchors(element, dependency);
            ClearPendingChanges();
            // Ordinary selector/DOM invalidation dominates overlapping inline scopes, independent of mutation order.
            foreach (var root in _restyleRoots) MarkSubtreeStale(root, reuseRules: false);
            _restyleRoots.Clear();
        }
        private bool PendingBeyondInlineStyle()
        {
            if (_hasObservesInlineStyle) return true;
            foreach (var change in _pendingChanges) if (change.Kind != ChangeKind.InlineStyle) return true;
            return false;
        }
        private void MarkSubtreeStale(Element root, bool reuseRules)
        {
            foreach (Node node in root.InclusiveDescendants())
                if (node is Element element && _entries.TryGetValue(element, out var entries))
                    entries.MarkStale(reuseRules, _generation);
        }
        private void RestyleAll()
        {
            _generation++;
            ClearPendingChanges();
            _restyleRoots.Clear();
        }
        private void ClearPendingChanges()
        {
            _pendingChanges.Clear();
            _pendingChildren.Clear();
            _pendingInserted.Clear();
            _pendingHas.Clear();
        }
        /// <summary>
        /// Whether a class attribute change can alter only the element's own matched rules: every added or removed token
        /// appears in no selector compound that tests another element (Blink/Stylo invalidation sets, subject features
        /// only). Tokens are diffed against the class as of the previous flush in this generation, which is the class
        /// every current rule collection saw, so an unchanged token set (a change reverted before a read) restyles
        /// nothing. [class] selectors observe the attribute text itself and keep the ordinary invalidation.
        /// </summary>
        private bool ClassChangeStaysOnElement(Element element, out bool unchanged)
        {
            unchanged = false;
            if (_classAttributeSensitive || !_entries.TryGetValue(element, out var entries) || entries.Normal is not { } entry
                || entry.FlushedClassGeneration != _generation) return false;
            string? previous = entry.FlushedClass, current = element.GetAttribute("class");
            entry.FlushedClass = current;
            bool changed = false;
            if (ChangesClass(_nonSubjectClasses, previous, current, ref changed) || ChangesClass(_nonSubjectClasses, current, previous, ref changed)) return false;
            unchanged = !changed;
            return true;
        }
        /// <summary>Whether a token of <paramref name="from"/> missing from <paramref name="to"/> is in <paramref name="classes"/>;
        /// <paramref name="changed"/> records whether any token is missing.</summary>
        private static bool ChangesClass(HashSet<string> classes, string? from, string? to, ref bool changed)
        {
            if (from == null) return false;
            int start = 0;
            while (start < from.Length)
            {
                while (start < from.Length && DOMTokenList.IsSpace(from[start])) start++;
                int end = start;
                while (end < from.Length && !DOMTokenList.IsSpace(from[end])) end++;
                if (end > start && !DOMTokenList.HasToken(to.AsSpan(), from.AsSpan(start, end - start)))
                {
                    changed = true;
                    if (classes.Contains(from.Substring(start, end - start))) return true;
                }
                start = end;
            }
            return false;
        }
        /// <summary>Sibling combinators and :nth-child(of S) reach only the parent's other children and their subtrees.</summary>
        private Element SiblingScope(Element root) => _siblingSensitive && root.ParentElement is { } parent ? parent : root;
        /// <summary>Option selectedness, hence :checked, depends on the owning select's other options.</summary>
        private static Element FormScope(Element root)
        {
            if (root is HTMLOptionElement option) return option.SelectOwner ?? root;
            if (root.LocalName == "optgroup" && root.ParentElement is HTMLSelectElement select) return select;
            return root;
        }
        /// <summary>Outermost inclusive ancestor that can match a :hover/:active/:focus-within compound apart from that state.</summary>
        private Element InTreeScope(Element changed)
        {
            Element root = changed;
            if (_inTreeCompounds.Count == 0) return root;
            for (Element? ancestor = changed; ancestor != null; ancestor = ancestor.ParentElement)
                foreach (var compound in _inTreeCompounds)
                    if (MayMatch(ancestor, compound)) { root = ancestor; break; }
            return root;
        }
        /// <summary>:dir() of a dir=auto or bdi element follows its first strong descendant text, which the change may alter.</summary>
        private void AddDirectionScope(Element? changed)
        {
            if (!_directionSensitive) return;
            for (Element? ancestor = changed; ancestor != null; ancestor = ancestor.ParentElement)
            {
                string? dir = ancestor.GetAttribute("dir");
                if (dir != null ? !dir.Equals("auto", StringComparison.OrdinalIgnoreCase) : ancestor.LocalName != "bdi") continue;
                _restyleRoots.Add(SiblingScope(ancestor));
                return;
            }
        }
        private static bool HoldsInTreeState(Element root)
        {
            foreach (Node node in root.InclusiveDescendants())
                if (node is Element element && (element.PseudoState & InTreeStates) != 0) return true;
            return false;
        }
        private bool HasPendingState(Element removed)
        {
            foreach (var change in _pendingChanges)
                if (change.Kind == ChangeKind.State && removed.Contains(change.Node)) return true;
            return false;
        }
        /// <summary>Superset test over the compound's type, id, class and attribute names, including those of :is() and
        /// :where() subjects; every other simple selector may match.</summary>
        private static bool MayMatch(Element element, CompoundSelector compound)
        {
            var simples = compound.SimpleSelectors;
            for (int i = 0; i < simples.Count; i++)
            {
                bool match = simples[i] switch
                {
                    TypeSelector type => string.Equals(element.LocalName, type.Name, StringComparison.OrdinalIgnoreCase),
                    IdSelector id => string.Equals(element.Id, id.Id, StringComparison.OrdinalIgnoreCase),
                    ClassSelector cls => HasClassToken(element.ClassName, cls.ClassName),
                    AttributeSelector attribute => HasAttributeName(element, attribute.Name),
                    PseudoClassSelector { Name: "is" or "where", Arguments: { } arguments } => MayMatchSubject(element, arguments),
                    _ => true,
                };
                if (!match) return false;
            }
            return true;
        }
        private static bool MayMatchSubject(Element element, SelectorList list)
        {
            var selectors = list.Selectors;
            for (int i = 0; i < selectors.Count; i++)
                if (selectors[i].Compounds is { Count: > 0 } compounds && MayMatch(element, compounds[^1])) return true;
            return false;
        }
        private static bool HasAttributeName(Element element, string name)
        {
            var attributes = element.AttributeList;
            for (int i = 0; i < attributes.Count; i++)
                if (string.Equals(attributes[i].LocalName, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        private static bool HasClassToken(string classes, string token)
        {
            int start = 0;
            for (int i = 0; i <= classes.Length; i++)
            {
                if (i < classes.Length && classes[i] is not (' ' or '\t' or '\n' or '\r' or '\f')) continue;
                if (classes.AsSpan(start, i - start).Equals(token, StringComparison.OrdinalIgnoreCase)) return true;
                start = i + 1;
            }
            return false;
        }

        /// <summary>Selector features that bound invalidation; rescanned when sources or conditional media change.</summary>
        private void ScanInvalidationFeatures()
        {
            _invalidationFeaturesDirty = false;
            _restyleAllOnChange = _siblingSensitive = _inTreeUnbounded = _directionSensitive = false;
            _geometryStyleSensitive = _classAttributeSensitive = _inertAttributeSensitive = _hasObservesInlineStyle = false;
            _inTreeCompounds.Clear();
            _nonSubjectClasses.Clear();
            _hasDependencies.Clear();
            _scannedHasLists.Clear();
            var visited = new HashSet<(CSSStyleSheet, Node)>();
            foreach (var source in _sources) ScanSheet(source.Sheet, source.Root, visited);
        }
        private void ScanSheet(CSSStyleSheet sheet, Node root, HashSet<(CSSStyleSheet, Node)> visited)
        {
            if (visited.Add((sheet, root))) ScanRules(sheet.CssRules, root, visited, null);
        }
        private void ScanRules(CSSRuleList rules, Node root, HashSet<(CSSStyleSheet, Node)> visited, SelectorList? nesting)
        {
            foreach (CSSRule rule in rules)
            {
                // An inactive query cannot make ordinary focus/hover updates invalidate every element.
                // Observe it even before any element matches, so crossing its boundary rescans these flags.
                if (rule is CSSMediaRule media && CanObserveMedia && !MatchesMedia(media.Media.Queries, root)) continue;
                ScanGeometryRule(rule);
                SelectorList? context = nesting;
                // A rule with nested rules is their context: its compounds then constrain other elements too.
                if (rule is CSSStyleRule style)
                {
                    ScanSelectors(style.Selectors, nested: false, contextual: style.CssRules.Count > 0);
                    context = nesting == null ? style.Selectors : NestingExpansion.Expand(style.Selectors, nesting);
                    ScanHasSelectors(context);
                }
                else if (rule is CSSScopeRule scope)
                {
                    if (scope.Start != null) { ScanSelectors(scope.Start, nested: true); ScanHasSelectors(scope.Start); }
                    if (scope.End != null) { ScanSelectors(scope.End, nested: true); ScanHasSelectors(scope.End); }
                }
                else if (rule is CSSImportRule { StyleSheet: { } imported }) ScanSheet(imported, root, visited);
                if (rule is CSSGroupingRule group) ScanRules(group.CssRules, root, visited, context);
            }
        }
        private void ScanSelectors(SelectorList list, bool nested, bool contextual = false)
        {
            foreach (var complex in list.Selectors)
            {
                if (complex.LeadingCombinator is Combinator.AdjacentSibling or Combinator.GeneralSibling) _siblingSensitive = true;
                foreach (var combinator in complex.Combinators)
                {
                    if (combinator is Combinator.AdjacentSibling or Combinator.GeneralSibling) _siblingSensitive = true;
                    else if (combinator == Combinator.Column) _restyleAllOnChange = true;
                }
                for (int index = 0; index < complex.Compounds.Count; index++)
                {
                    var compound = complex.Compounds[index];
                    // Only a top-level subject compound tests the matched element alone; every other compound (and
                    // every class inside a selector argument, scope bound or nesting context) tests a related element.
                    bool subject = !nested && !contextual && index == complex.Compounds.Count - 1;
                    bool inTree = false;
                    foreach (var simple in compound.SimpleSelectors)
                    {
                        if (simple is ClassSelector cls && !subject) _nonSubjectClasses.Add(cls.ClassName);
                        if (simple is AttributeSelector attribute && attribute.Name.Equals("style", StringComparison.OrdinalIgnoreCase))
                            _geometryStyleSensitive = true;
                        if (simple is AttributeSelector classAttribute && classAttribute.Name.Equals("class", StringComparison.OrdinalIgnoreCase))
                            _classAttributeSensitive = true;
                        if (simple is AttributeSelector inertAttribute && inertAttribute.Name.Equals("inert", StringComparison.OrdinalIgnoreCase))
                            _inertAttributeSensitive = true;
                        if (simple is PseudoElementSelector pseudoElement)
                        {
                            if (pseudoElement.Arguments != null || pseudoElement.Argument != null) _restyleAllOnChange = true;
                            continue;
                        }
                        if (simple is not PseudoClassSelector pseudo) continue;
                        switch (pseudo.Name)
                        {
                            case "hover": case "active": case "focus-within":
                                inTree = true;
                                break;
                            case "is": case "where": case "not":
                                if (pseudo.Arguments != null) ScanSelectors(pseudo.Arguments, nested: true);
                                break;
                            // Bounded by its own dependencies (ScanHasSelectors).
                            case "has":
                                break;
                            case "dir":
                                _directionSensitive = true;
                                break;
                            case "nth-child": case "nth-last-child":
                                if (pseudo.Nth?.Of is { } of) { _siblingSensitive = true; ScanSelectors(of, nested: true); }
                                break;
                            // Own attributes/state, ancestors, or the parent's child list: all inside the restyled subtree.
                            case "root": case "scope": case "empty": case "first-child": case "last-child": case "only-child":
                            case "first-of-type": case "last-of-type": case "only-of-type": case "nth-of-type": case "nth-last-of-type":
                            case "lang": case "defined": case "state": case "focus": case "focus-visible": case "modal": case "popover-open":
                            case "enabled": case "disabled": case "checked": case "placeholder-shown": case "read-write": case "read-only":
                            case "in-range": case "out-of-range": case "link": case "any-link": case "visited":
                                break;
                            default:
                                _restyleAllOnChange = true;
                                break;
                        }
                    }
                    if (!inTree) continue;
                    if (nested) _inTreeUnbounded = true;
                    else _inTreeCompounds.Add(compound);
                }
            }
        }
    }
}
