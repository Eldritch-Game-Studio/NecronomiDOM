using System;
using System.Collections.Generic;
using NecronomiDom.Dom;
using NecronomiDom.Paint;

namespace NecronomiDom.Layout;

public sealed partial class FlowLayout
{
    private readonly Dictionary<PaintRun, Element> _transformOwners = new(ReferenceEqualityComparer.Instance);
    // Retained updates replace runs and boxes in place, so these indices hold until the next layout.
    private readonly Dictionary<Element, TransformSlot> _transformSlots = new();
    private readonly List<int> _movedBoxes = new();
    private bool[] _movedMarks = Array.Empty<bool>();
    private bool _transformSlotsReady;
    private sealed class TransformSlot { public int Ordinal, Run, Box = -1; public readonly List<int> Boxes = new(); }

    /// <summary>Boxes whose visual geometry the last transform batch refreshed, in paint order.</summary>
    public IReadOnlyList<int> MovedBoxes => _movedBoxes;

    private void ResetTransforms()
    {
        _transformOwners.Clear(); _transformSlots.Clear(); _movedBoxes.Clear(); _transformSlotsReady = false;
        _staleClips.Clear(); Array.Clear(_staleClipMarks);
    }

    private void CaptureTransformSlots()
    {
        _transformSlotsReady = true;
        int ordinal = 0;
        for (int i = 0; i < _result.Runs.Count; i++)
        {
            if (_result.Runs[i] is not BeginTransformRun) continue;
            if (_transformOwners.TryGetValue(_result.Runs[i], out var owner))
                _transformSlots.TryAdd(owner, new TransformSlot { Ordinal = ordinal, Run = i });
            ordinal++;
        }
        if (_transformSlots.Count == 0) return;
        for (int i = 0; i < _result.Boxes.Count; i++)
        {
            var box = _result.Boxes[i];
            if (box.UsedGeometry != null && _transformSlots.TryGetValue(box.Element, out var own) && own.Box < 0) own.Box = i;
            for (var ancestor = box.Element; ancestor != null; ancestor = ancestor.ParentElement)
                if (_transformSlots.TryGetValue(ancestor, out var slot)) slot.Boxes.Add(i);
        }
    }


    /// <summary>Only an existing non-none transform carrier can change without changing containing blocks/paint phases.
    /// The caller must first admit an independent transform-only style delta through StyleEngine.</summary>
    public bool TryPrepareTransformUpdate(Element element, out int ordinal, out UsedBoxTransform transform)
    {
        ordinal = -1; transform = default;
        if (!_transformSlotsReady) CaptureTransformSlots();
        if (!_transformSlots.TryGetValue(element, out var slot)) return false;
        ordinal = slot.Ordinal;
        if (slot.Box < 0) return false;
        var box = _result.Boxes[slot.Box];
        if (box.UsedGeometry is not { } geometry || !geometry.Transform.EstablishesContainingBlock) return false;
        transform = _styles.TryGetDeferredTransform(element, out var moved, out var origin)
            ? BoxTransformResolver.Resolve(moved, origin!, box.Bounds)
            : BoxTransformResolver.Resolve(_styles.GetComputedValues(element), box.Bounds);
        return transform.EstablishesContainingBlock;
    }

    /// <summary>Commit an admitted transform and rebuild only the inverse hit/clip links, never flow or glyph paint.</summary>
    public void ApplyTransformUpdate(Element element, UsedBoxTransform transform)
    {
        _movedBoxes.Clear();
        StoreTransform(element, transform);
        CompleteMovedBoxes();
    }

    /// <summary>Commit a frame's admitted transforms together, so nested and repeated subtrees are relinked once.</summary>
    public void ApplyTransformUpdates(IReadOnlyList<(Element Element, int Ordinal, UsedBoxTransform Transform)> updates)
    {
        _movedBoxes.Clear();
        foreach (var update in updates) StoreTransform(update.Element, update.Transform);
        CompleteMovedBoxes();
    }

    private void StoreTransform(Element element, UsedBoxTransform transform)
    {
        if (!_transformSlotsReady) CaptureTransformSlots();
        if (!_transformSlots.TryGetValue(element, out var slot)) return;
        var run = _result.Runs[slot.Run];
        if (run is BeginTransformRun begin && _transformOwners.Remove(run, out var owner))
        {
            var updated = begin with { Transform = transform.Matrix };
            _result.Runs[slot.Run] = updated; _transformOwners.Add(updated, owner);
        }
        if (slot.Box >= 0 && _result.Boxes[slot.Box].UsedGeometry is { } geometry)
            _result.Boxes[slot.Box].UsedGeometry = geometry with { Transform = transform };
        if (_movedMarks.Length < _result.Boxes.Count) _movedMarks = new bool[_result.Boxes.Count];
        foreach (int index in slot.Boxes)
            if (!_movedMarks[index]) { _movedMarks[index] = true; _movedBoxes.Add(index); }
    }

    private void CompleteMovedBoxes()
    {
        // Paint order, as in the full pass: a box links to its ancestors' refreshed transforms.
        _movedBoxes.Sort();
        foreach (int index in _movedBoxes) { _movedMarks[index] = false; MoveHitGeometryAt(index); }
    }
}
