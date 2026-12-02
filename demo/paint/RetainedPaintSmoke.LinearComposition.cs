using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using NecronomiDom.Dom;
using NecronomiDom.Runtime;

namespace NecronomiDomDemo;

public partial class RetainedPaintSmoke
{
    private async Task FractionalLinearComposition(string path)
    {
        if (!Rendering) return;
        string output = OS.GetCmdlineUserArgs().FirstOrDefault(arg => arg.StartsWith("--proof-out=", StringComparison.Ordinal))?[12..] ?? "";
        if (output.Length > 0) Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(_directory, "linear-bounds.html"), "<!doctype html><html><head><style>" +
            "html,body,div{display:flex;margin:0;padding:0;border:0;box-sizing:border-box} html,body{width:100%;height:100%} " +
            ".panel{display:none;position:absolute;background-color:#2b211c} #hud{display:flex;opacity:0;left:12px;top:12px;width:640px;height:71px} " +
            "#reply{left:1145px;top:655px;width:674px;height:160px} #subtitle{left:300px;top:960px;width:1400px;height:60px} " +
            "#edge{left:-12px;top:-12px;width:24px;height:24px} #corner{right:-12px;bottom:-12px;width:24px;height:24px}" +
            "</style></head><body><div id=\"hud\" class=\"panel\"></div><div id=\"reply\" class=\"panel\"></div>" +
            "<div id=\"subtitle\" class=\"panel\"></div><div id=\"edge\" class=\"panel\"></div><div id=\"corner\" class=\"panel\"></div></body></html>");
        var window = GetWindow();
        Vector2I previous = window.Size;
        var backdropLayer = new CanvasLayer { Layer = 200 }; AddChild(backdropLayer);
        var backdrop = new ColorRect { Color = new Color(.65f, .55f, .52f, 1) }; backdropLayer.AddChild(backdrop);
        var layer = new CanvasLayer { Layer = 201 }; AddChild(layer);
        using var texture = window.GetTexture();
        try
        {
            foreach (Vector2I size in new[] { new Vector2I(1280, 800), new Vector2I(1920, 1080),
                new Vector2I(2400, 1350), new Vector2I(2880, 1620), new Vector2I(3783, 2089) })
            {
                float scale = size.Y / 1080f;
                window.Size = size; backdrop.Size = size;
                await NextFrames(4); await Frame();
                using var blank = texture.GetImage();
                blank.Convert(Image.Format.Rgba8);
                Check(blank.GetSize() == size, $"linear fixture captures the actual {size} window");
                byte[] reference = blank.GetData();
                var host = new DocumentHost { DocumentPath = path + "/linear-bounds.html", LinearComposition = true };
                layer.AddChild(host);
                host.ApplyTextScale(scale);
                await NextFrames(10);
                var hud = (HTMLElement)host.Document.GetElementById("hud")!;
                var others = new[] { "reply", "subtitle", "edge", "corner" }.Select(id => (HTMLElement)host.Document.GetElementById(id)!).ToArray();
                foreach (var panel in others) panel.Style.SetProperty("display", "none");
                foreach (string opacity in new[] { "0", "0.01", "0.5", "1", "0" })
                {
                    hud.Style.SetProperty("opacity", opacity);
                    host.FlushPendingLayout();
                    await NextFrames(4); await Frame();
                    using var image = texture.GetImage();
                    image.Convert(Image.Format.Rgba8);
                    byte[] actual = image.GetData();
                    if (output.Length > 0) image.SavePng(Path.Combine(output, $"linear-hud-{size.X}x{size.Y}-{opacity}.png"));
                    int unexpected = UnexpectedLinearPixels(actual, reference, size, scale,
                        opacity == "0" ? [] : [new Rect2(12, 12, 640, 71)]);
                    Check(unexpected == 0, $"linear HUD {size}, scale {scale}, opacity {opacity}: {unexpected} unexpected pixels");
                    if (opacity != "0") Check(!actual.AsSpan().SequenceEqual(reference), $"linear HUD {size}, opacity {opacity} paints its interior");
                }
                hud.Style.SetProperty("display", "none");
                foreach (var panel in others.Take(2)) panel.Style.SetProperty("display", "flex");
                host.FlushPendingLayout();
                await NextFrames(4); await Frame();
                using (var image = texture.GetImage())
                {
                    image.Convert(Image.Format.Rgba8);
                    if (output.Length > 0) image.SavePng(Path.Combine(output, $"linear-panels-{size.X}x{size.Y}.png"));
                    int unexpected = UnexpectedLinearPixels(image.GetData(), reference, size, scale,
                        [new Rect2(1145, 655, 674, 160), new Rect2(300, 960, 1400, 60)]);
                    Check(unexpected == 0, $"linear disjoint panels {size}: {unexpected} unexpected pixels, including union gaps");
                }
                foreach (var panel in others) panel.Style.SetProperty("display", "flex");
                host.FlushPendingLayout();
                await NextFrames(4); await Frame();
                using (var image = texture.GetImage())
                {
                    image.Convert(Image.Format.Rgba8);
                    int unexpected = UnexpectedLinearPixels(image.GetData(), reference, size, scale,
                        [new Rect2(1145, 655, 674, 160), new Rect2(300, 960, 1400, 60), new Rect2(-12, -12, 24, 24),
                            new Rect2(size.X / scale - 12, 1068, 24, 24)]);
                    Check(unexpected == 0, $"linear viewport-edge panels {size}: {unexpected} unexpected pixels");
                }
                host.QueueFree();
                await NextFrames(3);
            }
        }
        finally
        {
            layer.QueueFree(); backdropLayer.QueueFree(); window.Size = previous;
            await NextFrames(4); await Frame();
        }
    }

    private static int UnexpectedLinearPixels(byte[] actual, byte[] reference, Vector2I size, float scale, Rect2[] ink)
    {
        if (actual.Length != reference.Length || actual.Length != size.X * size.Y * 4)
            throw new InvalidOperationException("Linear composition captures must be full-size RGBA8 surfaces.");
        // One device pixel admits the box shader's antialiased edge, not the composite's rectangular union.
        Rect2[] allowed = ink.Select(rect => new Rect2(rect.Position * scale, rect.Size * scale).Grow(1)).ToArray();
        int changed = 0;
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            int i = (y * size.X + x) * 4;
            if (actual[i] == reference[i] && actual[i + 1] == reference[i + 1] && actual[i + 2] == reference[i + 2] && actual[i + 3] == reference[i + 3]) continue;
            bool inside = false;
            foreach (Rect2 rect in allowed) if (rect.HasPoint(new Vector2(x + .5f, y + .5f))) { inside = true; break; }
            // Even inside the ink, source-over cannot be darker than the opaque #2b211c fill.
            if (!inside || actual[i] < 42 || actual[i + 1] < 32 || actual[i + 2] < 27) changed++;
        }
        return changed;
    }
}
