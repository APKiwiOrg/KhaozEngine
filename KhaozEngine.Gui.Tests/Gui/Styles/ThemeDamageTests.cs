using System;
using System.Collections.Generic;
using System.Text;
using KhaozEngine.Gui.Styles;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeDamageTests
{
    private const int Files = 5_000;

    [Fact]
    public void A_damaged_file_is_read_or_refused_with_a_reason()
    {
        using ThemeFixture themes = Neutral();
        byte[] good = Encoding.UTF8.GetBytes(NeutralNode().ToJsonString());
        var folder = new ThemeFolder(Main, themes.Folder());
        var random = new Random(20261231);
        var reasons = new HashSet<ThemeRefusal>();
        int read = 0;
        for (int i = 0; i < Files; i++)
        {
            byte[] damaged = Damage(good, i % 4, random);
            try
            {
                ThemeReader.Build(ThemeDocumentReader.Read(damaged, folder), Main, findHiddenStates: true);
                read++;
            }
            catch (ThemeRefusedException refused)
            {
                reasons.Add(refused.Reason);
            }
            catch (Exception error)
            {
                Assert.Fail($"File {i} came out as {error.GetType().Name}: {Convert.ToBase64String(damaged)}");
            }
        }
        Assert.InRange(read, 1, Files - 1);
        Assert.True(reasons.Count > 10, $"Only {reasons.Count} reasons were reached.");
    }

    private static byte[] Damage(byte[] good, int kind, Random random)
    {
        int at = random.Next(good.Length), length = random.Next(1, 200);
        length = Math.Min(length, good.Length - at);
        switch (kind)
        {
            case 0:
                return good[..at];
            case 1:
                byte[] changed = [.. good];
                for (int i = random.Next(1, 4); i > 0; i--) changed[random.Next(changed.Length)] = (byte)random.Next(256);
                return changed;
            case 2:
                return [.. good[..(at + length)], .. good[at..]];
            default:
                // Figures, signs and letters change places, so the file mostly stays JSON.
                byte[] swapped = [.. good];
                ReadOnlySpan<byte> signs = "0123456789-.e$#abn"u8;
                for (int tries = 0; tries < 400; tries++)
                {
                    int place = random.Next(swapped.Length);
                    if (signs.IndexOf(swapped[place]) < 0) continue;
                    swapped[place] = signs[random.Next(signs.Length)];
                    break;
                }
                return swapped;
        }
    }
}
