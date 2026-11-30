using System.Linq;
using NecronomiDom.Paint;
using NUnit.Framework;

namespace NecronomiDom.Tests.Dom;

public sealed partial class FlowPositionedInputTests
{
    private const string UnevenTileCss = "#tile{width:100px;height:60px;border-radius:4px 12px 0 8px;background-color:#336699;"
        + "background-repeat:no-repeat}#solid{width:100px;height:60px;background-color:red}";

    // Mirrors BorderPaintStore.Validate: one invalid side throws in native paint and blanks the whole document.
    private static void AssertNativeSides(BorderBoxRun run)
    {
        foreach (var side in new[] { run.Borders.Top, run.Borders.Right, run.Borders.Bottom, run.Borders.Left })
        {
            Assert.That(side.Style, Is.AnyOf("solid", "none", "hidden"), "native border paint rejects this side style");
            if (side.Style is "none" or "hidden") Assert.That(side.Width, Is.Zero);
        }
    }

    private static void AssertUnevenTileAndSiblingPaint(DisplayList display)
    {
        var color = display.Runs.OfType<BorderBoxRun>().Single();
        Assert.That(color.Background.A, Is.EqualTo(1)); Assert.That(color.Background.B, Is.EqualTo(0.6f).Within(1e-6));
        Assert.That(color.Radii.TopRight, Is.EqualTo(new BorderCorner(12, 12)));
        Assert.That(color.Radii.BottomRight, Is.EqualTo(new BorderCorner(0, 0)));
        AssertNativeSides(color);
        Assert.That(display.Runs.OfType<BoxRun>().Any(run => run.Style.Background == new Rgba(1, 0, 0, 1)),
            "the solid sibling still paints");
    }

    [Test]
    public void UrlBackgroundWithUnevenRadiiEmitsNativeAdmissibleColorLayer()
    {
        var (_, input, display) = Fixture("<div id=tile></div><div id=solid></div>",
            UnevenTileCss + "#tile{background-image:url(images/icon.png);background-size:cover}", new BackgroundResources());
        using var owner = input;
        AssertUnevenTileAndSiblingPaint(display);
        var image = display.Runs.OfType<BackgroundImageRun>().Single();
        Assert.That(image.Clip.Radii.TopLeft, Is.EqualTo(new BorderCorner(4, 4)));
        Assert.That(image.Clip.Radii.BottomLeft, Is.EqualTo(new BorderCorner(8, 8)));
    }

    [Test]
    public void GradientBackgroundWithUnevenRadiiEmitsNativeAdmissibleColorLayer()
    {
        var (_, input, display) = Fixture("<div id=tile></div><div id=solid></div>",
            UnevenTileCss + "#tile{background-image:linear-gradient(90deg,red,blue)}");
        using var owner = input;
        AssertUnevenTileAndSiblingPaint(display);
        Assert.That(display.Runs.OfType<GradientRun>().Single().Clip.Radii.TopRight, Is.EqualTo(new BorderCorner(12, 12)));
    }
}
