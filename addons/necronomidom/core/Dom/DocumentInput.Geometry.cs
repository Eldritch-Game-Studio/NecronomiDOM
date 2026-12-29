using System;
using System.Collections.Generic;
using NecronomiDom.Paint;

namespace NecronomiDom.Dom;

public sealed partial class DocumentInput
{
    private readonly Dictionary<HTMLElement, bool> _movedTabTargets = new();

    private void IndexBounds(DisplayList display)
    {
        foreach (var box in display.Boxes) IndexBounds(box);
    }
    private void IndexBounds(LayoutBox box)
    {
        if (box.Element is not HTMLElement element) return;
        var bounds = box.VisualBounds;
        if (_bounds.TryGetValue(element, out var previous))
        {
            double x = Math.Min(previous.X, bounds.X), y = Math.Min(previous.Y, bounds.Y);
            bounds = new Rect(x, y, Math.Max(previous.X + previous.Width, bounds.X + bounds.Width) - x,
                Math.Max(previous.Y + previous.Height, bounds.Y + bounds.Height) - y);
        }
        _bounds[element] = bounds;
    }

    /// <summary>After a transform-only change: tree order, painted surfaces and boxes are those of the last
    /// <see cref="UpdateGeometry"/>. Only the moved boxes' bounds change, and a target scaled to or from nothing
    /// enters or leaves the tab order. <paramref name="moved"/> holds every box of each moved subtree.</summary>
    public void UpdateMovedGeometry(DisplayList display, IReadOnlyList<int> moved)
    {
        _movedTabTargets.Clear();
        for (int i = 0; i < moved.Count; i++)
        {
            if (display.Boxes[moved[i]].Element is not HTMLElement element) continue;
            if (element.TabIndex >= 0) _movedTabTargets.TryAdd(element, IsRendered(element));
            _bounds.Remove(element);
        }
        for (int i = 0; i < moved.Count; i++) IndexBounds(display.Boxes[moved[i]]);
        bool tabsChanged = false;
        foreach (var (element, rendered) in _movedTabTargets) tabsChanged |= IsRendered(element) != rendered;
        _movedTabTargets.Clear();
        if (tabsChanged) { _document.FixupFocus(); IndexTabOrder(); }
        ValidateTransientState();
    }
    private void IndexTabOrder()
    {
        _tabOrder.Clear();
        foreach (var element in _bounds.Keys)
            if (element.TabIndex >= 0 && _document.IsFocusable(element)) _tabOrder.Add(element);
        _tabOrder.Sort(CompareTabOrder);
    }
    private int CompareTabOrder(HTMLElement a, HTMLElement b)
    {
        int ai = a.TabIndex > 0 ? a.TabIndex : int.MaxValue, bi = b.TabIndex > 0 ? b.TabIndex : int.MaxValue;
        int order = ai.CompareTo(bi); return order != 0 ? order : _treeOrder[a].CompareTo(_treeOrder[b]);
    }
    private void RecordTreeOrder(Node node, ref int order)
    {
        if (node is HTMLElement element) _treeOrder[element] = order++;
        for (var child = node.FirstChild; child != null; child = child.NextSibling) RecordTreeOrder(child, ref order);
    }
}
