#nullable enable
using System;
using System.Collections.Generic;
using Godot;
using NecronomiDom.Dom;
using DomKeyboardEvent = NecronomiDom.Dom.KeyboardEvent;
using InputEvent = Godot.InputEvent;

namespace NecronomiDom.Runtime;

public partial class DocumentHost
{
    /// <summary>Input action that activates the focused element (joypad confirm; keyboard Enter/Space arrive as DOM keys).</summary>
    [Export, BindProperty(Name = "submit_action")] public StringName SubmitAction { get; set; } = "ui_accept";
    /// <summary>Input action that raises <see cref="CancelRequested"/>; Escape also raises it unless the DOM cancels the key.</summary>
    [Export, BindProperty(Name = "cancel_action")] public StringName CancelAction { get; set; } = "ui_cancel";
    /// <summary>Directional actions that move document focus between focusable elements.</summary>
    [Export, BindProperty(Name = "navigate_left_action")] public StringName NavigateLeftAction { get; set; } = "ui_left";
    [Export, BindProperty(Name = "navigate_right_action")] public StringName NavigateRightAction { get; set; } = "ui_right";
    [Export, BindProperty(Name = "navigate_up_action")] public StringName NavigateUpAction { get; set; } = "ui_up";
    [Export, BindProperty(Name = "navigate_down_action")] public StringName NavigateDownAction { get; set; } = "ui_down";
    /// <summary>Actions that classify native joypad events for controller navigation inside a focused text field. Null
    /// uses the navigate actions. Set them when those are application-pressed aliases without native bindings (for
    /// example a per-player action namespace); otherwise no joypad event matches and a pad cannot leave the field.</summary>
    public StringName? ControllerNavigateLeftMatch { get; set; }
    public StringName? ControllerNavigateRightMatch { get; set; }
    public StringName? ControllerNavigateUpMatch { get; set; }
    public StringName? ControllerNavigateDownMatch { get; set; }
    /// <summary>Raised once per cancel press (Escape or <see cref="CancelAction"/>) while the host accepts input.
    /// Closing screens, popping menus or vetoing the intent belongs to the application.</summary>
    public event Action? CancelRequested;
    private StringName NavLeft => NavigateLeftAction;
    private StringName NavRight => NavigateRightAction;
    private StringName NavUp => NavigateUpAction;
    private StringName NavDown => NavigateDownAction;
    private Godot.Window? _inputWindow;
    private bool _inputEnabled = true, _submitDown, _cancelDown, _waitForRelease, _nativeGuiPress;
    private Vector2 _navigation;
    private double _repeatRemaining;
    private static readonly double InitialRepeatSeconds = RepeatCadence.Period(0.4), RepeatSeconds = RepeatCadence.Period(0.1);
    private bool _wasAvailable;
    // Physical keys whose press the document used; their echoes and release belong to it too.
    private readonly HashSet<Key> _usedKeys = new();
    private readonly HashSet<Key> _arrowKeys = new();
    /// <summary>The application owns directional navigation for this host: navigate actions do not move document
    /// focus, and physical arrow keys are not reserved for scrolling.</summary>
    public bool ApplicationNavigation { get; set; }
    /// <summary>Owners suspend a host here (or make its document root inert), e.g. while a modal covers it.</summary>
    public bool InputEnabled
    {
        get => _inputEnabled;
        set
        {
            if (_inputEnabled == value) return;
            _inputEnabled = value; ResetInput();
            if (!value)
            {
                _documentInput?.ReleaseInput();
                // A parent screen exits after this child host. DOM cleanup still runs,
                // but native focus was already withdrawn when the host left the tree.
                if (IsInsideTree()) ReleaseFocus();
            }
        }
    }
    private bool Available
    {
        get
        {
            return InputEnabled && IsVisibleInTree()
                && Document?.DocumentElement is { } root && !NecronomiDom.Dom.Document.IsInert(root);
        }
    }
    // Edited-scene previews render in the editor but never take its native key focus:
    // Godot focus is per window, so autofocus there would blur tool documents and editor controls.
    private bool EditedScenePreview => Godot.Engine.IsEditorHint()
        && GetTree()?.EditedSceneRoot is { } scene && (scene == this || scene.IsAncestorOf(this));
    private void InitializeInput()
    {
        FocusExited += LostHostFocus;
        _inputWindow = GetWindow();
        _inputWindow.FocusExited += LostHostFocus;
        MouseExited += PointerExited;
        Godot.Input.JoyConnectionChanged += NavigationControllerConnectionChanged;
    }
    private void DisposeInput()
    {
        FocusExited -= LostHostFocus;
        if (_inputWindow != null) { _inputWindow.FocusExited -= LostHostFocus; _inputWindow = null; }
        MouseExited -= PointerExited;
        Godot.Input.JoyConnectionChanged -= NavigationControllerConnectionChanged;
        ResetInput();
        _wasAvailable = false;
    }
    private void LostHostFocus() { ResetInput(); _documentInput?.ReleaseInput(); }
    private void PointerExited()
    {
        // Godot 4.7.2 emits this coordinate-less signal before _Input. A held native GUI grab
        // supplies the authoritative outside motion/up to _GuiInput; it is not DOM capture.
        if (!Available || !GetWindow().HasFocus() || _nativeGuiPress || _documentInput?.HasPointerCaptureOverride == true) return;
        Vector2 point = GetLocalMousePosition();
        _documentInput?.PointerExit(point.X, point.Y, (int)Godot.Input.GetMouseButtonMask());
    }
    private void ResetInput()
    {
        _documentInput?.ReleaseInput(false);
        _submitDown = false; _cancelDown = false; _navigation = Vector2.Zero; _repeatRemaining = 0;
        _nativeGuiPress = false;
        _controllerNavigation.Clear();
        _usedKeys.Clear();
        _waitForRelease = true;
    }
    private static bool Held(StringName action) => InputMap.HasAction(action) && Godot.Input.IsActionPressed(action);
    private static float Strength(StringName action) => InputMap.HasAction(action) ? Godot.Input.GetActionStrength(action) : 0;
    private Vector2 ReadNavigation() => new(Strength(NavRight) - Strength(NavLeft), Strength(NavUp) - Strength(NavDown));
    private void ProcessDocumentInput(double delta)
    {
        bool available = Available;
        if (!available)
        {
            if (_wasAvailable) LostHostFocus();
            _wasAvailable = false; return;
        }
        _wasAvailable = true;
        _documentInput?.ValidateTransientState();
        Vector2 navigation = ReadNavigation();
        if (_waitForRelease)
        {
            if (!Held(SubmitAction) && !Held(CancelAction) && navigation.LengthSquared() < 0.25f) _waitForRelease = false;
            return;
        }
        if (!HasFocus()) return;
        if (ApplicationNavigation) return;
        if (Document.FocusedElement is ITextControl) navigation = ReadControllerNavigation();
        if ((Document.FocusedElement is ITextControl || _documentInput?.HasUserScrollAncestor(Document.FocusedElement) == true)
            && ArrowKeyHeld()) return;
        Vector2 cardinal = navigation.LengthSquared() < 0.25f ? Vector2.Zero : Math.Abs(navigation.X) > Math.Abs(navigation.Y) ? new Vector2(Math.Sign(navigation.X), 0) : new Vector2(0, Math.Sign(navigation.Y));
        if (cardinal == Vector2.Zero) { _navigation = cardinal; return; }
        _repeatRemaining -= delta;
        if (cardinal != _navigation || RepeatCadence.Due(0, _repeatRemaining))
        {
            // Directional repeat: 400 ms initial / 100 ms subsequent, driven by unscaled process time and cleared
            // at context edges. The repeat carries its overshoot instead of restarting from the firing frame, so
            // the cadence holds at every frame rate.
            _repeatRemaining = cardinal != _navigation ? InitialRepeatSeconds : RepeatCadence.Next(_repeatRemaining, RepeatSeconds, 0);
            _navigation = cardinal;
            _documentInput!.Navigate(cardinal.X < 0 ? "left" : cardinal.X > 0 ? "right" : cardinal.Y > 0 ? "up" : "down");
        }
    }
    // An arrow key pressed in another viewport belongs to that viewport's user, so only keys this host saw count.
    private void ObserveArrowKey(InputEvent input)
    {
        if (input is not InputEventKey key) return;
        Key physical = key.PhysicalKeycode != Key.None ? key.PhysicalKeycode : key.Keycode;
        if (physical is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
        if (key.Pressed) _arrowKeys.Add(physical); else _arrowKeys.Remove(physical);
    }
    private bool ArrowKeyHeld()
    {
        // A release can go to another window or be handled before it arrives here.
        _arrowKeys.RemoveWhere(static key => !Godot.Input.IsPhysicalKeyPressed(key));
        return _arrowKeys.Count != 0;
    }
    // Native script bridge observes the original event's modifiers; managed builds erase this hook.
    partial void ObserveScriptModifiers(InputEvent input);
    public override void _Input(InputEvent input)
    {
        using var errors = new HostErrorScope(this);
        ObserveScriptModifiers(input);
        ObserveArrowKey(input);
        // DOM/modal callbacks may synchronously withdraw this host. Consume on the borrowed
        // viewport and commit press state before dispatch; teardown's ResetInput must win.
        var viewport = GetViewport();
        if (WheelObserved != null && input is InputEventMouseButton
            { ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown or MouseButton.WheelLeft or MouseButton.WheelRight } observedWheel)
            ObserveWheel("input", observedWheel, GetGlobalTransformWithCanvas().AffineInverse() * observedWheel.Position);
        if (Available && _documentInput?.HasPointerCaptureOverride == true)
        {
            // _Input sees viewport coordinates before Control's GUI grab/hit search. Explicit DOM
            // capture therefore also works outside this host, and handling here prevents GUI replay.
            if (input is InputEventMouseMotion motion)
            {
                Vector2 point = GetGlobalTransformWithCanvas().AffineInverse() * motion.Position;
                viewport.SetInputAsHandled();
                _documentInput.PointerMove(point.X, point.Y, (int)motion.ButtonMask); return;
            }
            // A GUI-originated press has a native grab. Let its release reach _GuiInput so Godot
            // clears both grab owner and mask; handling up in _Input only clears the mask in 4.7.2.
            // Capture begun while moving a held pointer from the world has no such native grab.
            if (!_nativeGuiPress && input is InputEventMouseButton { ButtonIndex: MouseButton.Left } mouse)
            {
                Vector2 point = GetGlobalTransformWithCanvas().AffineInverse() * mouse.Position;
                viewport.SetInputAsHandled();
                _documentInput.PointerButton(point.X, point.Y, mouse.Pressed, mouse.DoubleClick); return;
            }
        }
        if (!Available || !HasFocus() || input is not (InputEventJoypadButton or InputEventJoypadMotion or InputEventAction)) return;
        ObserveControllerNavigation(input);
        if (input.IsAction(SubmitAction))
        {
            bool pressed = input.IsPressed(), submit = !_waitForRelease && pressed && !_submitDown;
            _submitDown = pressed; viewport.SetInputAsHandled();
            if (submit) _documentInput?.Submit();
        }
        else if (input.IsAction(CancelAction))
        {
            bool pressed = input.IsPressed(), cancel = !_waitForRelease && pressed && !_cancelDown;
            _cancelDown = pressed;
            if (!CancelObserved) return;
            viewport.SetInputAsHandled();
            if (cancel) CancelIntent();
        }
        else if (input.IsAction(NavLeft) || input.IsAction(NavRight) || input.IsAction(NavUp) || input.IsAction(NavDown))
            viewport.SetInputAsHandled(); // Process polls the navigation vector once, including repeated holds.
    }
    // Form submission/dialog/popover watchers are not supported by this runtime; one press is one intent.
    private void CancelIntent() { EmitScriptCancel(); CancelRequested?.Invoke(); }
    // Without a listener a cancel press does nothing here and stays available to the application.
    private bool CancelObserved
    {
        get { bool observed = CancelRequested != null; ObserveScriptCancel(ref observed); return observed; }
    }
    // Native script bridge: the cancel signal and whether anything is connected to it.
    partial void EmitScriptCancel();
    partial void ObserveScriptCancel(ref bool observed);
    // Godot moves native focus on unhandled ui_* presses. That search must not run inside a document that has
    // focus or tab stops; the navigate actions are polled by ProcessDocumentInput.
    private bool IsNavigationKey(InputEventKey key, string name)
    {
        if (name is "Tab" or "ArrowLeft" or "ArrowRight" or "ArrowUp" or "ArrowDown") return true;
        foreach (StringName action in new StringName[] { NavLeft, NavRight, NavUp, NavDown,
            "ui_left", "ui_right", "ui_up", "ui_down", "ui_focus_next", "ui_focus_prev" })
            if (InputMap.HasAction(action) && key.IsAction(action)) return true;
        return false;
    }
    /// <summary>Dispatches a key to the document and returns whether the document used it.</summary>
    private bool DispatchKey(DocumentInput documentInput, InputEventKey key)
    {
        Key physical = key.PhysicalKeycode != Key.None ? key.PhysicalKeycode : key.Keycode;
        bool used = _usedKeys.Contains(physical) && (key.Echo || !key.Pressed);
        if (!key.Pressed) _usedKeys.Remove(physical);
        var translated = TranslateKey(key);
        used |= key.Pressed && IsNavigationKey(key, translated.Key) && documentInput.HasFocusNavigation;
        // Held input from before this host took over is not dispatched; a focused element still shields it.
        if (_waitForRelease)
            used |= Document.FocusedElement != null || key.Pressed && translated.Key == "Escape" && CancelObserved;
        else used |= DispatchToDocument(documentInput, key, translated);
        if (key.Pressed && used) _usedKeys.Add(physical);
        else if (key.Pressed) _usedKeys.Remove(physical);
        return used;
    }
    private bool DispatchToDocument(DocumentInput documentInput, InputEventKey key, DomKeyboardEvent translated)
    {
        int unicode = Packed.Unicode(key);
        string text = unicode > 0 ? char.ConvertFromUtf32(unicode) : "";
        bool cancel = translated.Key == "Escape" && key.Pressed && !key.Echo && !_cancelDown;
        if (translated.Key == "Escape") _cancelDown = key.Pressed;
        bool allowed = documentInput.Key(translated, text, out bool handled);
        if (!allowed || !key.Pressed || translated.Key != "Escape" || !CancelObserved) return handled;
        if (cancel) CancelIntent();
        return true;
    }
    public override void _GuiInput(InputEvent input)
    {
        using var errors = new HostErrorScope(this);
        ObserveScriptModifiers(input);
        var viewport = GetViewport();
        if (WheelObserved != null && input is InputEventMouseButton
            { ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown or MouseButton.WheelLeft or MouseButton.WheelRight } observedWheel)
            ObserveWheel("gui", observedWheel, observedWheel.Position);
        bool ownedRelease = input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } && _nativeGuiPress;
        if (!Available || _documentInput == null)
        {
            if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false }) { _nativeGuiPress = false; viewport.SetInputAsHandled(); }
            return;
        }
        var documentInput = _documentInput;
        if (input is InputEventMouseMotion motion)
        { viewport.SetInputAsHandled(); documentInput.PointerMove(motion.Position.X, motion.Position.Y, (int)motion.ButtonMask); }
        else if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } mouse)
        {
            viewport.SetInputAsHandled();
            if (mouse.Pressed) { _nativeGuiPress = true; GrabFocus(); }
            else if (ownedRelease) _nativeGuiPress = false;
            documentInput.PointerButton(mouse.Position.X, mouse.Position.Y, mouse.Pressed, mouse.DoubleClick);
        }
        else if (input is InputEventMouseButton { Pressed: true } wheel && HandleScrollWheel(wheel)) viewport.SetInputAsHandled();
        else if (input is InputEventKey key)
        {
            // Dispatch may withdraw this host or its viewport before the result is known.
            if (DispatchKey(documentInput, key) && IsInstanceValid(viewport) && viewport.IsInsideTree()) viewport.SetInputAsHandled();
        }
    }
    private static DomKeyboardEvent TranslateKey(InputEventKey input)
    {
        Key physical = input.PhysicalKeycode != Key.None ? input.PhysicalKeycode : input.Keycode;
        Key logical = input.Keycode != Key.None ? input.Keycode : physical;
        string key = logical switch
        {
            Key.Tab => "Tab", Key.Backtab => "Tab", Key.Enter or Key.KpEnter => "Enter", Key.Space => " ", Key.Escape => "Escape",
            Key.Left => "ArrowLeft", Key.Right => "ArrowRight", Key.Up => "ArrowUp", Key.Down => "ArrowDown",
            Key.Shift => "Shift", Key.Ctrl => "Control", Key.Alt => "Alt", Key.Meta => "Meta", Key.Backspace => "Backspace",
            Key.Delete => "Delete", Key.Home => "Home", Key.End => "End", Key.Pageup => "PageUp", Key.Pagedown => "PageDown",
            _ => Packed.Unicode(input) >= 0x20 ? char.ConvertFromUtf32(Packed.Unicode(input)) : logical >= Key.A && logical <= Key.Z ? (input.ShiftPressed ? (char)logical : char.ToLowerInvariant((char)logical)).ToString() : "Unidentified"
        };
        string code = physical >= Key.A && physical <= Key.Z ? "Key" + (char)physical : physical >= Key.Key0 && physical <= Key.Key9 ? "Digit" + (char)physical : physical switch
        {
            Key.Left => "ArrowLeft", Key.Right => "ArrowRight", Key.Up => "ArrowUp", Key.Down => "ArrowDown", Key.Backtab => "Tab",
            Key.Enter => "Enter", Key.KpEnter => "NumpadEnter", Key.Space => "Space", Key.Escape => "Escape", Key.Tab => "Tab",
            Key.Ctrl => input.Location == KeyLocation.Right ? "ControlRight" : "ControlLeft",
            Key.Shift => input.Location == KeyLocation.Right ? "ShiftRight" : "ShiftLeft",
            Key.Alt => input.Location == KeyLocation.Right ? "AltRight" : "AltLeft",
            Key.Meta => input.Location == KeyLocation.Right ? "MetaRight" : "MetaLeft", _ => physical.ToString()
        };
        return new DomKeyboardEvent(input.Pressed ? "keydown" : "keyup", new KeyboardEventInit
        { Bubbles = true, Cancelable = true, Composed = true, Key = key, Code = code, Repeat = input.Echo,
            ShiftKey = input.ShiftPressed || logical == Key.Backtab, CtrlKey = input.CtrlPressed, AltKey = input.AltPressed, MetaKey = input.MetaPressed });
    }
}
