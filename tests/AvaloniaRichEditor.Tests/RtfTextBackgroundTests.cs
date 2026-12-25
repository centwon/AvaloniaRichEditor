using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;
using Color = Avalonia.Media.Color;

namespace AvaloniaRichEditor.Tests;

/// <summary>The colour behind text in RTF. Word has sixteen highlight colours and draws any other in the nearest of them: orange
/// was yellow there, a light grey white. Any other colour is written as shading, which Word and Hangul draw as it is and Hangul
/// writes itself (measured in Word 16 and Hangul 2024, 2026-12-25).</summary>
public class RtfTextBackgroundTests
{
    private static Color Rgb(int rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static string Write(params (string text, int? back)[] runs)
    {
        var p = new Paragraph();
        foreach (var (text, back) in runs) p.Inlines.Add(new Run { Text = text, Background = back is { } b ? new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Rgb(b)) : null });
        var d = new FlowDocument();
        d.Blocks.Clear();
        d.Blocks.Add(p);
        return RtfDocumentFormatter.Write(d);
    }

    private static List<(string text, int? back)> Read(string rtf)
        => RtfDocumentFormatter.Parse(rtf).Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<Run>()).Where(r => r.Text!.Length > 0)
            .Select(r => (r.Text!, r.Background is Avalonia.Media.ISolidColorBrush { Color: var c } ? c.R << 16 | c.G << 8 | c.B : (int?)null)).ToList();

    // What Word's own pen offers, as Word writes it.
    public static TheoryData<int> Pens =>
    [
        0x000000, 0x0000FF, 0x00FFFF, 0x00FF00, 0xFF00FF, 0xFF0000, 0xFFFF00, 0xFFFFFF,
        0x000080, 0x008080, 0x008000, 0x800080, 0x800000, 0x808000, 0x808080, 0xC0C0C0,
    ];

    [Theory]
    [MemberData(nameof(Pens))]
    public void AColourOfWordsPen_IsAHighlight(int colour) // Word's pen takes it off again; WordPad reads nothing else
    {
        string rtf = Write(("a ", null), ("x", colour), (" b", null));
        Assert.Matches(@"\\highlight\d+", rtf);
        Assert.DoesNotContain(@"\chcbpat", rtf);
        Assert.Equal([("a ", null), ("x", colour), (" b", null)], Read(rtf));
    }

    [Theory]
    [InlineData(0xFFA500)] // orange: yellow in Word
    [InlineData(0xE6E6E6)] // a light grey: white
    [InlineData(0xF1C40F)]
    [InlineData(0xFFFF01)]
    [InlineData(0x00008B)]
    [InlineData(0x80FF00)]
    [InlineData(0xC0C000)]
    public void AnyOtherColour_IsShading(int colour)
    {
        string rtf = Write(("a ", null), ("x", colour), (" b", null));
        string table = Regex.Match(rtf, @"\{\\colortbl;(.*?)\}").Groups[1].Value;
        string entry = $@"\red{colour >> 16}\green{colour >> 8 & 255}\blue{colour & 255}";
        int index = Array.IndexOf(table.Split(';'), entry) + 1;
        Assert.True(index > 0, table);
        Assert.Contains($@"\chshdng0\chcbpat{index}", rtf);
        Assert.DoesNotContain(@"\highlight", rtf);

        var once = Read(rtf);
        Assert.Equal([("a ", null), ("x", colour), (" b", null)], once);
        Assert.Equal(once, Read(RtfDocumentFormatter.Write(RtfDocumentFormatter.Parse(rtf)))); // and on the second trip
    }

    // RTF has no transparency: a translucent colour goes as it looks on white. Without its alpha a faint grey was black.
    [Theory]
    [InlineData(0x33000000u, 0xCCCCCC)]
    [InlineData(0x80FF0000u, 0xFF7F7F)]
    [InlineData(0x00FFFFFFu, null)]
    [InlineData(0x00000000u, null)]
    public void ATranslucentColour_GoesAsItLooksOnWhite(uint argb, int? colour)
    {
        var p = new Paragraph { Inlines = { new Run { Text = "x", Background = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)) } } };
        var d = new FlowDocument();
        d.Blocks.Clear();
        d.Blocks.Add(p);
        Assert.Equal([("x", colour)], Read(RtfDocumentFormatter.Write(d)));
    }

    // Where one colour ends and the next begins, and at the paragraph's last character, which has a group of its own.
    [Fact]
    public void Neighbours_KeepTheirOwn()
    {
        (string, int?)[] runs = [("one", 0xFFA500), ("two", 0xFFFF00), ("three", 0xE6E6E6), ("four", null), ("five", 0xFFA500)];
        Assert.Equal(runs, Read(Write(runs)));
    }

    // Hangul drew the shading of an earlier paragraph behind the bullet, which is the one text written without a group.
    [Fact]
    public void ABullet_StartsClean()
    {
        var d = RtfDocumentFormatter.Parse(Write(("x", 0xFFA500)));
        d.Blocks.Add(new Paragraph { ListType = ListKind.Bullet, Inlines = { new Run { Text = "item" } } });
        string rtf = RtfDocumentFormatter.Write(d);
        Assert.Contains(@"\plain{\*\arlvl0}", rtf);
        var back = (Paragraph)RtfDocumentFormatter.Parse(rtf).Blocks[1];
        Assert.Equal((ListKind.Bullet, "item"), (back.ListType, string.Concat(back.Inlines.OfType<Run>().Select(r => r.Text))));
    }

    [Theory]
    [InlineData(@"\chshdng1500\chcfpat0\chcbpat0", 0xD9D9D9)] // Word's Character Shading button: it came in with none
    [InlineData(@"\chshdng2500", 0xBFBFBF)]
    [InlineData(@"\chshdng10000\chcfpat1\chcbpat0", 0xFF0000)]
    [InlineData(@"\chshdng10000\chcfpat1\chcbpat2", 0xFF0000)]
    [InlineData(@"\chshdng5000\chcfpat1\chcbpat2", 0xFF8000)]
    [InlineData(@"\chshdng0\chcfpat1\chcbpat2", 0xFFFF00)]
    [InlineData(@"\chcbpat2", 0xFFFF00)]
    [InlineData(@"\chshdng5000\chcfpat1\highlight2", 0xFFFF00)] // the highlight is over it
    [InlineData(@"\chshdng99999\chcfpat1", 0xFF0000)]
    [InlineData(@"\chshdng0\chcfpat1\chcbpat0", null)]
    [InlineData(@"\chshdng-5\chcfpat1", null)]
    [InlineData(@"\chcfpat1", null)]
    [InlineData(@"\chshdng1500\plain", null)]
    [InlineData(@"\chshdng1500\chcbpat77\chcfpat99", 0xD9D9D9)] // no such colours
    public void APatternOfShading_IsTheColourItLooksLike(string words, int? colour)
        => Assert.Equal(colour == null ? [("axb", null)] : [("a", null), ("x", colour), ("b", null)],
            Read(@"{\rtf1\ansi{\colortbl;\red255\green0\blue0;\red255\green255\blue0;}a{" + words + @" x}b\par}"));
}
