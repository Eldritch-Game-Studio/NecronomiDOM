using System;
using System.Collections.Generic;
using System.Linq;
using NecronomiDom.Css.Cascade;
using NecronomiDom.Dom;
using NecronomiDom.Html;
using NecronomiDom.Url;
using NUnit.Framework;

namespace NecronomiDom.Tests.Cascade;

/// <summary>:has() restyles only the anchors a change can affect, and always matches full reconciliation.</summary>
[TestFixture]
public sealed class StyleHasInvalidationTests
{
    private const string Red = "rgb(255, 0, 0)";

    private static Document Import(string css, string body) => HtmlImporter.Import(
        "<!doctype html><style>" + css + "</style><body>" + body + "</body>", "has-invalidation",
        WebUrl.Parse("res:///has-invalidation.html")!).Document;
    private static (Document Doc, StyleEngine Styles) Load(string css, string body)
    {
        var doc = Import(css, body);
        var styles = new StyleEngine(doc);
        StyleAll(doc, styles);
        return (doc, styles);
    }
    private static void StyleAll(Document doc, StyleEngine styles)
    {
        foreach (Element element in doc.QuerySelectorAll("*")) styles.GetComputedStyle(element).GetPropertyValue("color");
    }
    private static long Restyled(Document doc, StyleEngine styles)
    {
        long before = styles.ComputedEntryCount;
        StyleAll(doc, styles);
        return styles.ComputedEntryCount - before;
    }
    private static string Color(StyleEngine styles, Document doc, string id)
        => styles.GetComputedStyle(doc.GetElementById(id)!).GetPropertyValue("color");
    private static HTMLElement Html(Document doc, string id) => (HTMLElement)doc.GetElementById(id)!;

    private const string FishingCss = ".one-finger-root:has(.brawler-overlay.active){color:red}#runner{position:absolute}";
    private static readonly string FishingBody = "<section id=overlay-root class=one-finger-root><div id=overlay class=brawler-overlay></div></section>" +
        "<main id=weir class=one-finger-root><div id=runner style='left:0px;top:0px;height:10px;rotate:0deg;opacity:1'></div>" +
        string.Concat(Enumerable.Range(0, 200).Select(i => "<p>" + i + "</p>")) + "</main>";

    [TestCase("")]
    // No sound bound exists for these, but none of them can read an inline style.
    [TestCase("form:has(:invalid){color:blue}")]
    [TestCase("p:indeterminate{color:blue}")]
    public void InlineGeometryWritesRestyleOnlyTheWrittenElement(string unbounded)
    {
        var (doc, styles) = Load(FishingCss + unbounded, FishingBody);
        var runner = Html(doc, "runner");
        long generation = styles.RestyleGeneration;
        for (int frame = 1; frame <= 5; frame++)
        {
            runner.Style.SetProperty("left", frame + "px");
            runner.Style.SetProperty("top", frame + "px");
            runner.Style.SetProperty("height", 10 + frame + "px");
            runner.Style.SetProperty("rotate", frame + "deg");
            runner.Style.SetProperty("opacity", "0." + frame);
            Assert.That(Restyled(doc, styles), Is.EqualTo(1));
            Assert.That(styles.GetComputedStyle(runner).GetPropertyValue("left"), Is.EqualTo(frame + "px"));
        }
        Assert.That(styles.RestyleGeneration, Is.EqualTo(generation), "no frame recascaded the document");
        doc.GetElementById("overlay")!.ClassName = "brawler-overlay active";
        Assert.That(Color(styles, doc, "overlay-root"), Is.EqualTo(Red));
        Assert.That(Color(styles, doc, "weir"), Is.Not.EqualTo(Red));
    }

    [Test, Explicit("Measurement for performance reviews; prints allocation per frame of five inline geometry writes.")]
    public void MeasureInlineGeometryFrames()
    {
        var (doc, styles) = Load(FishingCss, FishingBody);
        var runner = Html(doc, "runner");
        const int frames = 300;
        long bytes = 0, computed = 0;
        for (int frame = -50; frame < frames; frame++)
        {
            if (frame == 0) { bytes = GC.GetAllocatedBytesForCurrentThread(); computed = styles.ComputedEntryCount; }
            runner.Style.SetProperty("left", frame + "px");
            runner.Style.SetProperty("top", frame + "px");
            runner.Style.SetProperty("height", 100 + frame + "px");
            runner.Style.SetProperty("rotate", frame + "deg");
            runner.Style.SetProperty("opacity", frame % 2 == 0 ? "0.5" : "0.6");
            StyleAll(doc, styles);
        }
        TestContext.Out.WriteLine($"{(GC.GetAllocatedBytesForCurrentThread() - bytes) / frames} bytes/frame, " +
            $"{(styles.ComputedEntryCount - computed) / (double)frames} elements restyled/frame");
    }

    [Test]
    public void UnrelatedMutationsDoNotReachTheAnchor()
    {
        var (doc, styles) = Load(".root:has(.panel.active){color:red}",
            "<div id=root class=root><p id=a>a</p><i id=panel class=panel></i><p id=b>b</p><b></b></div>");
        var a = doc.GetElementById("a")!;
        a.ClassName = "other";
        Assert.That(Restyled(doc, styles), Is.EqualTo(1), "class outside the argument");
        a.SetAttribute("data-x", "1");
        Assert.That(Restyled(doc, styles), Is.EqualTo(1), "attribute outside the argument");
        a.PseudoState |= ElementPseudoState.Hover;
        Assert.That(Restyled(doc, styles), Is.EqualTo(1), "state outside the argument");
        a.TextContent = "changed";
        Assert.That(Restyled(doc, styles), Is.EqualTo(1), "text");
        a.AppendChild(doc.CreateElement("u"));
        Assert.That(Restyled(doc, styles), Is.EqualTo(2), "an inserted element no argument compound can match");
        doc.GetElementById("panel")!.ClassName = "panel active";
        Assert.That(Restyled(doc, styles), Is.EqualTo(6), "the anchor subtree, not the document");
        Assert.That(Color(styles, doc, "root"), Is.EqualTo(Red));
    }

    [Test]
    public void ChildCombinatorsBoundTheAnchorLevel()
    {
        var (doc, styles) = Load("div:has(> .on){color:red}", "<div id=o><div id=m><div id=i><b id=x></b></div></div></div>");
        doc.GetElementById("x")!.ClassName = "on";
        Assert.That(Restyled(doc, styles), Is.EqualTo(2), "the parent and the changed element");
        Assert.That(Color(styles, doc, "i"), Is.EqualTo(Red));
        Assert.That(Color(styles, doc, "m"), Is.Not.EqualTo(Red));
    }

    [Test]
    public void NestedRulesKeepTheirParentsAnchorFilter()
    {
        var (doc, styles) = Load(".panel{&:has(.on){color:red}}", "<div><div id=p class=panel><b id=x></b></div><p></p></div>");
        doc.GetElementById("x")!.ClassName = "on";
        Assert.That(Restyled(doc, styles), Is.EqualTo(2));
        Assert.That(Color(styles, doc, "p"), Is.EqualTo(Red));
    }

    private const string Family = "<section id=s><div id=a class=item><p id=a1><i id=a2></i></p></div>" +
        "<div id=b class=item><p id=b1><input id=box type=checkbox></p></div><div id=c class=item></div></section><div id=out></div>";

    // Selector, element whose match toggles, mutation. Every mutation is applied, checked, reverted and checked.
    private static IEnumerable<TestCaseData> Toggles()
    {
        static void Class(Document d, string id, bool on) => d.GetElementById(id)!.ClassName = on ? "item on" : "item";
        static void Attribute(Document d, string id, string name, bool on)
        { if (on) d.GetElementById(id)!.SetAttribute(name, "v"); else d.GetElementById(id)!.RemoveAttribute(name); }
        static void State(Document d, string id, ElementPseudoState state, bool on)
        { var e = d.GetElementById(id)!; e.PseudoState = on ? e.PseudoState | state : e.PseudoState & ~state; }
        static Element Item(Document d) { var e = d.CreateElement("b"); e.ClassName = "item"; return e; }
        static Element Z(Document d) { var e = d.CreateElement("b"); e.ClassName = "z"; return e; }
        static TestCaseData Case(string selector, string subject, Action<Document, bool> toggle)
            => new TestCaseData(selector, subject, toggle).SetArgDisplayNames(selector);
        yield return Case("#s:has(.on)", "s", (d, on) => Class(d, "a2", on));
        yield return Case("#s:has(> .on)", "s", (d, on) => Class(d, "a", on));
        yield return Case("#a:has(+ .on)", "a", (d, on) => Class(d, "b", on));
        yield return Case("#a:has(~ .on)", "a", (d, on) => Class(d, "c", on));
        yield return Case("#a:has(~ .item .on)", "a", (d, on) => Class(d, "b1", on));
        yield return Case("#a:has(+ .item > .on)", "a", (d, on) => Class(d, "b1", on));
        yield return Case("#a:has(+ .item + .on)", "a", (d, on) => Class(d, "c", on));
        yield return Case("section:has(.item + .z)", "s", (d, on) => { if (on) d.GetElementById("a1")!.Append(Item(d), Z(d)); else d.QuerySelectorAll("#a1 > b").Cast<Element>().ToList().ForEach(e => e.Remove()); });
        yield return Case("section:has(i + p)", "s", (d, on) => { d.QuerySelector("#b > u")?.Remove(); if (d.QuerySelector("#b > i") == null) d.GetElementById("b")!.Prepend(d.CreateElement("i")); if (!on) d.GetElementById("b")!.InsertBefore(d.CreateElement("u"), d.GetElementById("b1")); });
        yield return Case("#s:has(#z)", "s", (d, on) => { var e = d.QuerySelector("#s > :last-child")!; e.Id = on ? "z" : "c"; });
        yield return Case("#s:has([data-k=v])", "s", (d, on) => Attribute(d, "a2", "data-k", on));
        yield return Case("#s:has([class~=on])", "s", (d, on) => Class(d, "a2", on));
        yield return Case("#s:has([style*=left])", "s", (d, on) => ((HTMLElement)d.GetElementById("a2")!).Style.SetProperty("left", on ? "1px" : ""));
        yield return Case("#s:has(.item:hover)", "s", (d, on) => State(d, "a2", ElementPseudoState.Hover, on));
        yield return Case("#a:has(+ :focus-within)", "a", (d, on) => State(d, "box", ElementPseudoState.Focus, on));
        yield return Case("#s:has(:focus)", "s", (d, on) => State(d, "box", ElementPseudoState.Focus, on));
        yield return Case("#b:has(:checked)", "b", (d, on) => ((HTMLInputElement)d.GetElementById("box")!).Checked = on);
        yield return Case("#b:has(:disabled)", "b", (d, on) => Attribute(d, "box", "disabled", on));
        yield return Case("#s:has(:lang(v))", "s", (d, on) => Attribute(d, "a", "lang", on));
        yield return Case("#out:has(:not(.item))", "out", (d, on) => { if (on) d.GetElementById("out")!.AppendChild(d.CreateElement("b")); else d.GetElementById("out")!.TextContent = ""; });
        yield return Case("#s:has(i:not(:empty))", "s", (d, on) => d.GetElementById("a2")!.TextContent = on ? "x" : "");
        yield return Case("#s:has(p:dir(rtl))", "s", (d, on) => { d.GetElementById("a1")!.SetAttribute("dir", "auto"); d.GetElementById("a2")!.TextContent = on ? "\u05d0" : "x"; });
        yield return Case("#s:has(p:nth-child(2))", "s", (d, on) => { if (on) d.GetElementById("a")!.Prepend(d.CreateElement("b")); else d.QuerySelector("#a > b")?.Remove(); });
        yield return Case("#s:has(:nth-child(2 of .on))", "s", (d, on) => { Class(d, "a", on); Class(d, "c", on); });
        // Not the subject, nested and negated.
        yield return Case("#a:has(.on) + div p", "b1", (d, on) => Class(d, "a2", on));
        yield return Case("#a:has(.on) ~ #c", "c", (d, on) => Class(d, "a2", on));
        yield return Case(":is(#s:has(.on) #b, #none) p", "b1", (d, on) => Class(d, "a2", on));
        yield return Case(":where(#s:has(.on)) #c", "c", (d, on) => Class(d, "a2", on));
        yield return Case("#s:not(:has(.on))", "s", (d, on) => Class(d, "a2", !on));
        yield return Case("#none, #s:has(#none, .on)", "s", (d, on) => Class(d, "a2", on));
        // The argument reaches outside the anchor: the changed element is an ancestor or an ancestor's sibling.
        yield return Case("#a1:has(:is(.on i))", "a1", (d, on) => Class(d, "a", on));
        yield return Case("#b1:has(:is(.on ~ div input))", "b1", (d, on) => Class(d, "a", on));
    }

    [TestCaseSource(nameof(Toggles))]
    public void TogglingADependencyTogglesTheMatch(string selector, string subject, Action<Document, bool> toggle)
    {
        var (doc, styles) = Load(selector + "{color:red}", Family);
        var target = doc.GetElementById(subject)!;
        var reference = Reference(doc);
        toggle(doc, false);
        AssertFull(doc, styles, reference, new[] { "color" }, "initial");
        for (int i = 0; i < 2; i++)
        {
            toggle(doc, true);
            Assert.That(styles.GetComputedStyle(target).GetPropertyValue("color"), Is.EqualTo(Red), "applied");
            AssertFull(doc, styles, reference, new[] { "color" }, "applied");
            toggle(doc, false);
            Assert.That(styles.GetComputedStyle(target).GetPropertyValue("color"), Is.Not.EqualTo(Red), "reverted");
            AssertFull(doc, styles, reference, new[] { "color" }, "reverted");
        }
    }

    [Test]
    public void ChangesHiddenByALaterRemovalInTheSameBatchStillReachTheAnchor()
    {
        // The anchor is above every changed parent, so only the recorded dependency can reach it.
        var (doc, styles) = Load("body:has(.on){color:red}", "<main>" + Family + "</main>");
        Element a = doc.GetElementById("a")!, a1 = doc.GetElementById("a1")!, a2 = doc.GetElementById("a2")!;
        string Body() => styles.GetComputedStyle(doc.Body!).GetPropertyValue("color");
        a2.ClassName = "on";
        Assert.That(Body(), Is.EqualTo(Red));
        // Before the next read: unmatched, detached from its parent, then the parent detached too.
        a2.ClassName = "";
        a2.Remove();
        a1.Remove();
        a.Remove();
        Assert.That(Body(), Is.Not.EqualTo(Red));
        a2.ClassName = "on";
        a.AppendChild(a2);
        doc.GetElementById("s")!.AppendChild(a);
        Assert.That(Body(), Is.EqualTo(Red));
        a.Remove();
        a2.ClassName = "";
        Assert.That(Body(), Is.Not.EqualTo(Red));
    }

    [Test]
    public void InsertedAndRemovedHoverReachesTheAnchor()
    {
        var (doc, styles) = Load("body:has(.item:hover){color:red}", "<main>" + Family + "</main>");
        var hot = doc.CreateElement("b");
        hot.PseudoState = ElementPseudoState.Hover;
        doc.GetElementById("a2")!.AppendChild(hot);
        Assert.That(styles.GetComputedStyle(doc.Body!).GetPropertyValue("color"), Is.EqualTo(Red));
        hot.Remove();
        Assert.That(styles.GetComputedStyle(doc.Body!).GetPropertyValue("color"), Is.Not.EqualTo(Red));
    }

    // Randomized differential test: selectors combine every invalidation feature with :has() in subject, ancestor,
    // sibling, negated, nested and scoped positions.
    private static readonly string[] Tags = { "div", "p", "section", "fieldset", "input", "bdi" };
    private static readonly string[] Classes = { "a", "b", "c" };
    private static string Pick(Random random, params string[] items) => items[random.Next(items.Length)];
    private static string Simple(Random random, int depth) => random.Next(depth > 1 ? 20 : 24) switch
    {
        0 or 1 or 2 or 3 => "." + Pick(random, Classes),
        4 => "#" + Pick(random, "x", "y"),
        5 => Pick(random, "[data-k]", "[data-k=v]", "[class~=a]", "[style*=left]"),
        6 => Pick(random, ":hover", ":focus", ":focus-within", ":active"),
        7 => Pick(random, ":empty", ":first-child", ":last-child", ":nth-child(2n)", ":only-of-type"),
        8 => Pick(random, ":checked", ":disabled", ":enabled", ":read-only"),
        9 => Pick(random, ":dir(rtl)", ":lang(fr)"),
        10 => ":nth-child(odd of ." + Pick(random, Classes) + ")",
        11 or 12 or 13 => Pick(random, Tags),
        14 or 15 or 16 or 17 or 18 or 19 => "." + Pick(random, Classes),
        20 => ":not(" + Complex(random, depth + 1) + ")",
        21 => ":is(" + Complex(random, depth + 1) + "," + Complex(random, depth + 1) + ")",
        22 => ":where(" + Complex(random, depth + 1) + ")",
        _ => ":nth-last-child(1 of " + Complex(random, depth + 1) + ")",
    };
    private static string Compound(Random random, int depth)
    {
        // At most one simple selector may start with a tag name.
        string first = Simple(random, depth), second = random.Next(5) == 0 ? Simple(random, depth) : "";
        return char.IsLetter(second.FirstOrDefault()) ? first : first + second;
    }
    private static string Complex(Random random, int depth)
        => Compound(random, depth) + (random.Next(3) == 0 ? Pick(random, " ", " > ", " + ", " ~ ") + Compound(random, depth) : "");
    private static string Has(Random random)
        => ":has(" + Pick(random, "", "", "> ", "+ ", "~ ") + Complex(random, 0) + (random.Next(4) == 0 ? "," + Pick(random, "", "> ", "~ ") + Complex(random, 0) : "") + ")";
    private static string Rule(Random random, Element root, string body)
    {
        string anchor = "";
        // A selector matching some but not many elements is one that mutations can toggle.
        for (int attempt = 0; attempt < 40; attempt++)
        {
            anchor = Pick(random, "." + Pick(random, Classes), Pick(random, Tags), "", "[data-k]") + Has(random);
            if (root.QuerySelectorAll(anchor).Length is > 0 and < 6) break;
        }
        return random.Next(10) switch
        {
            0 or 1 or 2 => anchor + body,
            3 => anchor + " " + Compound(random, 1) + body,
            4 => anchor + Pick(random, " + ", " ~ ") + Compound(random, 1) + body,
            5 => "." + Pick(random, Classes) + ":not(" + anchor + ")" + body,
            6 => ":is(" + anchor + " " + Compound(random, 1) + ", #x)" + body,
            7 => "." + Pick(random, Classes) + "{&" + anchor[Math.Max(0, anchor.IndexOf(":has", StringComparison.Ordinal))..] + body + "}",
            8 => anchor + "{& > " + Compound(random, 1) + body + Compound(random, 1) + " &" + body + "}",
            _ => "@scope(" + anchor + "){" + Compound(random, 1) + body + "}",
        };
    }

    private static StyleEngine Reference(Document doc) => new(doc) { IncrementalReconciliation = false };
    private static void AssertFull(Document doc, StyleEngine styles, StyleEngine reference, string[] properties, string because)
    {
        reference.Invalidate();
        foreach (Element element in doc.QuerySelectorAll("*"))
            foreach (string property in properties)
                if (styles.GetComputedStyle(element).GetPropertyValue(property) != reference.GetComputedStyle(element).GetPropertyValue(property))
                    Assert.Fail(because + ": " + property + " of " + element.LocalName + "." + element.ClassName + "#" + element.Id);
    }

    [Test]
    public void RandomMutationsMatchFullReconciliation([Range(0, 79)] int seed)
    {
        var random = new Random(seed);
        // Mostly one rule and one mutation: more of either restyles more, which hides a missed dependency.
        int rules = random.Next(4) == 0 ? 2 + random.Next(3) : 1;
        string[] properties = Enumerable.Range(0, rules).Select(i => "--r" + i).Append("order").ToArray();
        var doc = Import("", "<main><div id=root></div></main>");
        var root = doc.GetElementById("root")!;
        Element Make()
        {
            var element = doc.CreateElement(Pick(random, Tags));
            element.ClassName = Pick(random, "", "a", "b", "c", "a b", "b c");
            if (random.Next(6) == 0) element.SetAttribute("data-k", "v");
            if (element is HTMLInputElement && random.Next(2) == 0) element.SetAttribute("type", "checkbox");
            return element;
        }
        static Element Deepest(List<Element> parents) => parents.MaxBy(e => { int depth = 0; for (Element? n = e; n != null; n = n.ParentElement) depth++; return depth; })!;
        for (int i = 0; i < 25; i++)
        {
            var parents = root.QuerySelectorAll(":not(input)").Cast<Element>().Append(root).ToList();
            // Deep trees keep anchors away from the changed element's parent, which every child change restyles.
            (random.Next(3) == 0 ? parents[random.Next(parents.Count)] : Deepest(parents)).AppendChild(Make());
        }
        string css = string.Join("\n", Enumerable.Range(0, rules).Select(i => Rule(random, root, "{--r" + i + ":1;order:" + (i + 1) + "}")));
        doc.QuerySelector("style")!.TextContent = css;
        var styles = new StyleEngine(doc);
        var reference = Reference(doc);
        AssertFull(doc, styles, reference, properties, css + "\ninitial");
        var detached = new List<Element>();
        for (int round = 0; round < 40; round++)
        {
            var log = new List<string>();
            for (int i = random.Next(2) == 0 ? 1 : 2 + random.Next(3); i > 0; i--)
            {
                var elements = root.QuerySelectorAll("*").Cast<Element>().ToList();
                if (elements.Count < 8) { root.AppendChild(Make()); continue; }
                // Detached elements change too: nothing records it until they are inserted again.
                var target = detached.Count > 0 && random.Next(8) == 0 ? detached[random.Next(detached.Count)] : elements[random.Next(elements.Count)];
                int kind = random.Next(14);
                log.Add(kind + ":" + target.LocalName + "." + target.ClassName);
                switch (kind)
                {
                    case 0: case 1: target.ClassName = Pick(random, "", "a", "b", "c", "a b", "b c"); break;
                    case 2: target.ClassList.Toggle(Pick(random, Classes)); break;
                    case 3: target.Id = Pick(random, "", "x", "y"); break;
                    case 4: if (!target.ToggleAttribute("data-k")) break; target.SetAttribute("data-k", Pick(random, "v", "w")); break;
                    case 5: ((HTMLElement)target).Style.SetProperty(Pick(random, "left", "top"), Pick(random, "1px", "2px", "")); break;
                    case 6:
                        target.PseudoState ^= random.Next(3) switch { 0 => ElementPseudoState.Hover, 1 => ElementPseudoState.Focus, _ => ElementPseudoState.Active };
                        break;
                    case 7: if (target is HTMLInputElement input) input.Checked = !input.Checked; else target.ToggleAttribute("disabled"); break;
                    case 8:
                        string name = Pick(random, "dir", "lang");
                        if (random.Next(3) == 0) target.RemoveAttribute(name);
                        else target.SetAttribute(name, name == "lang" ? Pick(random, "fr", "en") : Pick(random, "auto", "rtl", "ltr"));
                        break;
                    case 9: if (elements.Count > 15 && target.QuerySelectorAll("*").Length < 8) { target.Remove(); detached.Add(target); } break;
                    case 10:
                        var destination = elements[random.Next(elements.Count)];
                        if (!target.Contains(destination)) { destination.InsertBefore(target, random.Next(2) == 0 ? destination.FirstChild : null); detached.Remove(target); }
                        break;
                    case 11: target.InsertBefore(Make(), random.Next(2) == 0 ? target.FirstChild : null); break;
                    case 12: if (target.FirstElementChild == null) target.TextContent = Pick(random, "", "x", "\u05d0"); break;
                    default: if (target.FirstChild is Text text) text.Data = Pick(random, "", "x", "\u05d0"); else target.AppendChild(doc.CreateTextNode("")); break;
                }
            }
            // A partial read flushes changes while leaving other elements stale.
            foreach (Element element in root.QuerySelectorAll("*")) if (random.Next(4) == 0) styles.GetComputedStyle(element);
            if (random.Next(3) == 0) continue;
            AssertFull(doc, styles, reference, properties, css + "\nseed " + seed + " round " + round + " " + string.Join(", ", log));
        }
    }
}
