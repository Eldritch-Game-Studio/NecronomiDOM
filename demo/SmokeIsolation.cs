using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NecronomiDomDemo;

/// <summary>Smokes drive documents with synthesized pointer and keyboard events. Any controller attached to the
/// machine, including a virtual one such as a game-streaming pad on a self-hosted runner, is real input to every Godot
/// process there: a held stick or button moves document focus or suspends keyboard input mid-test. Removing joypad
/// bindings from the input map leaves only the smoke's own events able to act.</summary>
internal static class SmokeIsolation
{
    public static void IgnoreHostControllers()
    {
        foreach (StringName action in InputMap.GetActions())
        {
            foreach (InputEvent binding in InputMap.ActionGetEvents(action))
                if (binding is InputEventJoypadButton or InputEventJoypadMotion) InputMap.ActionEraseEvent(action, binding);
            // A controller already held at startup may have pressed the action before its binding was removed.
            Input.ActionRelease(action);
        }
    }
}

/// <summary>Collects engine errors. Godot keeps running after a rejected shader, and the affected paint is simply
/// missing, so a renderer smoke must look for the error itself. The render thread may report it.</summary>
public partial class EngineErrorLog : Logger
{
    private readonly object _gate = new();
    private readonly List<(bool Shader, string Message)> _errors = new();
    public string[] Messages { get { lock (_gate) return _errors.Select(error => error.Message).ToArray(); } }
    public string[] ShaderErrors { get { lock (_gate) return _errors.Where(error => error.Shader).Select(error => error.Message).ToArray(); } }
    public override void _LogError(string function, string file, int line, string code, string rationale,
        bool editorNotify, int errorType, Godot.Collections.Array<ScriptBacktrace> scriptBacktraces)
    {
        if (errorType == (int)ErrorType.Warning) return;
        string message = (code + " " + rationale).Trim();
        bool shader = errorType == (int)ErrorType.Shader || message.Contains("shader compilation failed", StringComparison.OrdinalIgnoreCase);
        lock (_gate) if (_errors.Count < 64) _errors.Add((shader, message));
    }
}
