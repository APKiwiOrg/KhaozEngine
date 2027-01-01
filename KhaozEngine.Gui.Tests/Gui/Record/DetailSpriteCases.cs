using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Tests.Gui;

/// <summary>What the device receives for sprites, and for the pictures of a theme.</summary>
internal static class DetailSpriteCases
{
    private const string Family = "Sprites";
    private static readonly Vector4 Full = new(0, 0, 1, 1);

    private static void Sprites(CanvasRecordScene s)
    {
        SpriteBatch batch = s.Batch;
        batch.Draw(s.White, new Rect(10.5f, 11.25f, 20, 9), new Color(.25f, .5f, .75f, 1));
        batch.Draw(s.Gear, new Rect(40, 12, 31, 17), new Vector4(.125f, .25f, .75f, .5f), new Color(1, .5f, .25f, .75f));
        batch.Draw(s.Gear, new Vector2(80.5f, 13), Color.White);
        batch.Draw(s.Gear, new Vector2(120, 40), new Vector2(30, 14), new Vector2(.25f, .75f), .5f, new Vector4(0, .5f, 1, 1), new Color(.5f, 1, .5f, .5f));
        batch.Draw(s.White, new Vector4(140, 11, 20, 18), new Color(1, 0, 0, .5f), new Color(0, 0, 1, 1));
        batch.DrawQuad(s.White, new(10, 50), new(40, 52), new(38, 70), new(12, 66), Full, new Color(.1f, .2f, .3f, 1), new Color(.4f, .5f, .6f, 1));
        batch.DrawRounded(s.White, new Vector4(50, 50, 40, 22), new Color(.75f, .5f, .25f, 1), 5, 2, 1.5f, .5f);
        batch.BlendMode = BlendMode.Additive;
        batch.Draw(s.Gear, new Rect(100, 60, 24, 16), new Color(1, 1, 1, .25f));
        batch.BlendMode = BlendMode.Alpha;
        batch.DrawMasked(s.Gear, new Vector4(130, 60, 24, 16), new Vector4(0, 0, .5f, 1), s.White, new Vector4(0, .25f, 1, .75f), new Color(1, .75f, .5f, 1), SamplerMode.Point);
    }

    internal static IEnumerable<DetailCase> All
    {
        get
        {
            yield return new(Family, "every kind of sprite", s => s.At(0, () => Sprites(s)));
            yield return new(Family, "sprites in a scaled pass with a point sampler", s => s.Through(new SkewedViewport(1.25f, .75f, -13.5f, 7.25f), 0, () => Sprites(s)));
            yield return new(Family, "sprites grouped by picture", s => s.At(0, () =>
            {
                s.Batch.GroupByTexture = true;
                Sprites(s);
            }));
            yield return new(Family, "sprites between rows and nested clips", s => s.At(0, () =>
            {
                ThemeDraw.Box(s.Batch, new(10, 10, 60, 40), "odd");
                s.Batch.Draw(s.White, new Rect(12, 12, 8, 8), Color.White);
                s.Batch.SetScissor(new Rect(15.5f, 14.25f, 50, 30));
                ThemeDraw.Box(s.Batch, new(14, 14, 60, 40), "odd.part");
                s.Batch.Draw(s.Gear, new Rect(13, 20, 24, 16), Color.White);
                s.Batch.SetScissor(new Rect(20, 5, 20, 33));
                s.Batch.Draw(s.White, new Rect(22, 22, 8, 8), new Color(0, 1, 0, 1));
                ThemeDraw.Box(s.Batch, new(18, 18, 9, 9), "odd.mark");
                s.Batch.ClearScissor();
                s.Batch.Draw(s.White, new Rect(24, 24, 8, 8), new Color(0, 0, 1, 1));
                s.Batch.ClearScissor();
                s.Batch.Draw(s.White, new Rect(26, 26, 8, 8), new Color(1, 0, 0, 1));
            }));
            foreach (int screen in (int[])[0, 1, 2, 3])
                yield return new(Family, "pictures of the theme on screen " + screen, s => s.Note("uploads", "\n" + s.Uploads.TrimEnd('\n')), screen);
        }
    }
}
