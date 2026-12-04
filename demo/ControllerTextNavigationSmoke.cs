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
}
