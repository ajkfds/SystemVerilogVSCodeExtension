using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using SystemVerilogCore.Documents;
using SystemVerilogCore.Ui;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// A form row must be able to show the parser's own coloured declaration
/// (<c>input [7:0] DATA_I</c>) instead of a monochrome port name.
/// </summary>
/// <remarks>
/// <para>
/// <b>The shape.</b> <see cref="UiText.Text"/> is one string, so run boundaries
/// and colours cannot travel in a single node. <see cref="VerilogLabelUi"/>
/// projects a <see cref="VerilogLabel"/> onto the vocabulary the renderer
/// already has: a horizontal stack of <see cref="UiText"/> runs, each carrying
/// its <see cref="UiText.Tone"/>. No new node type, so no host has to change to
/// draw it.
/// </para>
/// <para>
/// <b>Why the tone is the parser's enum.</b> <c>VerilogColorType</c> already
/// says what a run IS (<c>Net</c> / <c>Keyword</c> / <c>Register</c>), and it is
/// what <c>VerilogLabelRun.ColorType</c> holds. A UI-side copy would be a second
/// list of palette slots that drifts the first time one is added.
/// </para>
/// </remarks>
public class UiLabelTests
{
    private static VerilogLabel Label(params (string text, VerilogColorType? tone)[] runs)
    {
        VerilogLabel label = new();
        foreach ((string text, VerilogColorType? tone) in runs)
        {
            if (tone is { } color) label.AppendText(text, color);
            else label.AppendText(text);
        }
        return label;
    }

    /// <summary>
    /// A multi-run label becomes a horizontal stack with one text per run, and
    /// each run keeps its palette slot.
    /// </summary>
    [Fact]
    public void ALabel_BecomesOneTextPerRunWithItsTone()
    {
        VerilogLabel label = Label(
            ("input ", VerilogColorType.Keyword),
            ("[7:0] ", VerilogColorType.Normal),
            ("DATA_I", VerilogColorType.Net));

        UiNode? node = VerilogLabelUi.ToUi(label);

        UiStack stack = Assert.IsType<UiStack>(node);
        Assert.True(stack.Horizontal, "the runs are pieces of one line");
        Assert.Equal(0, stack.Gap);
        Assert.Equal(3, stack.Children.Count);

        UiText[] texts = stack.Children.Cast<UiText>().ToArray();
        Assert.Equal("input ", texts[0].Text);
        Assert.Equal(VerilogColorType.Keyword, texts[0].Tone);
        Assert.Equal("[7:0] ", texts[1].Text);
        Assert.Equal("DATA_I", texts[2].Text);
        Assert.Equal(VerilogColorType.Net, texts[2].Tone);
    }

    /// <summary>
    /// The whole point: the port NAME is coloured by what the parser resolved it
    /// to, which is the thing a TextMate grammar could never do.
    /// </summary>
    [Fact]
    public void ThePortNameKeepsItsResolvedTone()
    {
        // Same word, different meanings: only the parser can tell them apart.
        VerilogLabel asNet = Label(("AAA", VerilogColorType.Net));
        VerilogLabel asRegister = Label(("AAA", VerilogColorType.Register));

        UiText net = Assert.IsType<UiText>(VerilogLabelUi.ToUi(asNet));
        UiText register = Assert.IsType<UiText>(VerilogLabelUi.ToUi(asRegister));

        Assert.Equal(VerilogColorType.Net, net.Tone);
        Assert.Equal(VerilogColorType.Register, register.Tone);
    }

    /// <summary>
    /// A single-run label stays a single <see cref="UiText"/>: a stack around it
    /// would add a layout box for nothing.
    /// </summary>
    [Fact]
    public void ASingleRun_DoesNotGainAStack()
    {
        UiText text = Assert.IsType<UiText>(
            VerilogLabelUi.ToUi(Label(("clk", VerilogColorType.Net))));

        Assert.Equal("clk", text.Text);
        Assert.Equal(VerilogColorType.Net, text.Tone);
        Assert.True(text.NoWrap, "a label is one line");
    }

    /// <summary>
    /// The runs must not wrap between each other, or the coloured pieces would
    /// land on different lines than the plain text did.
    /// </summary>
    [Fact]
    public void EveryRun_IsMarkedNoWrap()
    {
        UiStack stack = Assert.IsType<UiStack>(VerilogLabelUi.ToUi(Label(
            ("output ", VerilogColorType.Keyword),
            ("q", VerilogColorType.Register))));

        Assert.All(stack.Children.Cast<UiText>(), run => Assert.True(run.NoWrap));
    }

    /// <summary>An empty label produces no node, so a row shows nothing.</summary>
    [Fact]
    public void AnEmptyLabel_ProducesNoNode()
    {
        Assert.Null(VerilogLabelUi.ToUi(null));
        Assert.Null(VerilogLabelUi.ToUi(new VerilogLabel()));
    }

    /// <summary>
    /// The plain text form must agree with the coloured one - a tooltip and a row
    /// cannot say different things about the same port.
    /// </summary>
    [Fact]
    public void ThePlainTextMatchesTheRuns()
    {
        VerilogLabel label = Label(
            ("input ", VerilogColorType.Keyword),
            ("[7:0] ", VerilogColorType.Normal),
            ("DATA_I", VerilogColorType.Net));

        Assert.Equal("input [7:0] DATA_I", VerilogLabelUi.ToPlainText(label));
        // ...and it is the same string the label itself builds, not a second
        // concatenation that could drift.
        Assert.Equal(label.CreateString(), VerilogLabelUi.ToPlainText(label));
    }

    /// <summary>
    /// The tone must cross the wire as a camelCase NAME, not a number: the
    /// renderer looks the colour up in the table the server sends, and a number
    /// would bind the client to the enum's ordering.
    /// </summary>
    /// <remarks>
    /// The name is the enum member with its first letter lower-cased, so
    /// <c>HighLightedComment</c> becomes <c>highLightedComment</c> - the inner
    /// capital is kept. That is deliberate: the key is derived mechanically from
    /// the member name (see <c>BuildToneTable</c>), so there is no hand-written
    /// spelling list to fall out of step with the palette.
    /// </remarks>
    [Fact]
    public void TheTone_SerialisesAsAName()
    {
        UiText text = new()
        {
            Text = "clk",
            Tone = VerilogColorType.HighLightedComment,
        };

        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(text));
        Assert.Equal("highLightedComment", doc.RootElement.GetProperty("tone").GetString());
    }

    /// <summary>
    /// The tone the server ships in <c>rtl/theme</c> / <c>rtl/ui/open</c> must be
    /// keyed by exactly the spelling a <see cref="UiText.Tone"/> serialises to,
    /// or the renderer would look up a colour that is not there and paint
    /// nothing.
    /// </summary>
    [Fact]
    public void TheToneTable_IsKeyedByTheSerialisedTone()
    {
        // Same derivation the server uses (BuildToneTable), asserted here so a
        // change to one without the other fails.
        foreach (VerilogColorType colorType in VerilogColorPalette.All)
        {
            string name = colorType.ToString();
            string expectedKey = char.ToLowerInvariant(name[0]) + name.Substring(1);

            UiText text = new() { Text = "x", Tone = colorType };
            using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(text));

            Assert.Equal(expectedKey, doc.RootElement.GetProperty("tone").GetString());
        }
    }
}
