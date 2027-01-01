using System;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Gui;

public sealed partial class RadialMenu
{
    /// <summary>The segment style name in the canvas theme, defaulting to radial.segment.</summary>
    public string? SegmentStyleName { get; set; }

    /// <summary>The centre style name in the canvas theme, defaulting to radial.centre.</summary>
    public string? CentreStyleName { get; set; }

    private readonly WidgetPart[] _themeSegments = new WidgetPart[MaximumEntryCount];
    private readonly WidgetPart[] _themeChoices = new WidgetPart[MaximumChoiceCount];
    private WidgetPart _themeCentre;
    private SpriteBatch? _themeBatch;
    private WidgetFrameState _themeUpdate;
    private int _themePressed;

    private void DrawThemed(SpriteBatch batch, Texture2D white, SpriteFont legacyFont, IconAtlas? icons, WidgetPaint paint)
    {
        string segment = SegmentStyleName ?? "radial.segment";
        SpriteFont font = paint.Font(legacyFont, segment);
        EnsureDrawCache(white, font, icons);
        paint.BeginWindow(Bounds);
        bool current = paint.Current(_themeUpdate);
        int pressed = current ? _themePressed : -1;
        for (int i = 0; i < _entries.Length; i++)
        {
            var state = WidgetPaint.State(_entries[i].Enabled, i == pressed,
                selected: i == LockedEntryIndex, hovered: current && i == HighlightedEntryIndex);
            Vector4 ink = paint.Arc(_center, Metrics.InnerRadius, Metrics.OuterRadius, _drawStarts[i], _drawSweeps[i],
                segment, state, ref _themeSegments[i]);
            if (_drawIconTextures[i] is { } texture)
                paint.Image(_drawIconBounds[i], texture, _drawIconUvs[i], ink);
            paint.Line(font, _drawFirstLabelLines[i]!, _drawLabelPositions[i], ink, _drawLabelScales[i]);
            if (_drawSecondLabelLines[i] is { } second)
                paint.Line(font, second, _drawSecondLabelPositions[i], ink, _drawLabelScales[i]);
            if (ShowsEntryDetailUnderLabel(i))
                paint.Line(font, _entries[i].Detail, _drawDetailPositions[i], ink, _drawDetailScales[i]);
        }
        Vector4 centreInk = paint.Arc(_center, 0, Metrics.InnerRadius, 0, MathF.Tau, CentreStyleName ?? "radial.centre",
            StyleState.Rest, ref _themeCentre);
        DrawCenterText(batch, font, centreInk);
        DrawThemedChoices(paint);
        paint.EndWindow();
        EntryContextMenu?.Draw(batch, white);
    }

    private void DrawThemedChoices(WidgetPaint paint)
    {
        int selectedEntry = InteractionMode == RadialMenuInteractionMode.EntryThenChoice ? LockedEntryIndex : ActiveIndex;
        long tag = selectedEntry >= 0 ? _entryChoiceTags[selectedEntry] : 0;
        bool actionable = InteractionMode != RadialMenuInteractionMode.EntryThenChoice || LockedEntryIndex >= 0;
        for (int i = 0; i < _choices.Length; i++)
        {
            bool focus = _footerFocused && i == _focusedChoiceIndex;
            var state = WidgetPaint.State(actionable && _choices[i].Enabled, selected: _choices[i].Tag == tag,
                hovered: paint.Current(_themeUpdate) && i == HoveredChoiceIndex);
            var box = paint.Begin(_drawChoiceBounds[i], "segment", state, ref _themeChoices[i], focus);
            paint.Label(box, _choices[i].Content, ref _themeChoices[i], scale: Metrics.LabelScale, endsWithDots: true);
            paint.End(box);
        }
    }
}
