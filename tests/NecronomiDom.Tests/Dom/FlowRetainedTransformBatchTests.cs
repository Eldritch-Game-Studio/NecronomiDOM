using System;
using System.Collections.Generic;
using System.Linq;
using NecronomiDom.Css.Cascade;
using NecronomiDom.Css.TypedOm;
using NecronomiDom.Dom;
using NecronomiDom.Html;
using NecronomiDom.Layout;
using NecronomiDom.Paint;
using NecronomiDom.Url;
using NUnit.Framework;

namespace NecronomiDom.Tests.Dom;

/// <summary>Many transforms in one frame must leave exactly the paint, hits and focus of a full layout.</summary>
[TestFixture]
public sealed class FlowRetainedTransformBatchTests
{
    private sealed class Metrics : ITextShaper
    { public TextMetrics Measure(string text, int size, double fontWeight = 400, double letterSpacing = 0, bool italic = false) => new(text.Length * 8, 12, 4); }

    private sealed record Page(Document Doc, StyleEngine Styles, FlowLayout Flow, DocumentInput Input)
    {
        public HTMLElement E(string id) => (HTMLElement)Doc.GetElementById(id)!;
        public DisplayList Full() { Styles.Invalidate(); var list = Flow.Layout(Doc, 240, 160); Input.UpdateGeometry(list, 240, 160); return list; }
    }

    private static Page Load()
    {
        var doc = HtmlImporter.Import("<!doctype html><style>html,body,div,button{display:block;margin:0;padding:0;border:0 solid black;" +
            "font-family:monospace;font-size:16px;line-height:20px;appearance:none}html,body{width:100%;height:100%}" +
            "div,button{position:absolute;left:0;top:0;transform:translate(0px,0px) scale(1,1)}#outer{width:160px;height:120px;overflow:hidden;background-color:red}" +
            "#inner{left:20px;top:20px;width:80px;height:60px;background-color:blue}#a,#b,#c{width:40px;height:20px;background-color:green}" +
            "#b{left:60px;top:50px}#c{left:180px;top:100px}#under{width:200px;height:20px;top:130px;background-color:gray}</style>" +
            "<div id=outer style='transform:translate(0px,0px)'><div id=inner style='transform:translate(0px,0px)'><button id=a>a</button></div>" +
            "<button id=b style='transform:scale(1,1)'>b</button></div><button id=c style='transform:translate(0px,0px)'>c</button>" +
            "<div id=under style='transform:translate(0px,0px)'></div>",
            "transform-batch", WebUrl.Parse("res:///transform-batch.html")!).Document;
        var styles = new StyleEngine(doc);
        return new(doc, styles, new FlowLayout(styles, new Metrics(), "monospace"), new DocumentInput(doc, styles));
    }

    private static void Move(Page page, params (string Id, string Transform)[] moves) => Move(page, false, moves);
    private static void Write(HTMLElement element, string transform, bool typed)
    {
        if (!typed) { element.Style.SetProperty("transform", transform); return; }
        Assert.That(TypedTransformDecoder.TryDecode(CSSStyleValue.Parse("transform", transform).Value, out var value), Is.True);
        element.AttributeStyleMap.Set("transform", value);
    }
    private static void Move(Page page, bool typed, params (string Id, string Transform)[] moves)
    {
        var updates = new List<(Element, int, UsedBoxTransform)>();
        foreach (var (id, transform) in moves) Write(page.E(id), transform, typed);
        foreach (var (id, _) in moves)
        {
            var element = page.E(id);
            Assert.That(page.Styles.TryConsumeInlineTransformChange(element), Is.True, id);
            Assert.That(page.Flow.TryPrepareTransformUpdate(element, out int ordinal, out var used), Is.True, id);
            updates.Add((element, ordinal, used));
        }
        page.Flow.ApplyTransformUpdates(updates);
    }

    private static List<string?> TabWalk(Page page)
    {
        page.Doc.Focus(null); page.Doc.SequentialFocusStartingPoint = null;
        var seen = new List<string?>();
        for (int i = 0; i < 4; i++) { page.Input.MoveSequential(false); seen.Add(page.Doc.FocusedElement?.Id); }
        return seen;
    }

    [Test]
    public void ABatchMatchesFullLayoutInPaintHitsAndFocus([Values] bool innerFirst, [Values(1, 2, 3, 4)] int count, [Values] bool typed)
    {
        var page = Load(); var list = page.Full();
        var frames = new[]
        {
            new[] { ("outer", "translate(12px,8px)"), ("inner", "translate(5px,-6px) rotate(20deg)"), ("c", "translate(-60px,-30px)") },
            new[] { ("inner", "translate(30px,10px) scale(1.5,.5)"), ("under", "translate(0px,-40px)"), ("b", "scale(0,0)") },
            new[] { ("b", "scale(1,1)"), ("outer", "translate(-4px,20px) scale(1.2,1.1)"), ("c", "scale(0,1)") },
            new[] { ("c", "translate(-90px,-70px)") },
        };
        var state = new Dictionary<string, string>();
        foreach (var frame in frames.Take(count))
        {
            var order = innerFirst ? Enumerable.Reverse(frame).ToArray() : frame;
            Move(page, typed, order);
            page.Input.UpdateMovedGeometry(list, page.Flow.MovedBoxes);
            foreach (var (id, transform) in frame) state[id] = transform;

            var reference = Load(); reference.Full();
            foreach (var (id, transform) in state) reference.E(id).Style.SetProperty("transform", transform);
            var expected = reference.Full();
            Assert.That(list.Runs, Is.EqualTo(expected.Runs));
            Assert.That(list.Boxes.Select(box => box.VisualBounds), Is.EqualTo(expected.Boxes.Select(box => box.VisualBounds)));
            for (int y = 0; y < 160; y += 4)
                for (int x = 0; x < 240; x += 4)
                {
                    Assert.That(list.HitTest(x, y)?.Id, Is.EqualTo(expected.HitTest(x, y)?.Id), $"{x},{y}");
                    Assert.That(page.Input.HasPoint(x, y), Is.EqualTo(reference.Input.HasPoint(x, y)), $"{x},{y}");
                }
            // Walking restyles the focused targets, which the host answers with a full layout: only after the last frame.
            if (ReferenceEquals(frame, frames[count - 1])) Assert.That(TabWalk(page), Is.EqualTo(TabWalk(reference)));
        }
    }

    [Test]
    public void ATargetScaledAwayLosesFocusLikeAfterAFullLayout()
    {
        var page = Load(); page.Full(); page.Doc.Focus(page.E("b"));
        var list = page.Full();
        Move(page, ("b", "scale(0,0)"));
        page.Input.UpdateMovedGeometry(list, page.Flow.MovedBoxes);
        var reference = Load(); reference.Full(); reference.Doc.Focus(reference.E("b"));
        reference.E("b").Style.SetProperty("transform", "scale(0,0)"); reference.Full();
        Assert.That(page.Doc.FocusedElement?.Id, Is.EqualTo(reference.Doc.FocusedElement?.Id));
    }

    [Test]
    public void ANewLayoutForgetsTheOldPlaces()
    {
        var page = Load(); page.Full();
        Move(page, ("c", "translate(-10px,0px)"));
        var extra = page.Doc.CreateElement("div");
        extra.SetAttribute("style", "width:10px;height:10px;transform:translate(3px,0px)");
        page.Doc.Body!.InsertBefore(extra, page.Doc.Body.FirstChild);
        var list = page.Full();
        Move(page, ("c", "translate(-20px,0px)"));
        Assert.That(list.Boxes.Single(box => box.Element.Id == "c").VisualBounds.X, Is.EqualTo(160).Within(1e-9));
        Assert.That(page.Flow.MovedBoxes, Is.Not.Empty);
    }

    [Test]
    public void AStyleReadAfterManyTypedMovesSeesTheLastOne([Values] bool restyled)
    {
        var page = Load(); page.Full(); var c = page.E("c");
        for (int i = 1; i <= 5; i++) Move(page, true, ("c", $"translate({i}px,{-i}px)"));
        if (restyled) c.SetAttribute("style", c.GetAttribute("style") + ";opacity:.5");
        Assert.That(page.Styles.GetComputedValues(c).GetPropertyValue("transform"), Is.EqualTo("matrix(1, 0, 0, 1, 5, -5)"));
        Assert.That(page.Styles.GetComputedStyle(c).GetPropertyValue("transform"), Is.EqualTo("matrix(1, 0, 0, 1, 5, -5)"));
    }

    [Test]
    public void AMovedElementTakesALaterIndividualScaleIntoAccount()
    {
        var page = Load(); page.Full(); var c = page.E("c");
        Move(page, true, ("c", "translate(4px,0px)"));
        c.Style.SetProperty("scale", "2"); var list = page.Full();
        var before = list.Boxes.Single(box => ReferenceEquals(box.Element, c)).VisualBounds;
        Move(page, true, ("c", "translate(4px,3px)"));
        var after = list.Boxes.Single(box => ReferenceEquals(box.Element, c)).VisualBounds;
        Assert.That(after, Is.EqualTo(before with { Y = before.Y + 6 }));
    }

    [Test]
    public void AWarmTypedMoveAllocatesOnlyItsPaintRun()
    {
        var page = Load(); var list = page.Full(); var c = page.E("c"); var updates = new List<(Element, int, UsedBoxTransform)>();
        var components = new CSSTransformComponent[1]; var value = new CSSTransformValue(components); long start = 0;
        for (int i = 0; i < 400; i++)
        {
            if (i == 200) start = GC.GetAllocatedBytesForCurrentThread();
            components[0] = CSSTransformComponent.Translate(new CSSUnitValue(i % 7, "px"), new CSSUnitValue(i % 5, "px"));
            c.AttributeStyleMap.Set("transform", value);
            if (!page.Styles.TryConsumeInlineTransformChange(c) || !page.Flow.TryPrepareTransformUpdate(c, out int ordinal, out var used)) { Assert.Fail("not retained"); return; }
            updates.Clear(); updates.Add((c, ordinal, used)); page.Flow.ApplyTransformUpdates(updates); page.Input.UpdateMovedGeometry(list, page.Flow.MovedBoxes);
        }
        Assert.That((GC.GetAllocatedBytesForCurrentThread() - start) / 200, Is.LessThan(256));
    }
}
