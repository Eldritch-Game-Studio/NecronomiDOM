using NecronomiDom.Css.Cascade;
using NecronomiDom.Dom;
using NecronomiDom.Html;
using NecronomiDom.Url;
using NUnit.Framework;

namespace NecronomiDom.Tests.Cascade;

/// <summary>Toggling inert restyles nothing unless a style can observe the attribute.</summary>
[TestFixture]
public sealed class StyleInertInvalidationTests
{
    private const string Green = "rgb(0, 128, 0)";

    private static (Document Document, StyleEngine Styles) Load(string css, string style = "")
    {
        var document = HtmlImporter.Import("<!doctype html><style>" + css + "</style><body><div id=a style='" + style +
            "'><p id=b>x</p></div><p id=c>y</p></body>", "inert", WebUrl.Parse("res:///inert.html")!).Document;
        var styles = new StyleEngine(document);
        StyleAll(document, styles);
        return (document, styles);
    }
    private static void StyleAll(Document document, StyleEngine styles)
    {
        foreach (Element element in document.QuerySelectorAll("*")) styles.GetComputedStyle(element).GetPropertyValue("color");
    }

    [Test]
    public void TogglingInertOnTheRootRestylesNothing()
    {
        var (document, styles) = Load("button:disabled { color: green } p { width: 1px }");
        var root = (HTMLElement)document.DocumentElement!;
        foreach (bool inert in new[] { true, false })
        {
            long before = styles.ComputedEntryCount;
            root.Inert = inert; StyleAll(document, styles);
            Assert.That(styles.ComputedEntryCount - before, Is.Zero, "inert " + inert);
        }
    }

    [TestCase("[inert] p { color: green }")]
    [TestCase("div:not([INERT]) p { color: red } div p { color: green }")]
    [TestCase("div:has(p) { } [inert] { & p { color: green } }")]
    [TestCase("@scope ([inert]) { p { color: green } }")]
    public void AStyleThatNamesInertFollowsIt(string css)
    {
        var (document, styles) = Load(css);
        var target = (HTMLElement)document.GetElementById("a")!;
        target.Inert = true;
        Assert.That(styles.GetComputedStyle(document.GetElementById("b")!).GetPropertyValue("color"), Is.EqualTo(Green));
        target.Inert = false;
        string fresh = new StyleEngine(document).GetComputedStyle(document.GetElementById("b")!).GetPropertyValue("color");
        Assert.That(styles.GetComputedStyle(document.GetElementById("b")!).GetPropertyValue("color"), Is.EqualTo(fresh));
    }

    [TestCase("div { width: attr(inert px, 7px) }", "")]
    [TestCase("", "width: attr(inert px, 7px)")]
    public void AValueThatReadsInertFollowsIt(string css, string style)
    {
        var (document, styles) = Load(css, style);
        var target = document.GetElementById("a")!;
        Assert.That(styles.GetComputedStyle(target).GetPropertyValue("width"), Is.EqualTo("7px"));
        target.SetAttribute("inert", "9");
        Assert.That(styles.GetComputedStyle(target).GetPropertyValue("width"), Is.EqualTo("9px"));
    }
}
