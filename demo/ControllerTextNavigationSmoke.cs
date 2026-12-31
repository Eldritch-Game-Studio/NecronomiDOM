using System;
using System.IO;
using System.Threading.Tasks;
using Godot;
using NecronomiDom.Dom;
using NecronomiDom.Runtime;
using InputEvent = Godot.InputEvent;

namespace NecronomiDomDemo;

public partial class Demo
{
    private async Task CheckControllerTextNavigation()
    {
        const int device = 2436;
        const string up = "smoke_text_up", down = "smoke_text_down";
        string path = "user://ui/controller-text-smoke-" + Guid.NewGuid().ToString("N") + ".html";
        Directory.CreateDirectory(Path.GetDirectoryName(ProjectSettings.GlobalizePath(path))!);
        File.WriteAllText(ProjectSettings.GlobalizePath(path), """
            <!doctype html><html><head><style>
            body { display: flex; flex-direction: column; width: 400px; }
            button, input, textarea { appearance: none; width: 300px; height: 50px; }
            </style></head><body>
            <button id="above">Above</button><input id="input" type="text">
            <textarea id="textarea"></textarea><button id="below">Below</button>
            </body></html>
            """);
        foreach (string action in new[] { up, down }) InputMap.AddAction(action);
        InputMap.ActionAddEvent(up, new InputEventJoypadButton { Device = device, ButtonIndex = JoyButton.DpadUp });
        InputMap.ActionAddEvent(down, new InputEventJoypadButton { Device = device, ButtonIndex = JoyButton.DpadDown });
        InputMap.ActionAddEvent(up, new InputEventJoypadMotion { Device = device, Axis = JoyAxis.LeftY, AxisValue = -1 });
        InputMap.ActionAddEvent(down, new InputEventJoypadMotion { Device = device, Axis = JoyAxis.LeftY, AxisValue = 1 });
        var host = new DocumentHost { DocumentPath = path, Size = new Vector2(600, 400),
            NavigateUpAction = up, NavigateDownAction = down };
        _host.InputEnabled = false;
        AddChild(host);
        try
        {
            host.GrabFocus();
            await Frames();
            host.FlushPendingLayout();
            foreach (string id in new[] { "input", "textarea" })
            foreach (bool stick in new[] { false, true })
            foreach (bool upward in new[] { true, false })
            {
                var field = (HTMLElement)host.Document.GetElementById(id)!;
                field.Focus();
                await Frames();
                InputEvent press = stick
                    ? new InputEventJoypadMotion { Device = device, Axis = JoyAxis.LeftY, AxisValue = upward ? -1 : 1 }
                    : new InputEventJoypadButton { Device = device, ButtonIndex = upward ? JoyButton.DpadUp : JoyButton.DpadDown, Pressed = true };
                InputEvent release = stick
                    ? new InputEventJoypadMotion { Device = device, Axis = JoyAxis.LeftY, AxisValue = 0 }
                    : new InputEventJoypadButton { Device = device, ButtonIndex = upward ? JoyButton.DpadUp : JoyButton.DpadDown, Pressed = false };
                Input.ParseInputEvent(press);
                await Frames(2);
                Input.ParseInputEvent(release);
                await Frames(2);
                string expected = upward ? (id == "input" ? "above" : "input") : (id == "input" ? "textarea" : "below");
                Check(host.Document.FocusedElement?.Id == expected, $"{id} {(stick ? "stick" : "D-pad")} {(upward ? "up" : "down")} reaches {expected}");
            }
        }
        finally
        {
            host.Free();
            foreach (string action in new[] { up, down }) { Input.ActionRelease(action); InputMap.EraseAction(action); }
            File.Delete(ProjectSettings.GlobalizePath(path));
            _host.InputEnabled = true;
        }
    }

    // Two people share one computer, each with a viewport of their own: an arrow key held in one must not stop the other's pad.
    private async Task CheckArrowKeyOfAnotherViewport()
    {
        const int device = 2437;
        const string down = "smoke_other_viewport_down";
        string path = "user://ui/other-viewport-smoke-" + Guid.NewGuid().ToString("N") + ".html";
        Directory.CreateDirectory(Path.GetDirectoryName(ProjectSettings.GlobalizePath(path))!);
        File.WriteAllText(ProjectSettings.GlobalizePath(path), """
            <!doctype html><html><head><style>
            #list { width: 400px; height: 120px; overflow-y: auto; }
            button, input { display: block; appearance: none; width: 300px; height: 50px; }
            </style></head><body><div id="list">
            <button id="one">One</button><button id="two">Two</button><button id="three">Three</button><button id="four">Four</button>
            </div><input id="field" type="text"><button id="last">Last</button></body></html>
            """);
        InputMap.AddAction(down);
        InputMap.ActionAddEvent(down, new InputEventJoypadButton { Device = device, ButtonIndex = JoyButton.DpadDown });
        var viewport = new SubViewport { Size = new Vector2I(600, 400) };
        var host = new DocumentHost { DocumentPath = path, Size = new Vector2(600, 400), NavigateDownAction = down };
        viewport.AddChild(host);
        _host.InputEnabled = false;
        AddChild(viewport);
        static InputEventKey Arrow(bool pressed) => new() { PhysicalKeycode = Key.Down, Keycode = Key.Down, Pressed = pressed };
        async Task<string?> PressDown(string from)
        {
            ((HTMLElement)host.Document.GetElementById(from)!).Focus();
            await Frames(2);
            foreach (bool pressed in new[] { true, false })
            {
                Input.ParseInputEvent(new InputEventJoypadButton { Device = device, ButtonIndex = JoyButton.DpadDown, Pressed = pressed });
                // The pad event reaches the root viewport only; the seat router of an application forwards it.
                viewport.PushInput(new InputEventJoypadButton { Device = device, ButtonIndex = JoyButton.DpadDown, Pressed = pressed }, true);
                await Frames(2);
            }
            return host.Document.FocusedElement?.Id;
        }
        try
        {
            host.GrabFocus();
            await Frames();
            host.FlushPendingLayout();
            Check(await PressDown("one") == "two", "a pad moves the focus in a scrolling list");
            Input.ParseInputEvent(Arrow(true));
            await Frames(2);
            Check(Input.IsPhysicalKeyPressed(Key.Down), "the arrow key is held");
            Check(await PressDown("one") == "two", "an arrow key held in another viewport leaves the pad alone in a scrolling list");
            Check(await PressDown("field") == "last", "an arrow key held in another viewport leaves the pad alone in a text field");
            viewport.PushInput(Arrow(true), true);
            await Frames(2);
            Check(await PressDown("one") == "one", "an arrow key held in this viewport scrolls and does not move the focus as well");
            host.Document.GetElementById("list")!.SetAttribute("style", "spatial-navigation-action: focus");
            await Frames(2);
            Check(await PressDown("one") == "two", "a list with spatial-navigation-action: focus moves the focus while an arrow key is held");
            host.Document.GetElementById("list")!.RemoveAttribute("style");
            Input.ParseInputEvent(Arrow(false));
            await Frames(2);
            Check(await PressDown("one") == "two", "the pad works again after a release that this viewport never saw");
        }
        finally
        {
            viewport.Free();
            Input.ParseInputEvent(Arrow(false));
            Input.ActionRelease(down); InputMap.EraseAction(down);
            File.Delete(ProjectSettings.GlobalizePath(path));
            _host.InputEnabled = true;
        }
    }
}
