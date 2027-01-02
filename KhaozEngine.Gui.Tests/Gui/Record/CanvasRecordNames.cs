using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Tests.Gui;

internal sealed class CanvasRecordNames(WindowTheme? theme)
{
    private readonly Dictionary<ulong, string> _images = new();
    private readonly Dictionary<ulong, string> _fonts = new();
    private readonly Dictionary<ulong, List<AtlasFrame>> _atlas = new();
    private ThemeAssets? _indexedAssets;
    private ThemeAtlas? _indexedAtlas;

    private readonly record struct AtlasFrame(string Name, int Page, int Frame, Vector4 Uv);

    internal void Register(ulong token, string name) => _images.Add(token, name);

    internal void Update()
    {
        ThemeAssets assets = theme!.Assets;
        if (ReferenceEquals(_indexedAssets, assets) && ReferenceEquals(_indexedAtlas, assets.Atlas)) return;
        _indexedAssets = assets;
        _indexedAtlas = assets.Atlas;
        _fonts.Clear();
        _atlas.Clear();
        for (int i = 0; i < assets.Styles.Theme.Fonts.Length; i++)
            _fonts.TryAdd(assets.Font(i).Token, assets.Styles.Theme.Fonts[i].File.RelativePath);

        for (int i = 0; i < assets.Styles.Theme.Pictures.Length; i++)
        {
            ref readonly var image = ref assets.Atlas.Image(i);
            ulong token = NativeCanvas.Token(assets.Atlas.Texture(image.Page));
            if (!_atlas.TryGetValue(token, out var frames)) _atlas.Add(token, frames = []);
            for (int frame = 0; frame < image.Frames.Length; frame++)
                frames.Add(new(image.Picture.Name, image.Page, frame, image.Frames[frame]));
        }
    }

    internal string Font(ulong token) => _fonts.TryGetValue(token, out string? file)
        ? file : throw new InvalidOperationException("A row references an unregistered font.");

    internal string Texture(TreeViewDrawRig.Texture texture) =>
        _images.TryGetValue(texture.NativeToken, out string? name) ? name :
        theme is null ? FormattableString.Invariant($"picture:{texture.Width}x{texture.Height}") : throw new InvalidOperationException("A sprite references an unregistered picture.");

    internal string Picture(ulong token, ReadOnlySpan<float> rectangle)
    {
        if (_images.TryGetValue(token, out string? name)) return name;
        if (!_atlas.TryGetValue(token, out var frames))
            throw new InvalidOperationException("A row references an unregistered picture.");
        Vector4 uv = new(rectangle[0], rectangle[1], rectangle[2], rectangle[3]);
        foreach (var frame in frames)
            if (uv == frame.Uv || Contains(frame.Uv, uv))
                return $"{frame.Name}@{frame.Page}/{frame.Frame}/{RecordBits.Four(frame.Uv)}";
        throw new InvalidOperationException($"Atlas page {frames[0].Page} has no picture at {RecordBits.Four(uv)}.");
    }

    private static bool Contains(Vector4 outer, Vector4 inner) =>
        inner.Z > 0 && inner.W > 0 && inner.X >= outer.X && inner.Y >= outer.Y &&
        inner.X + inner.Z <= outer.X + outer.Z && inner.Y + inner.W <= outer.Y + outer.W;
}
