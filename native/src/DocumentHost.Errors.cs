using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NecronomiDom.Runtime;

/// <summary>
/// The document an engine callback or script call works for, while it runs. The bindings swallow exceptions at that
/// boundary and only write them to stderr; they raise <see cref="AppDomain.UnhandledException"/> from an exception
/// filter, before this scope unwinds, so <see cref="DocumentHost.ReportUnhandledException"/> can still read it.
/// </summary>
internal readonly ref struct HostErrorScope
{
    [ThreadStatic] private static DocumentHost? _host;
    [ThreadStatic] private static string? _path;
    private readonly DocumentHost? _outerHost;
    private readonly string? _outerPath;

    /// <param name="host">Host that is running.</param>
    /// <param name="path">Document a direct call works on, whose every failure is reported. Omitted for engine
    /// callbacks, which repeat: they report a given failure once until the document lays out or is replaced.</param>
    public HostErrorScope(DocumentHost host, string? path = null)
    {
        _outerHost = _host; _outerPath = _path;
        _host = host; _path = path;
    }

    internal static DocumentHost? Host => _host;
    internal static string? Path => _path;

    public void Dispose() { _host = _outerHost; _path = _outerPath; }
}

public partial class DocumentHost
{
    private readonly HashSet<string> _reportedErrors = new(StringComparer.Ordinal);
    // Callbacks outside any scope, such as paint-node draws. Main thread, like every engine callback of this library.
    private static readonly HashSet<string> UnscopedErrors = new(StringComparer.Ordinal);

    partial void OnLayoutCompleted() => _reportedErrors.Clear();

    /// <summary>Repeats an exception the bindings are about to swallow as a Godot error (log file, editor Output).</summary>
    internal static void ReportUnhandledException(object sender, UnhandledExceptionEventArgs args)
    {
        try
        {
            var host = HostErrorScope.Host;
            string path = HostErrorScope.Path ?? host?.DocumentPath ?? string.Join(" or ", LiveHosts.Select(live => live.DocumentPath));
            string message = "NecronomiDOM" + (path.Length > 0 ? " " + path : "") + ": "
                + (args.ExceptionObject is Exception error ? error.GetType() + ": " + error.Message : args.ExceptionObject);
            if (HostErrorScope.Path == null && !(host?._reportedErrors ?? UnscopedErrors).Add(message)) return;
            GD.PushError(message);
        }
        catch (Exception error)
        {
            // The original is already on stderr; a failing report must not replace it.
            Console.Error.WriteLine("NecronomiDOM could not report an error to Godot: " + error.Message);
        }
    }
}
