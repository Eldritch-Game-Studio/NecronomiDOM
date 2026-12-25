using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using NecronomiDom.Dom;
using NecronomiDom.Paint;
using NecronomiDom.Runtime;

namespace NecronomiDomDemo;

/// <summary>Collects the engine's "synchronizations on every frame" warnings. Godot reports them only while a
/// separate render thread is drawing real frames, so headless runs cannot observe them.</summary>
public partial class RenderSyncWarnings : Logger
{
    private readonly object _gate = new();
    private readonly List<string> _messages = new();
    public string[] Messages { get { lock (_gate) return _messages.ToArray(); } }
    public override void _LogError(string function, string file, int line, string code, string rationale,
        bool editorNotify, int errorType, Godot.Collections.Array<ScriptBacktrace> scriptBacktraces)
    {
        string message = code + " " + rationale;
        if (!message.Contains("synchronizations on every frame", StringComparison.Ordinal)) return;
        lock (_gate) if (_messages.Count < 16) _messages.Add(message.Trim());
    }
}

/// <summary>Real-engine regression for retained paint. Moving clips, borders and background images and an animated box
/// style update the existing native paint in place; changed glyph-effect text and structural repaints reuse the
/// same glyph mask/blur targets; and no paint path makes a RenderingServer round trip on every frame.</summary>
public partial class RetainedPaintSmoke : Godot.Node
{
    private const int Frames = 120;
    private static readonly Color Twin = new(0.2f, 0.4f, 0.6f);
    private static readonly Color Restyled = new(0.6f, 0.4f, 0.2f);
    private DocumentHost _host = null!;
    private FontFile? _sourceFont;
    private RenderSyncWarnings? _warnings;
    private readonly EngineErrorLog _errors = new();
    private string _directory = "";
    private int _failures;

    public override async void _Ready()
    {
        OS.AddLogger(_errors);
        try { await Run(); await CompileEveryShader(); }
        catch (Exception error) { _failures++; GD.PushError(error.ToString()); }
        finally
        {
            foreach (Godot.Node child in GetChildren()) child.QueueFree();
            await NextFrames(3);
            Check(IsolationTargetPool.SpareCount == 0, "fixture shutdown drains the isolation target pool");
            if (_sourceFont != null)
            {
                ulong fontId = _sourceFont.GetInstanceId();
                _sourceFont.Dispose(); _sourceFont = null;
                Check(GodotObject.InstanceFromId(fontId) == null, "fixture shutdown frees its imported source font");
            }
            if (_warnings != null) OS.RemoveLogger(_warnings);
            OS.RemoveLogger(_errors);
            CheckShaders();
            if (_directory.Length > 0 && Directory.Exists(_directory)) Directory.Delete(_directory, true);
            GD.Print("RETAINED_PAINT_SMOKE_RESULT " + (_failures == 0 ? "PASS" : "FAIL"));
            GetTree().Quit(_failures == 0 ? 0 : 1);
        }
    }

    /// <summary>Draws with each addon shader, so one the documents above do not use is compiled too.</summary>
    private async Task CompileEveryShader()
    {
        if (!Rendering) return; // The dummy renderer compiles nothing.
        const string root = "res://addons/necronomidom/shaders/";
        var layer = new CanvasLayer(); AddChild(layer);
        string[] shaders = DirAccess.GetFilesAt(root).Where(file => file.EndsWith(".gdshader", StringComparison.Ordinal)).ToArray();
        foreach (string file in shaders)
            layer.AddChild(new ColorRect { Size = new Vector2(8, 8), Material = new ShaderMaterial { Shader = GD.Load<Shader>(root + file) } });
        await CaptureDocument();
        await NextFrames(3);
        layer.QueueFree();
        Check(shaders.Length > 0, $"{shaders.Length} addon shaders drawn");
    }

    private void CheckShaders()
    {
        string[] errors = _errors.ShaderErrors;
        foreach (string error in errors) GD.Print("RETAINED_PAINT_SMOKE shader error: " + error);
        if (Rendering) Check(errors.Length == 0, "every shader compiles with " + RenderingServer.GetCurrentRenderingMethod());
    }

    private async Task NextFrames(int count)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private void Check(bool condition, string label)
    {
        if (!condition) _failures++;
        GD.Print("RETAINED_PAINT_SMOKE " + (condition ? "PASS " : "FAIL ") + label);
    }

    private static bool Rendering => DisplayServer.GetName() != "headless";

    private static string Markup(string keycap) => "<!doctype html><html><head><style>" +
        "html,body,div,p,input{display:flex;flex-direction:column;flex-shrink:0;margin:0;padding:0;border:0 solid black;appearance:none;box-sizing:border-box;font-size:18px;line-height:1.3} " +
        "html,body{width:100%;height:100%;background-color:#202c39;color:white} [hidden]{display:none} " +
        "#card{position:absolute;left:24px;top:24px;width:360px;height:200px;padding:18px;border:2px solid #c0a55c;border-radius:12px;overflow:hidden;background-color:#332e27} " +
        "p{margin-bottom:8px;text-shadow:1px 1px 2px black} " +
        ".title{font-size:24px;-webkit-text-stroke-width:1px;-webkit-text-stroke-color:black} " +
        "#field{position:absolute;left:24px;top:260px;width:360px;height:42px;color:white;background-color:#332e27;text-shadow:1px 1px 2px black} " +
        "#keycap{position:absolute;left:24px;top:340px;width:64px;height:48px;background-image:url('" + keycap + "');background-size:cover;background-repeat:no-repeat;border-radius:8px} " +
        "#frame{position:absolute;left:420px;top:24px;width:120px;height:80px;border:3px solid #c0a55c;border-left-color:#5ab0ff} " +
        "#orb{position:absolute;left:420px;top:140px;width:160px;height:80px;border-radius:50%;overflow:hidden;background-color:#3a6e4c} " +
        ".twin{position:absolute;top:340px;width:80px;height:60px;background-color:#336699} " +
        "#twin-a{left:420px} #twin-b{left:520px;transition:background-color .2s linear} " +
        "#spawned{position:absolute;left:620px;top:340px;width:40px;height:40px;background-color:#b46c39} " +
        "#prefix{position:absolute;left:640px;top:40px;width:40px;height:40px;background-color:#00ffff;opacity:.5} " +
        ".shard{position:absolute;top:440px;width:160px;height:110px;background-color:#d2501e;clip-path:polygon(0 15%,85% 0,100% 85%,20% 100%)} " +
        "#shard-a{left:24px} #shard-b{left:200px} " +
        "#fade{position:absolute;left:420px;top:440px;width:220px;height:120px;opacity:.6} " +
        "#fade div{position:absolute;width:120px;height:100px} #fade-a{background-color:#ff0000} #fade-b{left:60px;top:20px;background-color:#0000ff} " +
        "@media (min-width:1281px){#card{left:25px} #keycap{left:96px;border-radius:16px} #frame{left:421px} #orb{left:421px} #twin-b{background-color:#996633}}" +
        "</style></head><body><div id=\"prefix\" hidden></div><div class=\"shard\" id=\"shard-a\"></div><div class=\"shard\" id=\"shard-b\"></div>" +
        "<div id=\"fade\"><div id=\"fade-a\"></div><div id=\"fade-b\"></div></div>" +
        "<div id=\"card\"><p class=\"title\">Retained card</p><p>Moving clips keep their glyph targets.</p>" +
        "<p>Shadowed text is not repainted from scratch.</p></div><input id=\"field\" value=\"Retained glyphs\" aria-label=\"Glyph effects\">" +
        "<div id=\"keycap\"></div><div id=\"frame\"></div><div id=\"orb\"><p>Ellipse</p></div>" +
        "<div class=\"twin\" id=\"twin-a\"></div><div class=\"twin\" id=\"twin-b\"></div><div id=\"spawned\" hidden></div></body></html>";

    private static string KeycapUrl()
    {
        using var image = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
        image.Fill(new Color(0.1f, 0.7f, 0.2f));
        image.SetPixel(1, 0, new Color(0.9f, 0.2f, 0.1f));
        image.SetPixel(0, 1, new Color(0.1f, 0.3f, 0.9f));
        image.SetPixel(1, 1, new Color(0.9f, 0.8f, 0.1f));
        return "data:image/png;base64," + Marshalls.RawToBase64(image.SavePngToBuffer());
    }

    private HashSet<ulong> PaintTargets() => _host.FindChildren("*", nameof(SubViewport), true, false)
        .Select(node => node.GetInstanceId()).ToHashSet();

    /// <summary>One changed layout per drawn frame; a headless display never draws, so it advances process frames.</summary>
    private async Task Settle(int width)
    {
        _host.Size = new Vector2(width, 720);
        _host.FlushPendingLayout();
        if (Rendering) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        else await NextFrames(1);
    }

    private void IsolationTargetLifecycle()
    {
        var keeper = IsolationTargetPool.Acquire();
        var target = IsolationTargetPool.Acquire();
        ulong viewportId = target.Viewport.GetInstanceId(), contentId = target.Content.GetInstanceId();
        ulong worldId = target.World.GetInstanceId(), textureId = target.Texture.GetInstanceId();
        AddChild(target.Viewport);
        var capture = new Transform2D(0, new Vector2(-17, -23));
        target.Viewport.CanvasTransform = capture;
        target.Viewport.Size = new Vector2I(128, 64);
        var paint = new Node2D();
        ulong paintId = paint.GetInstanceId();
        target.Content.AddChild(paint);
        // Composite predelete can run after its subtree has already exited the tree.
        RemoveChild(target.Viewport);
        IsolationTargetPool.Release(target);
        Check(IsolationTargetPool.IsSpare(viewportId) && !target.Viewport.IsInsideTree()
            && target.Viewport.Size == IsolationTarget.MinimumSize
            && target.Viewport.RenderTargetUpdateMode == SubViewport.UpdateMode.Disabled
            && target.Viewport.CanvasTransform == capture && GodotObject.InstanceFromId(paintId) == null,
            "released isolation targets retain detached canvas state and free painted children");
        int constructed = IsolationTargetPool.ConstructedCount;
        var reused = IsolationTargetPool.Acquire();
        Check(ReferenceEquals(reused, target) && IsolationTargetPool.ConstructedCount == constructed,
            "isolation target reuse keeps the viewport, world, content and texture bundle");
        AddChild(reused.Viewport);
        reused.Viewport.CanvasTransform = new Transform2D(0, new Vector2(-31, -47));
        // Also exercise release while attached, then the last-owner drain of detached spares.
        IsolationTargetPool.Release(reused);
        IsolationTargetPool.Release(keeper);
        Check(IsolationTargetPool.SpareCount == 0 && GodotObject.InstanceFromId(viewportId) == null
            && GodotObject.InstanceFromId(contentId) == null && GodotObject.InstanceFromId(worldId) == null
            && GodotObject.InstanceFromId(textureId) == null,
            "last isolation target release frees detached spares, content roots, worlds and textures");
    }

    private async Task Run()
    {
        // Godot's dummy headless window is 64x64; clip fences intersect it. Give headless runs the drawn size.
        if (!Rendering)
        {
            GetTree().Root.ContentScaleSize = new Vector2I(1440, 1000);
            GetTree().Root.ContentScaleMode = Godot.Window.ContentScaleModeEnum.Viewport;
        }
        IsolationTargetLifecycle();
        _warnings = new RenderSyncWarnings();
        OS.AddLogger(_warnings);
        string path = "user://ui/retained-paint-" + Guid.NewGuid().ToString("N");
        _directory = ProjectSettings.GlobalizePath(path);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "retained.html"), Markup(KeycapUrl()));
        var layer = new CanvasLayer(); AddChild(layer);
        _host = new DocumentHost { DocumentPath = path + "/retained.html" };
        // The fixture owns the cached source wrapper; document shapers borrow it and dispose only their clones.
        // Keep it out of the finalizer queue until every document has retired, then release it before engine shutdown.
        _sourceFont = GD.Load<FontFile>(_host.FontPath) ?? throw new InvalidOperationException("Missing fixture font.");
        layer.AddChild(_host);
        await NextFrames(10);
        if (OS.GetCmdlineUserArgs().Contains("--linear-composition-only"))
        {
            _host.Visible = false;
            await FractionalLinearComposition(path);
            return;
        }
        await Settle(1280);
        await NextFrames(10);

        var runs = _host.DisplayList.Runs;
        Check(runs.OfType<BorderBoxRun>().Any(), "fixture paints an asymmetric border");
        Check(runs.OfType<BackgroundImageRun>().Any(), "fixture paints a clipped background image");
        Check(runs.OfType<BeginRoundedRectClipRun>().Any(), "fixture paints a rounded overflow clip");
        Check(runs.OfType<BeginEllipticalClipRun>().Any(), "fixture paints an elliptical overflow clip");
        Check(runs.OfType<BeginPolygonClipRun>().Count() >= 2 && runs.OfType<BeginOpacityRun>().Any(),
            "fixture paints polygon clip-paths and an opacity group");
        Check(runs.OfType<BoxRun>().Count() >= 2, "fixture paints styled boxes");
        Check(runs.OfType<TextEffectsRun>().Any(run => run.Effects.Shadows.Span.ToArray().Any(shadow => shadow.BlurRadius > 0)),
            "fixture paints blurred glyph shadows");
        var targets = PaintTargets();
        Check(targets.Count > 0, "fixture owns native glyph mask/blur targets");

        int paint = _host.PaintRevision, layout = _host.LayoutRevision;
        // Unmoved clip-path and opacity composites must not recapture because unrelated content moved.
        var statics = _host.FindChildren("*", "", true, false).OfType<PolygonComposite>()
            .Where(context => context is PolygonClipGroup or PolygonOpacityGroup).ToArray();
        int staticCaptures = statics.Sum(context => context.TargetUpdateCount);
        var keycap = runs.OfType<BackgroundImageRun>().First().Clip.Bounds;
        bool moved = false;
        for (int frame = 0; frame < Frames; frame++)
        {
            await Settle(1280 + (frame + 1) % 2);
            moved |= _host.DisplayList.Runs.OfType<BackgroundImageRun>().First().Clip.Bounds != keycap;
        }
        Check(_host.LayoutRevision - layout >= Frames && moved, "geometry changed on every frame");
        Check(_host.PaintRevision == paint, "moving clips, borders, backgrounds and box styles update retained paint in place");
        Check(PaintTargets().SetEquals(targets), "moving content keeps the existing glyph and clip targets");
        // A headless display never sizes isolation targets, so only a drawing display can observe recaptures.
        bool staticsKept = statics.Length >= 3 && statics.Sum(context => context.TargetUpdateCount) == staticCaptures;

        paint = _host.PaintRevision;
        var field = (HTMLInputElement)_host.Document.GetElementById("field")!;
        for (int frame = 0; frame < Frames; frame++)
        {
            field.Value = frame % 2 == 0 ? "Retained glyphs!" : "Retained glyphs";
            await Settle(1280);
        }
        Check(_host.PaintRevision == paint, "changed glyph-effect text updates retained paint in place");
        Check(PaintTargets().SetEquals(targets), "changed glyph-effect text reuses its mask and blur targets");

        paint = _host.PaintRevision;
        var spawned = _host.Document.GetElementById("spawned")!;
        for (int frame = 0; frame < Frames / 2; frame++)
        {
            if (frame % 2 == 0) spawned.RemoveAttribute("hidden"); else spawned.SetAttribute("hidden", "");
            await Settle(1280);
        }
        Check(_host.PaintRevision - paint >= Frames / 2, "topology changes take the structural repaint path");
        Check(PaintTargets().SetEquals(targets), "structural repaint reuses existing glyph and clip targets");

        // A different-kind context inserted before unchanged polygon clips, a rounded clip and an opacity group
        // must not evict their composites: pooled targets are matched by kind, not by position.
        paint = _host.PaintRevision;
        var prefix = _host.Document.GetElementById("prefix")!;
        bool kept = true, grew = false;
        for (int frame = 0; frame < Frames / 2; frame++)
        {
            if (frame % 2 == 0) prefix.RemoveAttribute("hidden"); else prefix.SetAttribute("hidden", "");
            await Settle(1280);
            var current = PaintTargets();
            kept &= current.IsSupersetOf(targets);
            grew |= current.Count > targets.Count;
        }
        Check(_host.PaintRevision - paint >= Frames / 2 && grew, "inserting a different-kind context repaints structurally");
        Check(kept && PaintTargets().SetEquals(targets), "mixed-kind insertion keeps every existing polygon, clip and opacity target");

        // Inline clip-path points and an absolute fill on a childless polygon update the retained clip and fill
        // directly: no layout pass, no structural repaint, and the painted run carries the new values. Documents
        // with text controls keep the full path, so this uses its own small document.
        await RetainedPolygonPaint(path);
        // Moving an absolutely positioned subtree through numeric insets translates its existing boxes and paint.
        await RetainedAbsolutePosition(path);
        // A same-length digit change in a single-line text node replaces its glyph run without relayout.
        await RetainedNumericText(path);
        // A host that rewrites the same inline styles every frame, as world-anchored labels do, allocates almost nothing.
        await IdleInlineStyleWrites(path);
        // Background colour plus URL/gradient image with unequal corners must not abort native paint of the document.
        await UnevenRadiusBackgrounds(path);
        // Opacity, clip, background-image and gradient contexts that appear and disappear across structural rebuilds
        // reuse retained targets.
        await OscillatingIsolationTargets(path);
        // A linear document that mounts empty constructs its composite then, not on the frame it first paints.
        await LinearCompositeBeforeContent(path);

        await Settle(1281);
        await ToSignal(GetTree().CreateTimer(0.4), SceneTreeTimer.SignalName.Timeout);
        await Settle(1281);
        string[] warnings = _warnings.Messages;
        // A hidden or empty linear document drops its device-sized offscreen targets and restores them on show.
        // Runs after the per-frame synchronization sample because its pixel checks read the window back.
        await HiddenDocumentTargets(path);
        await TransparentCanvasPaint();
        await ScaledRoundedBoxEdges(path);
        await FractionalLinearComposition(path);
        foreach (string warning in warnings) GD.Print("RETAINED_PAINT_SMOKE sync warning: " + warning);
        // Godot reports these only from the main thread while a separate render thread draws real frames.
        bool observable = Rendering && !RenderingServer.IsOnRenderThread();
        if (OS.GetCmdlineUserArgs().Contains("--require-render-sync-check"))
            Check(observable, "a drawing display and separate render thread make synchronization observable");
        if (!observable)
        {
            GD.Print("RETAINED_PAINT_SMOKE SKIP render-thread synchronization, capture counts and pixels need a drawing display and --render-thread separate");
            return;
        }
        Check(warnings.Length == 0, "no RenderingServer synchronization on every frame");
        Check(staticsKept, "unmoved clip-path and opacity targets are not recaptured while other content moves");
        using var image = GetViewport().GetTexture().GetImage();
        Color a = image.GetPixel(460, 370), b = image.GetPixel(560, 370);
        Check(Near(a, Twin) && Near(b, Restyled), $"independently restyled boxes keep separate styles (a={a}, b={b})");
        string output = OS.GetCmdlineUserArgs().FirstOrDefault(arg => arg.StartsWith("--proof-out=", StringComparison.Ordinal))?[12..] ?? "";
        if (output.Length > 0)
        {
            Directory.CreateDirectory(output);
            Check(image.SavePng(Path.Combine(output, "retained-paint.png")) == Error.Ok, "screenshot");
        }
    }

    private static bool Near(Color actual, Color expected) => Math.Abs(actual.R - expected.R) < 0.03f
        && Math.Abs(actual.G - expected.G) < 0.03f && Math.Abs(actual.B - expected.B) < 0.03f;

    private async Task RetainedPolygonPaint(string path)
    {
        File.WriteAllText(Path.Combine(_directory, "polygons.html"), "<!doctype html><html><head><style>" +
            "html,body,div{display:block;margin:0;padding:0;border:0;box-sizing:border-box} html,body{width:100%;height:100%;background-color:#202c39} " +
            "#wrap{position:absolute;left:40px;top:40px;width:400px;height:300px;overflow:hidden;opacity:.8} " +
            "#sector{position:absolute;left:20px;top:20px;width:200px;height:160px} #other{position:absolute;left:240px;top:20px;width:60px;height:60px;background-color:#3366aa}" +
            "</style></head><body><div id=\"wrap\"><div id=\"sector\" style=\"clip-path:polygon(0% 0%, 90% 0%, 90% 90%);background-color:rgb(20, 120, 30)\"></div>" +
            "<div id=\"other\"></div></div></body></html>");
        var layer = new CanvasLayer(); AddChild(layer);
        var host = new DocumentHost { DocumentPath = path + "/polygons.html", Size = new Vector2(1280, 720) };
        layer.AddChild(host);
        await NextFrames(10);
        host.FlushPendingLayout();
        await NextFrames(2);
        int paint = host.PaintRevision, layout = host.LayoutRevision, geometry = host.GeometryRevision;
        var targets = host.FindChildren("*", nameof(SubViewport), true, false).Select(node => node.GetInstanceId()).ToHashSet();
        var sector = (HTMLElement)host.Document.GetElementById("sector")!;
        bool painted = true;
        for (int frame = 0; frame < Frames / 2; frame++)
        {
            int red = frame % 2 == 0 ? 10 : 200;
            sector.Style.SetProperty("clip-path", frame % 2 == 0 ? "polygon(0% 10%, 90% 0%, 100% 90%)" : "polygon(0% 0%, 90% 0%, 90% 90%)");
            sector.Style.SetProperty("background-color", $"rgb({red}, 120, 30)");
            host.FlushPendingLayout();
            await NextFrames(1);
            painted &= host.DisplayList.Runs.OfType<PolygonRun>().Any(run => Math.Abs(run.Color.R - red / 255f) < 0.002f);
        }
        Check(host.LayoutRevision == layout && host.PaintRevision == paint && host.GeometryRevision - geometry >= Frames / 2,
            $"inline polygon clip and fill changes skip layout and repaint (layout +{host.LayoutRevision - layout}, paint +{host.PaintRevision - paint}, geometry +{host.GeometryRevision - geometry})");
        Check(painted, "retained polygon fill carries each new color");
        Check(host.FindChildren("*", nameof(SubViewport), true, false).Select(node => node.GetInstanceId()).ToHashSet().SetEquals(targets),
            "retained polygon clip and fill changes keep every target");
        host.QueueFree(); layer.QueueFree();
        await NextFrames(2);
    }

    private async Task RetainedAbsolutePosition(string path)
    {
        File.WriteAllText(Path.Combine(_directory, "positions.html"), "<!doctype html><html><head><style>" +
            "html,body,div{display:block;margin:0;padding:0;border:0;box-sizing:border-box} html,body{width:100%;height:100%;background-color:#202c39} " +
            "#track{position:absolute;left:40px;top:40px;width:600px;height:200px;overflow:hidden;background-color:#1a2430} " +
            "#marker{position:absolute;width:120px;height:80px;background-color:#c0a55c} " +
            "#bar{display:flex;width:100px;height:20px;background-color:#3366aa} " +
            "#dot{position:absolute;left:10px;top:40px;width:16px;height:16px;background-color:#aa3333}" +
            "</style></head><body><div id=\"track\"><div id=\"marker\" style=\"left:20px;top:20px;right:auto;bottom:auto\">" +
            "<div id=\"bar\"></div><div id=\"dot\"></div></div></div></body></html>");
        var layer = new CanvasLayer(); AddChild(layer);
        var host = new DocumentHost { DocumentPath = path + "/positions.html", Size = new Vector2(1280, 720) };
        layer.AddChild(host);
        await NextFrames(10);
        host.FlushPendingLayout();
        await NextFrames(2);
        int paint = host.PaintRevision, layout = host.LayoutRevision, geometry = host.GeometryRevision;
        var marker = (HTMLElement)host.Document.GetElementById("marker")!;
        bool moved = true;
        for (int frame = 0; frame < Frames / 2; frame++)
        {
            int left = 27 + frame * 7;
            marker.Style.SetProperty("left", left + "px");
            host.FlushPendingLayout();
            await NextFrames(1);
            var dot = host.DisplayList.Boxes.First(box => box.Element.Id == "dot").Bounds;
            moved &= Math.Abs(dot.X - (40 + left + 10)) < 0.01;
        }
        Check(host.LayoutRevision == layout && host.PaintRevision == paint && host.GeometryRevision - geometry >= Frames / 2,
            $"absolute inset moves translate the subtree without layout or repaint (layout +{host.LayoutRevision - layout}, paint +{host.PaintRevision - paint}, geometry +{host.GeometryRevision - geometry})");
        Check(moved, "translated descendants land where a fresh layout would place them");
        host.QueueFree(); layer.QueueFree();
        await NextFrames(2);
    }

    private async Task UnevenRadiusBackgrounds(string path)
    {
        File.WriteAllText(Path.Combine(_directory, "uneven.html"), "<!doctype html><html><head><style>" +
            "html,body,div{display:block;margin:0;padding:0;border:0;box-sizing:border-box} html,body{width:100%;height:100%;background-color:#202c39} " +
            "div{position:absolute;top:40px;width:100px;height:60px} " +
            "#url{left:40px;border-radius:4px 12px 0 8px;background-color:#336699;background-image:url('" + KeycapUrl() + "');background-size:cover;background-repeat:no-repeat} " +
            "#grad{left:160px;border-radius:4px 12px 0 8px;background-color:#336699;background-image:linear-gradient(90deg,#ff0000,#0000ff)} " +
            "#solid{left:280px;background-color:#ff0000}" +
            "</style></head><body><div id=\"url\"></div><div id=\"grad\"></div><div id=\"solid\"></div></body></html>");
        var layer = new CanvasLayer(); AddChild(layer);
        var host = new DocumentHost { DocumentPath = path + "/uneven.html", Size = new Vector2(1280, 720) };
        layer.AddChild(host);
        await NextFrames(10);
        // Two uneven colour layers and the solid sibling; a throwing border run would stop paint before any of them.
        Check(host.PaintRevision > 0 && host.PaintedBoxCount >= 3 && host.PaintedImageRunCount >= 1,
            $"uneven-radius colour, image and gradient backgrounds paint with their sibling (boxes {host.PaintedBoxCount}, images {host.PaintedImageRunCount})");
        host.QueueFree(); layer.QueueFree();
        await NextFrames(2);
    }

    private async Task IdleInlineStyleWrites(string path)
    {
        File.WriteAllText(Path.Combine(_directory, "idle.html"), "<!doctype html><html><head><style>" +
            "html,body,div{display:block;margin:0;padding:0;border:0;box-sizing:border-box} html,body{width:100%;height:100%;background-color:#202c39;color:white} " +
            ".label{position:absolute;left:0;top:0;width:160px;height:40px;background-color:#332e27;border-radius:8px}" +
            "</style></head><body><div class=\"label\" id=\"a\"></div><div class=\"label\" id=\"b\"></div><div class=\"label\" id=\"c\"></div></body></html>");
        var layer = new CanvasLayer(); AddChild(layer);
        var host = new DocumentHost { DocumentPath = path + "/idle.html", Size = new Vector2(1280, 720) };
        layer.AddChild(host);
        await NextFrames(10);
        var labels = new[] { "a", "b", "c" }.Select(id => (HTMLElement)host.Document.GetElementById(id)!).ToArray();
        string[] transforms = { "translate(120.5px, 64.25px)", "translate(480px, 200.75px)", "translate(800.125px, 320px)" };
        void Write()
        {
            for (int i = 0; i < labels.Length; i++)
            {
                labels[i].Style.SetProperty("transform", transforms[i]);
                labels[i].Style.SetProperty("opacity", "0.9");
            }
            host.FlushPendingLayout();
        }
        for (int frame = 0; frame < 10; frame++) { Write(); await NextFrames(1); }
        int paint = host.PaintRevision, layout = host.LayoutRevision;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int frame = 0; frame < Frames; frame++) { Write(); await NextFrames(1); }
        long perFrame = (GC.GetAllocatedBytesForCurrentThread() - before) / Frames;
        GD.Print($"RETAINED_PAINT_SMOKE idle inline writes: {perFrame} managed bytes per frame on the main thread");
        Check(host.LayoutRevision == layout && host.PaintRevision == paint, "rewriting unchanged inline styles is not a document change");
        // Six unchanged writes, a flush and the host's own frame used to allocate tens of kilobytes per frame.
        Check(perFrame < 2048, $"an idle document with per-frame inline writes allocates almost nothing ({perFrame} B/frame)");
        host.QueueFree(); layer.QueueFree();
        await NextFrames(2);
    }

    private async Task RetainedNumericText(string path)
    {
        File.WriteAllText(Path.Combine(_directory, "numbers.html"), "<!doctype html><html><head><style>" +
            "html,body,div,p{display:block;margin:0;padding:0;border:0;box-sizing:border-box} html,body{width:100%;height:100%;background-color:#202c39;color:white} " +
            "#hud{position:absolute;left:40px;top:40px;width:400px;height:120px;font-size:24px;line-height:32px} " +
            "#speed{position:absolute;left:10px;top:10px;width:300px} #shadowed{position:absolute;left:10px;top:60px;width:300px;text-shadow:1px 1px 2px black}" +
            "</style></head><body><div id=\"hud\"><p id=\"speed\">SPD 12.3</p><p id=\"shadowed\">18%</p></div></body></html>");
        var layer = new CanvasLayer(); AddChild(layer);
        var host = new DocumentHost { DocumentPath = path + "/numbers.html", Size = new Vector2(1280, 720) };
        layer.AddChild(host);
        await NextFrames(10);
        host.FlushPendingLayout();
        await NextFrames(2);
        int paint = host.PaintRevision, layout = host.LayoutRevision;
        var targets = host.FindChildren("*", nameof(SubViewport), true, false).Select(node => node.GetInstanceId()).ToHashSet();
        var speed = host.Document.GetElementById("speed")!;
        var shadowed = host.Document.GetElementById("shadowed")!;
        bool painted = true;
        for (int frame = 0; frame < Frames / 2; frame++)
        {
            string value = "SPD " + (10 + frame % 90).ToString("00") + "." + (frame % 10);
            string percent = (10 + (frame * 7) % 90).ToString("00") + "%";
            speed.TextContent = value;
            shadowed.TextContent = percent;
            host.FlushPendingLayout();
            await NextFrames(1);
            var texts = host.DisplayList.Runs.Select(run => run is TextEffectsRun effects ? effects.Text : run).OfType<TextRun>().Select(run => run.Text).ToArray();
            painted &= texts.Contains(value) && texts.Contains(percent);
        }
        Check(host.LayoutRevision == layout && host.PaintRevision == paint,
            $"same-length digit changes replace glyph runs without layout or repaint (layout +{host.LayoutRevision - layout}, paint +{host.PaintRevision - paint})");
        Check(painted, "updated digit runs carry each new value");
        Check(host.FindChildren("*", nameof(SubViewport), true, false).Select(node => node.GetInstanceId()).ToHashSet().SetEquals(targets),
            "digit changes keep shadowed text glyph targets");
        host.QueueFree(); layer.QueueFree();
        await NextFrames(2);
    }

    private async Task OscillatingIsolationTargets(string path)
    {
        var css = new System.Text.StringBuilder("html,body,div{display:block;margin:0;padding:0;border:0;box-sizing:border-box}" +
            "html,body{width:100%;height:100%;background-color:#243343}");
        var body = new System.Text.StringBuilder();
        for (int i = 0; i < 12; i++)
        {
            css.Append($"#e{i}{{position:absolute;left:{i % 6 * 16}%;top:{i / 6 * 40}%;width:14%;height:20%;background-color:rgb({60 + i * 15},{200 - i * 10},{90 + i * 7})}}");
            body.Append($"<div id=\"e{i}\"><div style=\"position:absolute;left:10%;top:10%;width:60%;height:60%;background-color:#f0d070\"></div></div>");
        }
        // Wider than 1280 px: six boxes fade, two clip their child, and a background image, a gradient and an
        // elliptical clip leave display:none, so contexts appear and disappear each toggle.
        css.Append("#bg,#grad,#orb{position:absolute;top:82%;width:10%;height:14%;display:none} " +
            $"#bg{{left:0;background-image:url('{KeycapUrl()}');background-size:100% 100%;background-repeat:no-repeat}} " +
            "#grad{left:20%;background-image:linear-gradient(90deg,#ff0000,#0000ff)} " +
            "#orb{left:40%;border-radius:50%;overflow:hidden;background-color:#3a6e4c}");
        body.Append("<div id=\"bg\"></div><div id=\"grad\"></div><div id=\"orb\">" +
            "<div style=\"position:absolute;left:0;top:0;width:100%;height:100%;background-color:#f0d070\"></div></div>");
        css.Append("@media (min-width:1281px){#e0,#e2,#e4,#e6,#e8,#e10{opacity:.5} #e1,#e3{overflow:hidden;border-radius:12px} #bg,#grad,#orb{display:block}}");
        File.WriteAllText(Path.Combine(_directory, "contexts.html"), "<!doctype html><html><head><style>" + css + "</style></head><body>" + body + "</body></html>");
        var layer = new CanvasLayer(); AddChild(layer);
        var host = new DocumentHost { DocumentPath = path + "/contexts.html", Size = new Vector2(1280, 720) };
        layer.AddChild(host);
        await NextFrames(10);
        var seen = new HashSet<ulong>();
        int Live()
        {
            var ids = host.FindChildren("*", nameof(SubViewport), true, false).Select(node => node.GetInstanceId()).ToArray();
            seen.UnionWith(ids);
            return ids.Length;
        }
        async Task Toggle(bool wide)
        {
            host.Size = new Vector2(wide ? 1281 : 1280, 720);
            host.FlushPendingLayout();
            await NextFrames(1);
        }
        await Toggle(true); int wideLive = Live();
        var wideRuns = host.DisplayList.Runs;
        bool wideKinds = wideRuns.OfType<BackgroundImageRun>().Any() && wideRuns.OfType<GradientRun>().Any()
            && wideRuns.OfType<BeginEllipticalClipRun>().Any();
        await Toggle(false); int narrowLive = Live();
        var narrowRuns = host.DisplayList.Runs;
        Check(wideKinds && !narrowRuns.OfType<BackgroundImageRun>().Any() && !narrowRuns.OfType<GradientRun>().Any()
            && !narrowRuns.OfType<BeginEllipticalClipRun>().Any(),
            "background-image, gradient and elliptical clip contexts appear only in the wide layout");
        int known = seen.Count, paint = host.PaintRevision;
        for (int cycle = 0; cycle < 24; cycle++)
        {
            await Toggle(true); Live();
            await Toggle(false); Live();
        }
        Check(wideLive > narrowLive && host.PaintRevision - paint >= 48,
            $"context count oscillates across structural rebuilds ({wideLive} wide vs {narrowLive} narrow targets)");
        Check(seen.Count == known, $"oscillating contexts reuse retained isolation targets ({seen.Count - known} new viewports)");
        host.QueueFree(); layer.QueueFree();
        await NextFrames(3);
        // Detached spare targets are not in the tree; withdrawing the document frees each one or leaves it detached
        // in the bounded process-wide pool.
        Check(seen.All(id => GodotObject.InstanceFromId(id) == null || IsolationTargetPool.IsSpare(id))
            && IsolationTargetPool.SpareCount <= IsolationTargetPool.Capacity, "withdrawing the document frees or pools retained spare targets");
        // A document that opens after another closed takes the released targets instead of constructing SubViewports,
        // each of which waits for the render thread.
        int constructed = IsolationTargetPool.ConstructedCount;
        layer = new CanvasLayer(); AddChild(layer);
        host = new DocumentHost { DocumentPath = path + "/contexts.html", Size = new Vector2(1280, 720) };
        layer.AddChild(host);
        await NextFrames(10);
        await Toggle(true);
        int reopenedLive = host.FindChildren("*", nameof(SubViewport), true, false).Count;
        Check(reopenedLive == wideLive && IsolationTargetPool.ConstructedCount == constructed,
            $"reopening a document reuses released isolation targets ({IsolationTargetPool.ConstructedCount - constructed} new viewports)");
        host.QueueFree(); layer.QueueFree();
        await NextFrames(3);
    }

    private async Task LinearCompositeBeforeContent(string path)
    {
        File.WriteAllText(Path.Combine(_directory, "late.html"), "<!doctype html><html><head><style>" +
            "html,body,div{display:block;margin:0;padding:0;border:0;box-sizing:border-box} html,body{width:100%;height:100%} " +
            "#root{position:absolute;left:40px;top:40px;width:300px;height:120px;background-color:#2c3a4c} #root.gone{display:none}" +
            "</style></head><body><div id=\"root\" class=\"gone\"></div></body></html>");
        var layer = new CanvasLayer(); AddChild(layer);
        var host = new DocumentHost { DocumentPath = path + "/late.html", Size = new Vector2(1280, 720), LinearComposition = true };
        layer.AddChild(host);
        await NextFrames(10);
        host.FlushPendingLayout();
        await NextFrames(1);
        HashSet<ulong> Targets() => host.FindChildren("*", nameof(SubViewport), true, false).Select(node => node.GetInstanceId()).ToHashSet();
        var mounted = Targets();
        bool empty = !host.DisplayList.RequiresRasterization;
        host.Document.GetElementById("root")!.ClassList.Remove("gone");
        host.FlushPendingLayout();
        await NextFrames(1);
        Check(empty && mounted.Count == 1 && host.DisplayList.RequiresRasterization && Targets().SetEquals(mounted),
            $"an empty linear document constructs its composite when mounted, not when it first paints ({mounted.Count} mounted targets)");
        host.QueueFree(); layer.QueueFree();
        await NextFrames(3);
    }

    private async Task ScaledRoundedBoxEdges(string path)
    {
        File.WriteAllText(Path.Combine(_directory, "box-edges.html"), "<!doctype html><html><head><style>" +
            "html,body,div{display:block;margin:0;padding:0;border:0;box-sizing:border-box} " +
            "html,body{width:100%;height:100%;background-color:rgb(22,56,72);color:rgb(245,232,204)} " +
            ".scale{position:absolute;top:0;width:1040px;height:460px;transform-origin:0 0;transform:scale(.3826)} " +
            ".pool{position:absolute;left:178.5px;top:0;width:208px;height:377px;border-radius:420px;background-color:rgba(255,206,138,.05)} " +
            "#matched .pool{border-color:rgba(255,206,138,.05)} #opaque .pool{background-color:rgb(255,206,138)} " +
            "#bordered .pool{background-color:blue;border:8px solid rgba(255,0,0,0)}" +
            "</style></head><body><div class=\"scale\" style=\"left:0\"><div class=\"pool\"></div></div>" +
            "<div id=\"matched\" class=\"scale\" style=\"left:240px\"><div class=\"pool\"></div></div>" +
            "<div id=\"opaque\" class=\"scale\" style=\"left:480px\"><div class=\"pool\"></div></div>" +
            "<div id=\"bordered\" class=\"scale\" style=\"left:720px\"><div class=\"pool\"></div></div></body></html>");
        var layer = new CanvasLayer { Layer = 20 }; AddChild(layer);
        var host = new DocumentHost { DocumentPath = path + "/box-edges.html", Size = new Vector2(1280, 720), LinearComposition = true };
        layer.AddChild(host);
        await NextFrames(10);
        host.FlushPendingLayout();
        await CaptureDocument();
        Check(host.DisplayList.Runs.OfType<BoxRun>().Any(run => run.Style.BorderWidth == 0 && run.Style.Radius > 0),
            "fractionally scaled linear fixture uses borderless rounded BoxRuns");
        if (Rendering)
        {
            using var image = GetViewport().GetTexture().GetImage();
            Color backdrop = image.GetPixel(20, 70), fill = image.GetPixel(108, 70);
            bool bounded = true, matches = true;
            for (int y = 0; y < 148; y++)
            for (int x = 64; x < 152; x++)
            {
                Color pixel = image.GetPixel(x, y);
                bounded &= pixel.R8 >= backdrop.R8 - 1 && pixel.R8 <= fill.R8 + 1
                    && pixel.G8 >= backdrop.G8 - 1 && pixel.G8 <= fill.G8 + 1
                    && pixel.B8 >= backdrop.B8 - 1 && pixel.B8 <= fill.B8 + 1;
                matches &= Near(pixel, image.GetPixel(x + 240, y));
            }
            Check(fill.R8 > backdrop.R8 + 10 && bounded,
                $"borderless rounded edge stays between backdrop and translucent fill (backdrop={backdrop}, fill={fill})");
            Check(matches, "zero-width border ignores currentcolor, matching a border-color-equals-fill box");
            Color edge = image.GetPixel(548, 70), solid = image.GetPixel(588, 70);
            Check(edge.R8 > backdrop.R8 + 10 && edge.R8 < solid.R8 - 10,
                $"AA spans a screen pixel at scale .3826 (edge={edge}, solid={solid})");
            Color innerEdge = image.GetPixel(791, 70);
            Check(innerEdge.R8 <= backdrop.R8 + 1 && innerEdge.B8 > backdrop.B8 + 10,
                $"transparent red border cannot tint the blue fill's AA transition ({innerEdge})");
        }
        host.QueueFree(); layer.QueueFree();
        await NextFrames(3);
    }

    private async Task TransparentCanvasPaint()
    {
        if (!Rendering) return; // The dummy display has no device extent or pixels.
        var layer = new CanvasLayer { Layer = 20 };
        AddChild(layer);
        var paint = new DocumentPaint { LinearComposition = true };
        layer.AddChild(paint);
        using var fonts = new NativeFontFamilies("sans-serif", "", new Godot.Collections.Dictionary<string, string>(), []);
        using var images = new NativeImageSource { LinearComposition = true };
        var size = GetViewport().GetVisibleRect().Size;
        var canvas = new BoxRun(new Rect(0, 0, size.X, size.Y), default);
        var badge = new BoxRun(new Rect(82, 69, 91, 37), new(new Rgba(.25f, .8f, .4f, .8f), default, 0, 6));
        var list = new DisplayList();
        list.Runs.Add(badge);
        paint.Rebuild(list, fonts, images);
        byte[]? badgeOnly = await CaptureDocument();
        list.Runs.Insert(0, canvas);
        paint.Rebuild(list, fonts, images);
        var composite = paint.GetChildren().OfType<LinearDocumentComposite>().Single();
        byte[]? transparent = await CaptureDocument();
        Check(composite.TargetCapacity.X <= 112 && composite.TargetCapacity.Y <= 64 &&
            transparent != null && badgeOnly != null && transparent.AsSpan().SequenceEqual(badgeOnly),
            "transparent canvas keeps the linear backing target bounded by the badge and preserves the pixels");

        int revision = paint.RebuildRevision;
        list.Runs[0] = canvas with { Style = new(new Rgba(.7f, .15f, .1f, .7f), default, 0, 0) };
        paint.Rebuild(list, fonts, images);
        byte[]? opaque = await CaptureDocument();
        Check(paint.RebuildRevision == revision && composite.DevicePaintBounds.Size.X >= size.X &&
            opaque != null && transparent != null && !opaque.AsSpan().SequenceEqual(transparent),
            "retained color changes can give a formerly transparent canvas visible pixels");

        list.Runs[0] = canvas;
        paint.Rebuild(list, fonts, images);
        byte[]? restored = await CaptureDocument();
        Check(composite.DevicePaintBounds.Size.X <= 94 && restored != null && badgeOnly != null &&
            restored.AsSpan().SequenceEqual(badgeOnly),
            "returning to transparent restores the original pixels and cropped compositing bounds");
        layer.QueueFree();
        await NextFrames(3);
    }

    private async Task HiddenDocumentTargets(string path)
    {
        File.WriteAllText(Path.Combine(_directory, "hidden.html"), "<!doctype html><html><head><style>" +
            "html,body,div,p{display:block;margin:0;padding:0;border:0;box-sizing:border-box} " +
            "html,body{width:100%;height:100%;color:white;font-size:20px} #root{position:absolute;left:0;top:0;width:100%;height:100%;background-color:#18202a} #root.gone{display:none} " +
            "#panel{position:absolute;left:60px;top:60px;width:420px;height:240px;border-radius:16px;overflow:hidden;background-color:#2c3a4c} " +
            "#fade{position:absolute;left:520px;top:60px;width:200px;height:160px;opacity:.5;background-color:#c0a55c} " +
            "#label{position:absolute;left:20px;top:20px;width:300px}" +
            "</style></head><body><div id=\"root\"><div id=\"panel\"><p id=\"label\">Hidden target</p></div><div id=\"fade\"></div></div></body></html>");
        var layer = new CanvasLayer(); AddChild(layer);
        var host = new DocumentHost { DocumentPath = path + "/hidden.html", Size = new Vector2(1280, 720), LinearComposition = true };
        layer.AddChild(host);
        await NextFrames(10);
        host.FlushPendingLayout();
        await Frame(); await Frame();
        PolygonComposite[] Composites() => host.FindChildren("*", "", true, false).OfType<PolygonComposite>().ToArray();
        long Area() => Composites().Sum(c => (long)c.TargetCapacity.X * c.TargetCapacity.Y);
        bool Released() => Composites().All(c => c.TargetCapacity == new Vector2I(2, 2));
        ulong Memory() => RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TextureMemUsed);
        var label = host.Document.GetElementById("label")!;
        long shownArea = Area();
        // Headless Godot draws into a 64x64 dummy window, so only a drawing display has full-size targets.
        Check(Composites().Length >= 3 && (!Rendering || Composites().Max(c => (long)c.TargetCapacity.X * c.TargetCapacity.Y) >= 1280L * 720),
            $"linear document owns a full-size target ({Composites().Length} composites, {shownArea} target pixels)");
        byte[]? shown = await CaptureDocument();
        ulong shownMemory = Memory();

        async Task CheckHiddenAndRestored(string how, Action hide, Action show)
        {
            hide();
            // Texture frees are applied by the render thread; read memory after a frame issued since hiding.
            await CaptureDocument();
            ulong hiddenMemory = Memory();
            Check(Released(), $"{how}: every offscreen target drops to its minimum size");
            // Changes while hidden must not regrow targets; the final document equals the shown one.
            label.TextContent = "Changed while hidden"; host.FlushPendingLayout();
            label.TextContent = "Hidden target"; host.FlushPendingLayout();
            await Frame();
            Check(Released(), $"{how}: document changes while hidden do not regrow targets");
            // Showing measures, regrows and requests captures synchronously, before the next frame is issued.
            ulong start = Time.GetTicksUsec();
            show();
            double showMs = (Time.GetTicksUsec() - start) / 1000.0;
            byte[]? first = await CaptureDocument();
            GD.Print($"RETAINED_PAINT_SMOKE {how}: show() took {showMs:F2} ms on the main thread; " +
                $"texture memory {shownMemory / 1048576.0:F1} -> {hiddenMemory / 1048576.0:F1} MiB while hidden");
            Check(Area() >= shownArea, $"{how}: showing restores full-size targets");
            if (Rendering)
            {
                Check(shownMemory - hiddenMemory >= (ulong)(1280L * 720 * 4),
                    $"{how}: hidden document releases texture memory ({(shownMemory - hiddenMemory) / 1048576.0:F1} MiB)");
                Check(first != null && shown != null && first.AsSpan().SequenceEqual(shown),
                    $"{how}: the first frame after showing matches the document before hiding");
            }
        }
        await CheckHiddenAndRestored("host hidden", () => host.Visible = false, () => host.Visible = true);
        await CheckHiddenAndRestored("parent layer hidden", () => layer.Visible = false, () => layer.Visible = true);
        await CheckHiddenAndRestored("empty document",
            () => { host.Document.GetElementById("root")!.ClassList.Add("gone"); host.FlushPendingLayout(); },
            () => { host.Document.GetElementById("root")!.ClassList.Remove("gone"); host.FlushPendingLayout(); });
        host.QueueFree(); layer.QueueFree();
        await NextFrames(3);
    }

    private async Task Frame()
    {
        if (Rendering) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        else await NextFrames(1);
    }

    /// <summary>Captures the first frame whose draw was issued after the caller's last change. With a separate
    /// render thread, frame_post_draw can still belong to a frame queued before that change; reading the texture
    /// synchronizes with the render thread, so it returns that first frame's finished pixels.</summary>
    private async Task<byte[]?> CaptureDocument()
    {
        // A headless display never draws a frame; there is nothing to read back.
        if (!Rendering) { await NextFrames(1); return null; }
        int issued = Engine.GetFramesDrawn();
        while (Engine.GetFramesDrawn() <= issued) await NextFrames(1);
        using var image = GetViewport().GetTexture().GetImage();
        return image.GetRegion(new Rect2I(0, 0, 1280, 720)).GetData();
    }
}
