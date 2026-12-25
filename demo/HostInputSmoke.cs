using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using NecronomiDom.Dom;
using NecronomiDom.Runtime;

namespace NecronomiDomDemo;

public partial class Demo
{
    private List<string>? _unhandledKeys;
    public override void _UnhandledInput(Godot.InputEvent input)
    {
        if (input is InputEventKey key) _unhandledKeys?.Add(key.Keycode + (key.Pressed ? "+" : "-"));
        else if (input is InputEventAction action) _unhandledKeys?.Add(action.Action + (action.Pressed ? "+" : "-"));
    }

    /// <summary>Real native events through DocumentHost: platform double clicks and which keys reach _UnhandledInput.</summary>
    private async Task CheckHostInput()
    {
        var hosts = new List<DocumentHost>();
        async Task<DocumentHost> Mount(string body)
        {
            string path = "user://ui/host-input-smoke-" + Guid.NewGuid().ToString("N") + ".html";
            Directory.CreateDirectory(Path.GetDirectoryName(ProjectSettings.GlobalizePath(path))!);
            File.WriteAllText(ProjectSettings.GlobalizePath(path), "<!doctype html><html><head><style>"
                + "p, button, input { display: block; appearance: none; width: 300px; height: 50px; margin: 0; }</style></head><body>" + body + "</body></html>");
            foreach (var previous in hosts) previous.InputEnabled = false;
            var host = new DocumentHost { DocumentPath = path, Size = new Vector2(600, 400) };
            hosts.Add(host); AddChild(host);
            await Frames(); host.FlushPendingLayout();
            return host;
        }
        void Mouse(DocumentHost host, string id, bool pressed, bool doubleClick = false)
        {
            var bounds = host.DisplayList.Boxes.First(box => box.Element.Id == id).Bounds;
            var position = GetViewport().GetFinalTransform() * new Vector2((float)bounds.X + 20, (float)bounds.Y + 20);
            Input.ParseInputEvent(new InputEventMouseButton { Position = position, GlobalPosition = position,
                ButtonIndex = MouseButton.Left, Pressed = pressed, DoubleClick = doubleClick });
        }
        async Task<string> Keys(Key key, uint unicode = 0)
        {
            _unhandledKeys = new();
            Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Unicode = unicode, Pressed = true });
            await Frames(2);
            Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = false });
            await Frames(2);
            return string.Join(",", _unhandledKeys);
        }
        _host.CloseInspector(); // The authoring smoke leaves its input shield open.
        _host.InputEnabled = false;
        try
        {
            var host = await Mount("<p id=hint>Hint</p>");
            var clicks = new List<string>();
            foreach (string type in new[] { "click", "dblclick" })
                host.Document.AddEventListener(type, new DelegateEventListener(e => clicks.Add(type + ((UIEvent)e).Detail)));
            async Task<string> Pair(bool doubleClick, double delay)
            {
                clicks.Clear();
                Mouse(host, "hint", true); Mouse(host, "hint", false);
                if (delay > 0) await ToSignal(GetTree().CreateTimer(delay), Godot.Timer.SignalName.Timeout);
                Mouse(host, "hint", true, doubleClick); Mouse(host, "hint", false);
                await Frames();
                return string.Join(",", clicks);
            }
            Check(await Pair(true, 0) == "click1,click2,dblclick2", "same-frame platform double click");
            Check(await Pair(true, 0.8) == "click1,click2,dblclick2", "late-delivered platform double click");
            Check(await Pair(false, 0) == "click1,click1", "unflagged clicks stay single");

            Check(host.HasFocus() && host.Document.FocusedElement == null, "clicking text leaves native focus without DOM focus");
            Check(await Keys(Key.E, 'e') == "E+,E-", "E propagates without DOM focus");
            Check(await Keys(Key.Escape) == "Escape+,Escape-", "Escape propagates without a cancel listener");
            _unhandledKeys = new();
            Input.ParseInputEvent(new InputEventAction { Action = "ui_cancel", Pressed = true });
            Input.ParseInputEvent(new InputEventAction { Action = "ui_cancel", Pressed = false });
            await Frames(2);
            Check(string.Join(",", _unhandledKeys) == "ui_cancel+,ui_cancel-", "cancel action propagates without a cancel listener");
            int cancels = 0; Action cancel = () => cancels++;
            host.CancelRequested += cancel;
            Check(await Keys(Key.Escape) == "" && cancels == 1, "Escape is consumed by a cancel listener");
            host.CancelRequested -= cancel;
            var prevent = new DelegateEventListener(e => e.PreventDefault());
            host.Document.AddEventListener("keydown", prevent);
            Check(await Keys(Key.E, 'e') == "", "preventDefault consumes the press and its release");
            host.Document.RemoveEventListener("keydown", prevent);
            host.Document.DocumentElement!.SetAttribute("inert", "");
            Check(await Keys(Key.E, 'e') == "E+,E-", "inert document propagates keys");

            host = await Mount("<p id=text>Text</p><button id=button>Button</button><input id=input type=text>");
            foreach (var (key, name) in new[] { (Key.Tab, "Tab"), (Key.Down, "arrow") })
            {
                Mouse(host, "text", true); Mouse(host, "text", false); await Frames();
                Check(host.HasFocus() && host.Document.FocusedElement == null, name + " starts without DOM focus");
                Check(await Keys(key) == "" && host.HasFocus() && host.Document.FocusedElement?.Id == "button", name + " enters the document");
            }
            int activations = 0;
            host.Document.GetElementById("button")!.AddEventListener("click", new DelegateEventListener(_ => activations++));
            Check(await Keys(Key.Enter) == "" && await Keys(Key.Space, ' ') == "" && activations == 2, "focused button consumes its activation keys");
            Check(await Keys(Key.E, 'e') == "E+,E-", "focused button propagates keys it does not use");
            var input = (HTMLInputElement)host.Document.GetElementById("input")!;
            input.Focus(); await Frames();
            Check(await Keys(Key.E, 'e') == "" && input.Value == "e", "focused text control consumes typing");
            Check(await Keys(Key.Escape) == "Escape+,Escape-", "text control does not hold Escape without a cancel listener");
        }
        finally
        {
            _unhandledKeys = null;
            foreach (var host in hosts) { string path = host.DocumentPath; host.Free(); File.Delete(ProjectSettings.GlobalizePath(path)); }
            _host.InputEnabled = true;
        }
    }
}
