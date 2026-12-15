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

    // ------------------------------------------------------------------
    // The row a form actually renders
    // ------------------------------------------------------------------

    /// <summary>The text of every run in a rendered row, in order.</summary>
    private static string RowText(UiNode node)
    {
        if (node is UiText text) return text.Text;
        UiStack stack = Assert.IsType<UiStack>(node);
        return string.Concat(stack.Children.Select(RowText));
    }

    /// <summary>Every run of a rendered row, flattened.</summary>
    private static List<UiText> RowRuns(UiNode node)
    {
        if (node is UiText text) return new List<UiText> { text };
        UiStack stack = Assert.IsType<UiStack>(node);
        return stack.Children.SelectMany(RowRuns).ToList();
    }

    /// <summary>
    /// Builds the expression node of one row through the real controller.
    /// </summary>
    private static UiNode ExpressionOf(UiSelectionRow row)
    {
        UiSelectionForm form = new()
        {
            Title = "t",
            Rows = new[] { row },
        };
        UiSelectionFormController controller = new(form);
        UiStack root = Assert.IsType<UiStack>(controller.Build());

        // The rows live in the "rows" stack; a row itself is "select:<index>"
        // (the id a click echoes back).
        UiStack rows = root.Children.OfType<UiStack>()
            .Single(stack => stack.Id == "rows");
        UiStack line = rows.Children.OfType<UiStack>()
            .Single(stack => stack.Id != null
                && stack.Id.StartsWith("select:", StringComparison.Ordinal));

        return line.Children
            .Single(child => child.Id != null
                && child.Id.StartsWith("expr:", StringComparison.Ordinal));
    }

    /// <summary>
    /// A coloured row must still show WHAT it writes and WHAT accepting changes
    /// it to. The coloured form replaces the row's plain text, not its
    /// information: rendering only the label would silently drop the connection
    /// the user is deciding about.
    /// </summary>
    [Fact]
    public void AColouredRow_StillShowsTheValueAndTheCandidate()
    {
        UiNode expression = ExpressionOf(new UiSelectionRow
        {
            Key = "DATA_I",
            Label = "DATA_I",
            RichLabel = VerilogLabelUi.ToUi(Label(
                ("input ", VerilogColorType.Keyword),
                ("DATA_I", VerilogColorType.Net))),
            ValueTone = VerilogColorType.Net,
            CurrentValue = "aa",
            Candidates = new[] { "bb" },
        });

        string text = RowText(expression);

        // The port declaration, the value it writes, and the candidate - the
        // same three things the plain row draws.
        Assert.Contains("input ", text);
        Assert.Contains("DATA_I", text);
        Assert.Contains("(aa)", text);
        Assert.Contains("bb", text);
    }

    /// <summary>
    /// The value and the candidate are signal references, so they carry the
    /// row's <see cref="UiSelectionRow.ValueTone"/>; the punctuation does not.
    /// </summary>
    [Fact]
    public void TheValueAndCandidate_CarryTheSignalTone()
    {
        UiNode expression = ExpressionOf(new UiSelectionRow
        {
            Key = "DATA_I",
            Label = "DATA_I",
            RichLabel = VerilogLabelUi.ToUi(Label(("DATA_I", VerilogColorType.Net))),
            ValueTone = VerilogColorType.Register,
            CurrentValue = "aa",
            Candidates = new[] { "bb" },
        });

        List<UiText> runs = RowRuns(expression);

        Assert.Equal(VerilogColorType.Register, runs.Single(run => run.Text == "aa").Tone);
        Assert.Equal(VerilogColorType.Register, runs.Single(run => run.Text == "bb").Tone);

        // The brackets and the arrow are the form's own voice, not something the
        // parser resolved, so they must not pretend to be a declaration.
        Assert.Null(runs.Single(run => run.Text == "(").Tone);
        Assert.Null(runs.Single(run => run.Text == ")").Tone);
    }

    /// <summary>
    /// A row that keeps what is written has no candidate to colour, but the
    /// marker must still be readable - and it must not be painted as a signal.
    /// </summary>
    [Fact]
    public void AKeptRow_ShowsTheMarkerWithoutASignalTone()
    {
        UiNode expression = ExpressionOf(new UiSelectionRow
        {
            Key = "DATA_I",
            Label = "DATA_I",
            RichLabel = VerilogLabelUi.ToUi(Label(("DATA_I", VerilogColorType.Net))),
            ValueTone = VerilogColorType.Net,
            CurrentValue = "aa[1]",
            Candidates = new[] { "aa" },
            KeepsExistingValue = true,
        });

        string text = RowText(expression);
        Assert.Contains("(aa[1])", text);
        Assert.Contains("kept as written", text);

        List<UiText> runs = RowRuns(expression);
        Assert.Null(runs.Single(run => run.Text == " (kept as written)").Tone);
    }
}
