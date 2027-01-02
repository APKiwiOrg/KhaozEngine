using System;
using System.Collections.Generic;
using System.Text;
using KhaozEngine.App;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gui;
using Xunit;

namespace KhaozEngine.Tests.Gui;

/// <summary>The names that each widget asks for and that the theme does not know, as a developer reads them in the log.</summary>
public sealed class ThemeNameRecordTests : RecordTest
{
    [Fact]
    public void Each_widget_asks_for_the_same_names()
    {
        var output = new StringBuilder("case=bars\n");
        Write(output, Losses);
        output.Append("case=widgets\n");
        Write(output, CanvasDetailRecordTests.Naked());
        output.Append("case=dialogs\n");
        Write(output, Dialogs);
        string? difference = RecordGolden.Check("ThemeNames", output.ToString(), dense: true);
        Assert.True(difference is null, difference);
    }

    private sealed class Asked : ILogSink
    {
        internal List<string> Names { get; } = [];
        public void Emit(in LogEntry entry)
        {
            const string unknown = " has no ";
            int at = entry.Message.IndexOf(unknown, StringComparison.Ordinal);
            Names.Add(at >= 0 ? entry.Message[(at + unknown.Length)..^1] : "another warning");
        }

        public void Flush() { }
        public void Dispose() { }
    }

    private static void Bars(CanvasRecordScene s, params ProgressBar[] bars) => s.At(0, () => { foreach (ProgressBar bar in bars) bar.Draw(s.Batch, s.White); });

    private static void Write(StringBuilder output, IEnumerable<DetailCase> cases)
    {
        using var fixture = new CanvasRecordFixture().WithNaked();
        foreach (DetailCase entry in cases)
        {
            var asked = new Asked();
            using var log = new LogManager(new LoggerOptions { Sinks = { asked }, Synchronous = true });
            using var scene = new CanvasRecordScene(fixture, 0, log.GetLogger("Theme"), development: true, CanvasRecordFixture.Naked);
            scene.Record(entry.Variant, new StringBuilder(), entry.Draw);
            output.Append(entry.Name).Append('=').AppendJoin(", ", asked.Names).Append('\n');
        }
    }

    private static IEnumerable<DetailCase> Dialogs =>
        [new("", "a dialog with one answer", s => s.At(0, () => new PopupPanel { Viewport = new(900, 700), TitleFont = s.Font, BodyFont = s.Font }.Draw(s.Batch, s.White, new()))), new("", "an open list that shows all its rows", OpenList)];

    private static void OpenList(CanvasRecordScene s)
    {
        var list = new Dropdown([new DropdownOption(LocalizedText.Raw("Once"), 1), new DropdownOption(LocalizedText.Raw("Ever"), 2)], new(20, 20, 130, 31)) { PopupViewport = new(0, 0, 400, 300) };
        var hand = new DetailHand(s);
        foreach (Action move in (Action[])[() => hand.Press(new(40, 30)), () => hand.Release(new(40, 30)), hand.Away])
            s.At(20, () =>
            {
                move();
                list.Update(hand.Pointer);
                list.Draw(s.Batch, s.White, s.Font);
                list.DrawOverlay(s.Batch, s.White, s.Font, hand.Pointer);
            });
    }

    private static IEnumerable<DetailCase> Losses =>
    [
        new("", "a bar without a loss", s => Bars(s, new ProgressBar(new(20, 20, 200, 20), .4f))),
        new("", "a bar with a loss", s => Bars(s, new ProgressBar(new(20, 20, 200, 20), .4f) { LossFraction = .6f })),
        new("", "a bar that follows its loss", s => Bars(s, new ProgressBar(new(20, 20, 200, 20), .4f) { FollowLoss = true })),
    ];
}
