using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Tests.Gui;

/// <summary>What a running theme holds on the device, how it changes and how it ends.</summary>
internal static class ThemeAssetCases
{
    internal sealed class Stage : IDisposable
    {
        private readonly TreeViewDrawRig _rig = new();
        private readonly List<TreeViewDrawRig.Texture> _textures = [];
        internal CanvasRecordFixture Files { get; } = new CanvasRecordFixture().WithDetail();
        internal StringBuilder Notices { get; } = new();
        internal bool RefuseUpload { set => _rig.RefuseTextureUpload = value; }

        internal Stage() => _rig.TextureUpload = (texture, _, bytes) =>
        {
            if (Exhausted) throw new OutOfMemoryException("The test device has no room for this texture.");
            _textures.Add(texture);
            Picture = Convert.ToHexString(SHA256.HashData(bytes))[..16];
        };

        internal string Picture { get; private set; } = "";
        internal bool Exhausted { private get; set; }

        internal ThemeAssets Open(string theme = CanvasRecordFixture.Detail, bool notices = true, bool keep = true, List<ThemeFileStamp>? stamps = null) =>
            new(_rig.Batch.Device, PreparedTheme.Read(Files.Theme.Library, theme, 1, notices, stamps ?? [], null, keep), notices ? Note : null);

        internal ThemeAssets OpenFrom(PreparedTheme prepared) => new(_rig.Batch.Device, prepared);

        private void Note(ThemeNotice notice) => Notices.Append(CultureInfo.InvariantCulture, $"notice={notice.Kind}\t{notice.Theme}\t{notice.Name}\t{notice.Layer}\t{notice.State}\n");

        internal string Textures => string.Join(',', _textures.Select(texture => texture.IsDisposed ? "closed" : "open"));

        internal void Show(StringBuilder output, string name)
        {
            output.Append("step=").Append(name).Append('\n').Append(Notices).Append("textures=").Append(Textures).Append('\n');
            Notices.Clear();
        }

        public void Dispose()
        {
            _rig.Dispose();
            Files.Dispose();
        }
    }

    private static string Open(NativeFont font) => ThemeFileCases.Refused(() => font.VerticalMetrics(1)) == "taken" ? "open" : "closed";

    private static string Wait(Task? task)
    {
        if (task is null) return "none";
        try { task.GetAwaiter().GetResult(); return "done"; }
        catch (Exception error) { return error is ThemeRefusedException refused ? refused.Reason.ToString() : error.GetType().Name; }
    }

    private static void Names(StringBuilder output)
    {
        using var stage = new Stage();
        using ThemeAssets assets = stage.Open();
        stage.Show(output, "first");
        ThemeStyles styles = assets.Styles;
        string[] names = ["odd", "odd.part", "odd.part.more", "unknown", "unknown.odd", ".odd", "odd.", "", "paint", "slow", "faint", "ring", "card", "toast.warning.more", "box", "glow.part", "tooltip.x.y", "window.title", "bare", "odd"];
        string[] texts = ["plain.line", "plain.line.more", "nothing", "text", "deep.line", "slot.count", "slot.count"], icons = ["close", "mark", "unknown", "unknown", "gear"];
        void Look(string name)
        {
            foreach (string style in names)
            {
                StyleNumber number = styles.Style(style);
                StyleLook look = styles.Look(number, StyleState.Hover);
                output.Append(CultureInfo.InvariantCulture, $"style={style}\t{number.Value}\t{RecordBits.Four(look.Ink)}\t{RecordBits.Four(new(look.Pad.Left, look.Pad.Top, look.Pad.Right, look.Pad.Bottom))}\n");
            }
            foreach (string text in texts) output.Append(CultureInfo.InvariantCulture, $"text={text}\t{styles.Text(text).Value}\t{RecordBits.Float(styles.Look(styles.Text(text)).Size)}\n");
            foreach (string icon in icons) output.Append(CultureInfo.InvariantCulture, $"icon={icon}\t{styles.Icon(icon).Value}\t{styles.Letter(styles.Icon(icon))}\n");
            output.Append("hint=").Append(styles.HintInk(StyleState.Rest) is { } ink ? RecordBits.Four(ink) : "none").Append(',').Append(styles.HintInk(StyleState.Hover) is { } hovered ? RecordBits.Four(hovered) : "none").Append("\tsmall=").Append(styles.Compact).Append('\n');
            stage.Show(output, name);
        }
        Look("ordinary");
        styles.Compact = true;
        Look("small");
        assets.Resize(1.5f).GetAwaiter().GetResult();
        output.Append("applied=").Append(assets.ApplyReady()).Append("\tfactor=").Append(RecordBits.Float(assets.Factor)).Append('\n');
        Look("resized");
        styles.Compact = false;
        Look("ordinary again");
        string path = Path.Combine(stage.Files.Theme.Folder(CanvasRecordFixture.Detail), "theme.json");
        string json = File.ReadAllText(path);
        File.WriteAllText(path, json.Replace("\"odd.part\"", "\"even.part\"", StringComparison.Ordinal).Replace("\"deep.line\"", "\"high.line\"", StringComparison.Ordinal).Replace("#c0d0e0", "#c1d1e1", StringComparison.Ordinal).Replace("\"up\": \"0055\"", "\"mark\": \"0055\"", StringComparison.Ordinal));
        styles.Compact = true;
        output.Append("check=").Append(Wait(assets.CheckForChanges(stage.Files.Theme.Library))).Append("\tapplied=").Append(assets.ApplyReady()).Append('\n');
        Look("other names");
    }

    private static void Quiet(StringBuilder output)
    {
        using var stage = new Stage();
        using ThemeAssets assets = stage.Open(notices: false);
        assets.Styles.Style("unknown");
        assets.Styles.Text("unknown");
        assets.Styles.Icon("unknown");
        assets.Resize(2).GetAwaiter().GetResult();
        output.Append("applied=").Append(assets.ApplyReady()).Append("\tnotices=").Append(assets.Styles.Theme.Notices.Length).Append('\n');
        stage.Show(output, "quiet");
    }

    private static void Requests(StringBuilder output)
    {
        using var stage = new Stage();
        ThemeAssets assets = stage.Open();
        ThemeLibrary library = stage.Files.Theme.Library;
        NativeFont font = assets.Font(0);
        void State(string name)
        {
            output.Append("state=").Append(name).Append("\tfactor=").Append(RecordBits.Float(assets.Factor)).Append("\tfont=").Append(Open(font))
                .Append("\tsame=").Append(ReferenceEquals(font, assets.Font(0))).Append("\tpending=").Append(assets.PendingPreparation is not null).Append("\ttextures=").Append(stage.Textures).Append("\tpicture=").Append(stage.Picture).Append('\n');
        }
        output.Append("apply without a request=").Append(assets.ApplyReady()).Append('\n');
        output.Append("check=").Append(Wait(assets.CheckForChanges(library))).Append("\tapplied=").Append(assets.ApplyReady()).Append('\n');
        State("nothing changed");
        Task first = assets.Resize(1.25f), second = assets.Resize(1.5f), third = assets.Resize(1.75f);
        output.Append("check while one runs=").Append(Wait(assets.CheckForChanges(library))).Append("\tsecond=").Append(Wait(second)).Append("\tfirst=").Append(Wait(first)).Append('\n');
        output.Append("applied=").Append(assets.ApplyReady()).Append('\n');
        State("first");
        output.Append("third=").Append(Wait(third)).Append("\tapplied=").Append(assets.ApplyReady()).Append('\n');
        State("third");
        string folder = stage.Files.Theme.Folder(CanvasRecordFixture.Detail), path = Path.Combine(folder, "walk.png");
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(5));
        output.Append("touched=").Append(Wait(assets.CheckForChanges(library, 2))).Append("\tapplied=").Append(assets.ApplyReady()).Append('\n');
        State("touched");
        output.Append("again=").Append(Wait(assets.CheckForChanges(library))).Append("\tapplied=").Append(assets.ApplyReady()).Append('\n');
        State("again");
        byte[] picture = File.ReadAllBytes(path);
        File.Delete(path);
        for (int i = 0; i < 2; i++)
        {
            Task? check = assets.CheckForChanges(library);
            output.Append("gone=").Append(Wait(check)).Append("\tapplied=").Append(check?.IsFaulted == true ? ThemeFileCases.Refused(() => assets.ApplyReady()) : assets.ApplyReady()).Append('\n');
            State("gone");
        }
        File.WriteAllBytes(path, picture);
        output.Append("back=").Append(Wait(assets.CheckForChanges(library))).Append("\tapplied=").Append(assets.ApplyReady()).Append('\n');
        State("back");
        File.Copy(Path.Combine(folder, "stroll.png"), path, overwrite: true);
        output.Append("other=").Append(Wait(assets.CheckForChanges(library))).Append("\tapplied=").Append(assets.ApplyReady()).Append('\n');
        State("other picture");
        output.Append("resized=").Append(Wait(assets.Resize(1.5f))).Append("\tapplied=").Append(assets.ApplyReady()).Append('\n');
        State("other picture in another size");
        stage.RefuseUpload = true;
        output.Append("refused=").Append(Wait(assets.Resize(3))).Append("\tapplied=").Append(ThemeFileCases.Refused(() => assets.ApplyReady())).Append('\n');
        stage.RefuseUpload = false;
        State("refused");
        stage.Exhausted = true;
        output.Append("no room=").Append(Wait(assets.Resize(3))).Append("\tapplied=").Append(ThemeFileCases.Refused(() => assets.ApplyReady())).Append('\n');
        stage.Exhausted = false;
        State("no room");
        ThemeAssets plain = stage.Open(ThemeLibrary.Plain);
        output.Append("files to look at=").Append(plain.CheckForChanges(library) is not null).Append('\n');
        plain.Dispose();
        string elsewhere = "";
        var thread = new Thread(() => elsewhere = string.Join(',', ThemeFileCases.Refused(() => assets.ApplyReady()), ThemeFileCases.Refused(() => assets.Resize(1)),
            ThemeFileCases.Refused(() => assets.CheckForChanges(library)), ThemeFileCases.Refused(assets.Dispose)));
        thread.Start();
        thread.Join();
        output.Append("other thread=").Append(elsewhere).Append('\n');
        Task running = assets.Resize(1), queued = assets.Resize(2);
        running.GetAwaiter().GetResult();
        assets.Dispose();
        assets.Dispose();
        output.Append("queued=").Append(Wait(queued)).Append("\tfont=").Append(Open(font)).Append("\ttextures=").Append(stage.Textures).Append("\tafter=")
            .AppendJoin(',', ThemeFileCases.Refused(() => assets.ApplyReady()), ThemeFileCases.Refused(() => assets.Resize(1)), ThemeFileCases.Refused(() => assets.CheckForChanges(library)), assets.PendingPreparation is null).Append('\n');
    }

    private static void Ends(StringBuilder output)
    {
        using var stage = new Stage();
        ThemeAssets assets = stage.Open(keep: false);
        output.Append("resize without pictures=").Append(ThemeFileCases.Refused(() => assets.Resize(2))).Append('\n');
        ThemeLibrary library = stage.Files.Theme.Library;
        string path = Path.Combine(stage.Files.Theme.Folder(), "alternate.ttf");
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(5));
        int fonts = assets.Styles.Theme.Fonts.Length;
        NativeFont[] before = [.. Enumerable.Range(0, fonts).Select(assets.Font)];
        output.Append("touched=").Append(Wait(assets.CheckForChanges(library))).Append("\tapplied=").Append(assets.ApplyReady()).Append("\tfonts=")
            .AppendJoin(',', before.Select((face, i) => Open(face) + (ReferenceEquals(face, assets.Font(i)) ? " kept" : " new"))).Append('\n');
        output.Append("resize=").Append(ThemeFileCases.Refused(() => assets.Resize(2))).Append('\n');
        NativeFont[] last = [.. Enumerable.Range(0, fonts).Select(assets.Font)];
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(5));
        Task pending = assets.CheckForChanges(library)!;
        pending.GetAwaiter().GetResult();
        assets.Dispose();
        output.Append("closed=").AppendJoin(',', last.Select(Open)).Append("\tcandidate=").Append(ThemeFileCases.Refused(() => ((Task<PreparedTheme?>)pending).Result!.TakeFonts())).Append("\ttextures=").Append(stage.Textures).Append('\n');
        var closed = stage.Files.Theme.Prepare();
        closed.Dispose();
        output.Append("taken twice=").Append(ThemeFileCases.Refused(() => closed.TakeFonts())).Append("\tassets=").Append(ThemeFileCases.Refused(() => stage.OpenFrom(closed))).Append("\ttextures=").Append(stage.Textures).Append('\n');
    }

    private static void Broken(StringBuilder output)
    {
        foreach (var (name, change) in new (string, Action<CanvasRecordFixture>)[]
        {
            ("whole", _ => { }), ("a font that is no font", files => files.Theme.WriteFile("primary.ttf", "no font"u8)), ("a picture that is no picture", files => files.Theme.WriteFile("iron.png", ThemeFixture.PngStart(16, 16))),
            ("an icon without an outline", files => Change(files, "\"0057\"", "\"0020\"")), ("an icon that the font lacks", files => Change(files, "\"0057\"", "\"e123\"")),
        })
        {
            using var stage = new Stage();
            change(stage.Files);
            output.Append(name).Append('=').Append(ThemeFileCases.Refused(() => stage.Open(ThemeFixture.Main).Dispose())).Append("\ttextures=").Append(stage.Textures).Append('\n');
        }

        static void Change(CanvasRecordFixture files, string from, string to)
        {
            string path = Path.Combine(files.Theme.Folder(), "theme.json");
            File.WriteAllText(path, File.ReadAllText(path).Replace(from, to, StringComparison.Ordinal));
        }
    }

    private static void Faces(StringBuilder output)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(ThemeFixture.Main, json =>
        {
            foreach (var (name, file) in new[] { ("a", "one.ttf"), ("b", "one.ttf"), ("c", "two.ttf"), ("d", "default.ttf"), ("e", "deep/one.ttf") })
            {
                ThemeFixture.Set(json, "fonts/" + name, $$"""{"file":"{{file}}"}""");
                ThemeFixture.Set(json, "texts/t." + name, $$"""{"font":"{{name}}"}""");
            }
        });
        fixture.WriteRenderableFont();
        var time = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        foreach (string file in (string[])["one.ttf", "two.ttf", "default.ttf", "deep/one.ttf"])
        {
            fixture.WriteFile(file, KhaozEngine.Render2D.DefaultFont.Bytes);
            File.SetLastWriteTimeUtc(Path.Combine(fixture.Folder(), file), time);
        }
        ThemeFonts? previous = null;
        foreach (string change in (string[])["none", "later", "longer", "none"])
        {
            string path = Path.Combine(fixture.Folder(), "two.ttf");
            if (change == "later") File.SetLastWriteTimeUtc(path, time.AddSeconds(3));
            if (change == "longer")
            {
                DateTime kept = File.GetLastWriteTimeUtc(path);
                fixture.WriteFile("two.ttf", [.. KhaozEngine.Render2D.DefaultFont.Bytes, 0]);
                File.SetLastWriteTimeUtc(path, kept);
            }
            var stamps = new List<ThemeFileStamp>();
            Theme theme = ThemeReader.Build(ThemeStack.Read(fixture.Library, ThemeFixture.Main, stamps), ThemeFixture.Main, false, stamps);
            ThemeFonts fonts = ThemeFonts.Read(theme, stamps, previous);
            NativeFont[] faces = [.. Enumerable.Range(0, theme.Fonts.Length).Select(i => fonts[i])];
            output.Append("faces=").Append(change).Append('\t').AppendJoin(',', faces.Select(face => Array.IndexOf(faces, face)));
            if (previous is { } last)
            {
                NativeFont[] old = [.. Enumerable.Range(0, theme.Fonts.Length).Select(i => last[i])];
                last.Dispose();
                output.Append("\tkept=").AppendJoin(',', old.Select(face => Open(face) + Array.IndexOf(faces, face).ToString(CultureInfo.InvariantCulture)));
            }
            output.Append('\n');
            previous = fonts;
        }
        previous!.Retain().Dispose();
        NativeFont one = previous[0];
        output.Append("one owner left=").Append(Open(one));
        previous.Dispose();
        output.Append("\tnone left=").Append(Open(one)).Append('\n');
    }

    internal static IEnumerable<(string, Action<StringBuilder>)> All =>
    [
        ("names, notices and both sizes", Names), ("no notices when nobody asks", Quiet), ("requests and refusals", Requests), ("the end of a theme", Ends), ("faces that files share", Faces), ("files that cannot be used", Broken),
    ];
}
