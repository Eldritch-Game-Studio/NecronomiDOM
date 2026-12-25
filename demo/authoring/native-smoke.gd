extends Node
## Real standard-Godot smoke for the GDExtension developer API.

## What the user sees: every error that reaches Godot's log file and the editor's Output panel.
class ErrorLog extends Logger:
    var messages: PackedStringArray = []

    func _log_error(_function: String, _file: String, _line: int, code: String, rationale: String, _editor_notify: bool, error_type: int, _backtraces: Array[ScriptBacktrace]) -> void:
        if error_type != ERROR_TYPE_WARNING:
            messages.append(code + " " + rationale)

    func count(parts: Array[String]) -> int:
        var result := 0
        for message in messages:
            if parts.all(func(part: String) -> bool: return message.contains(part)):
                result += 1
        return result

var host: DocumentHost
var clicks := 0
var replacements := 0
var failed := false

func check(condition: bool, label: String) -> void:
    failed = failed or not condition
    print("NATIVE_AUTHORING_SMOKE %s %s" % ["PASS" if condition else "FAIL", label])

func _ready() -> void:
    var layer := CanvasLayer.new()
    add_child(layer)
    host = DocumentHost.new()
    host.document_path = "res://demo/grimoire.html"
    layer.add_child(host)
    host.clicked.connect(func(id: String) -> void:
        if id == "summon":
            clicks += 1
    )
    host.developer_reloaded.connect(func(_kind: int, replaced: bool, _error: String) -> void:
        if replaced:
            replacements += 1
    )
    for i in 4:
        await get_tree().process_frame
    check(host.reload_changed_files() == 0, "reload disabled by default")
    host.developer_reload_enabled = true
    host.set_value("#name", "Keep native text")
    check(host.reload_changed_files() == 1, "unchanged source detected")
    check(host.get_value("#name") == "Keep native text", "unchanged reload preserves edited value")
    host.open_inspector()
    await get_tree().process_frame
    check(host.is_inspector_open() and not host.is_input_enabled(), "native inspector suspends host input")
    check(host.select_inspector_element("#summon"), "native selector inspection")
    var report := host.get_inspector_report()
    check(report.contains("summon") and report.contains("grimoire.css"), "native report contains actual element and source")
    host.close_inspector()
    check(not host.is_inspector_open() and host.is_input_enabled(), "native close restores input")
    host.click("#summon")
    check(clicks == 1, "native document callbacks work")
    check(host.force_reload() == 3 and replacements == 1, "native markup reload signals replacement")
    host.click("#summon")
    check(clicks == 2, "native callbacks rebound to replacement document")
    var peer := DocumentHost.new()
    peer.document_path = "res://demo/grimoire.html"
    layer.add_child(peer)
    for i in 4:
        await get_tree().process_frame
    host.queue_free()
    for i in 4:
        await get_tree().process_frame
    peer.set_text("#title", "A second document still renders")
    for i in 4:
        await get_tree().process_frame
    check(peer.get_text("#title") == "A second document still renders", "withdrawing one host preserves the other host's text server")
    peer.queue_free()
    for i in 4:
        await get_tree().process_frame
    await visible_errors(layer)
    print("NATIVE_AUTHORING_SMOKE_RESULT %s" % ["FAIL" if failed else "PASS"])
    get_tree().quit(1 if failed else 0)

func write_document(file_name: String, body: String) -> String:
    DirAccess.make_dir_recursive_absolute("user://ui")
    var path := "user://ui/" + file_name
    var file := FileAccess.open(path, FileAccess.WRITE)
    file.store_string("<!doctype html><html><head><style>body{margin:0}</style></head><body>" + body + "</body></html>")
    file.close()
    return path

## Failures inside the native library must reach Godot, not only the process's stderr.
func visible_errors(layer: CanvasLayer) -> void:
    var semantic := write_document("native-semantic.html", '<header id="top">Header</header><footer id="end">Footer</footer>')
    var rejected := write_document("native-rejected.html", '<div id="slot"><table id="grid"></table></div>')
    var log := ErrorLog.new()
    OS.add_logger(log)
    var view := DocumentHost.new()
    view.document_path = semantic
    layer.add_child(view)
    for i in 4:
        await get_tree().process_frame
    check(log.messages.is_empty() and view.get_element_rect("#top").size.y > 0 and view.get_element_rect("#end").position.y > 0, "header and footer render")
    view.load_document(rejected)
    for i in 10:
        await get_tree().process_frame
    check(log.count([rejected, "Runtime profile rejects <table id='grid'> element: table"]) == 1 and log.messages.size() == 1, "an unsupported element is one Godot error naming the document")
    view.set_inner_html("#slot", '<div id="fixed">Fixed</div>')
    for i in 4:
        await get_tree().process_frame
    check(log.messages.size() == 1 and view.get_element_rect("#fixed").size.y > 0, "replacing the unsupported element renders the document")
    view.set_inner_html("#slot", '<table id="grid"></table>')
    for i in 4:
        await get_tree().process_frame
    check(log.count([rejected, "<table id='grid'>"]) == 2, "a failure after a successful layout is reported again")
    # Called dynamically: a failed native call would otherwise abort this script function.
    view.callv("get_text", ["#absent"])
    check(log.count([rejected, "No element matches #absent."]) == 1, "a failed script call is a Godot error naming the document")
    view.callv("load_document", ["user://ui/absent.html"])
    check(log.count(["NecronomiDOM user://ui/absent.html: "]) == 1, "a failed load is a Godot error naming the requested document")
    OS.remove_logger(log)
    view.queue_free()
    for i in 4:
        await get_tree().process_frame
    DirAccess.remove_absolute(semantic)
    DirAccess.remove_absolute(rejected)
