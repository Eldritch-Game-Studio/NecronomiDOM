#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Godot;

namespace NecronomiDom.Runtime;

public sealed partial class AdvancedTextShaper
{
    // TextServer publishes the same string keys for every glyph dictionary.
    private static readonly Variant CountKey = "count", AdvanceKey = "advance", IndexKey = "index", RepeatKey = "repeat",
        StartKey = "start", EndKey = "end", OffsetKey = "offset", FontRidKey = "font_rid", FontSizeKey = "font_size",
        FlagsKey = "flags";

    private (NativePositionedGlyph[] Glyphs, int Count, double Width) RetainGlyphs(Rid shaped, string text, double tracking, double weight, bool italic, int size)
    {
        // Native control glyphs may use the space glyph's nonzero index (RLM,
        // RLO/PDF), so glyph identity alone cannot decide whether CSS tracks them.
        // Cache scalar eligibility in reusable scratch storage: visual bidi order
        // is not UTF-16 order, and a cluster may contain both text and controls.
        if (tracking != 0)
        {
            _trackingScalars ??= new List<bool>(text.Length);
            _trackingScalars.Clear();
            foreach (var rune in text.EnumerateRunes())
                _trackingScalars.Add(Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format);
        }
        var glyphs = _server.ShapedTextGetGlyphs(shaped);
#if NECRONOMIDOM_GDEXTENSION
        using var ownedGlyphs = glyphs;
#else
        // GodotSharp disposes the underlying untyped array.
        using var ownedGlyphs = (Godot.Collections.Array)glyphs;
#endif
        int glyphCount = glyphs.Count;
        NativePositionedGlyph[]? positions = null;
        try
        {
            positions = System.Buffers.ArrayPool<NativePositionedGlyph>.Shared.Rent(glyphCount);
            double advance = 0;
            int clusterEnd = 0;
            bool clusterTracks = false;
            for (int i = 0; i < glyphCount; i++)
            {
                using var glyph = glyphs[i];
                int count = glyph[CountKey].AsInt32();
                if (count > 0) { clusterEnd = i + count; clusterTracks = false; }
                double step = glyph[AdvanceKey].AsDouble();
                long index = glyph[IndexKey].AsInt64();
                int repeat = glyph[RepeatKey].AsInt32();
                int start = glyph[StartKey].AsInt32(), end = glyph[EndKey].AsInt32();
                // Keep tracking standalone marks, but not invisible formatting
                // controls, even when TextServer represents them with a space RID.
                if (tracking != 0 && (index != 0 || step != 0))
                    for (int scalar = start; scalar < end; scalar++)
                        if (_trackingScalars![scalar]) { clusterTracks = true; break; }
                // Marks keep their native offsets within the cluster. Tracking
                // advances the next cluster, not an arbitrary UTF-16 code unit.
                double spacing = i + 1 == clusterEnd && clusterTracks ? tracking : 0;
                Vector2 offset = glyph[OffsetKey].AsVector2();
                Rid metric = glyph[FontRidKey].AsRid();
                Rid paintFont = default;
                float italicOffset = 0;
                if (metric.IsValid)
                {
                    // Each face keeps its own synthesis: a fallback glyph is styled
                    // with that fallback face's own metrics.
                    var face = FaceOf(metric);
                    paintFont = face.Paint(weight, italic);
                    if (italic) italicOffset = face.ItalicPivotOffset(size);
                }
                positions[i] = new NativePositionedGlyph(paintFont,
                    glyph[FontSizeKey].AsInt32(), index,
                    start, end, count, repeat,
                    (TextServer.GraphemeFlag)glyph[FlagsKey].AsInt64(),
                    offset + new Vector2((float)advance + italicOffset, 0), step + spacing);
                for (int j = 0; j < repeat; j++) advance += step + spacing;
            }
            return (positions, glyphCount, advance);
        }
        catch
        {
            if (positions != null) System.Buffers.ArrayPool<NativePositionedGlyph>.Shared.Return(positions);
            throw;
        }
    }
}
