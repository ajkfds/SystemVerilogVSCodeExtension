using System.Collections.Generic;
using System.Linq;
using SystemVerilogCore.Documents;
using SystemVerilogCore.Ui;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The row form is now <b>built from <see cref="UiForm"/>/<see cref="UiItem"/></b>,
/// not emitted as <see cref="UiNode"/>s by hand.
/// </summary>
/// <remarks>
/// <para>
/// <b>What changed and why it is pinned here.</b> The form used to build its tree
/// directly and recover the meaning of a click from an id string
/// (<c>"accept:3"</c> → split on <c>':'</c> → <c>int.TryParse</c> → call a
/// method). Both halves described the same structure, so every state change meant
/// writing the shape again. Now the structure IS the state: a row item closes over
/// its own index, and the rules (which value a row writes, what the three states
/// mean) live in <see cref="UiSelectionModel"/>.
/// </para>
/// <para>
/// <b>Ids are still explicit.</b> <c>select:1</c> / <c>accept:1</c> /
/// <c>apply</c> / <c>cancel</c> are the client's identity for a node, so they are
/// kept on the items. That is what makes this a refactor of the server rather than
/// a change to the protocol, and it is asserted below.
/// </para>
/// </remarks>
public class UiSelectionViewTests
{
    private static List<UiSelectionRow> Rows() => new()
    {
        new UiSelectionRow
        {
            Key = "a",
            Label = "a",
            Direction = "input",
            Candidates = new[] { "sig_a", "alt_a" },
        },
        new UiSelectionRow
        {
            Key = "b",
            Label = "b",
            Direction = "output",
            CurrentValue = "old_b",
            Candidates = new[] { "new_b" },
        },
    };

    private static UiSelectionView View()
    {
        UiSelectionView view = new(new UiSelectionModel(Rows()))
        {
            Title = "test form",
            Subtitle = "pick something",
            Apply = (_, _) => new UiSelectionApplyResult { Start = 0, End = 1, NewText = "x" },
            ResolveIndex = () => 0,
        };
        return view;
    }

    private static List<UiNode> Flatten(UiNode node)
    {
        List<UiNode> all = new() { node };
        if (node is UiStack stack)
        {
            foreach (UiNode child in stack.Children) all.AddRange(Flatten(child));
        }
        return all;
    }

    private static List<string> Texts(UiNode tree)
        => Flatten(tree).OfType<UiText>().Select(t => t.Text).ToList();

    // ------------------------------------------------------------------
    // The layering
    // ------------------------------------------------------------------

    /// <summary>
    /// The form is a <see cref="UiForm"/>: the items are the state, and
    /// <see cref="UiSelectionView.Build"/> is the only place that projects them.
    /// </summary>
    [Fact]
    public void TheForm_IsBuiltFromItemsNotNodes()
    {
        UiSelectionView view = View();

        UiForm form = view.BuildForm();

        // A form is made of items, so the structure can be inspected (and changed)
        // without rebuilding a node tree.
        Assert.NotEmpty(form.Contents);
        Assert.Equal("test form", form.Title);
        // The row panel and the button panel are items of the form.
        Assert.Contains(form.Contents, item => item is UiPanel panel && panel.Id == "rows");
        Assert.Contains(form.Contents, item => item is UiPanel panel && panel.Horizontal);
        Assert.Equal(UiForm.RootNodeId, UiSelectionView.RootNodeId);
    }

    /// <summary>
    /// The ids the wire used to carry are still on the nodes, so a host (or a
    /// stylesheet) that keys off them keeps working.
    /// </summary>
    [Fact]
    public void TheDocumentedNodeIds_AreStillEmitted()
    {
        List<string?> ids = Flatten(View().Build()).Select(n => n.Id).ToList();

        Assert.Contains("rows", ids);
        Assert.Contains("header", ids);
        Assert.Contains("hint", ids);
        Assert.Contains("apply", ids);
        Assert.Contains("cancel", ids);

        Assert.Contains("select:0", ids);
        Assert.Contains("select:1", ids);
        Assert.Contains("expr:0", ids);
        Assert.Contains("marker:0", ids);
        Assert.Contains("dir:0", ids);
        Assert.Contains("state:0", ids);
        Assert.Contains("accept:1", ids);
        Assert.Contains("reject:1", ids);
    }

    /// <summary>
    /// No id is parsed back: the handlers are closed over the row they belong to,
    /// so a click on <c>accept:1</c> decides row 1 even though nothing ever looks at
    /// the string.
    /// </summary>
    /// <remarks>
    /// The observable consequence of "no id parsing" is that the ids are free to be
    /// anything: the same decision arrives whichever id the client echoes, because
    /// the handler is what carries the meaning.
    /// </remarks>
    [Fact]
    public void ARowButton_DecidesItsOwnRow()
    {
        UiSelectionView view = View();

        view.Handle(new UiEvent { Kind = "click", NodeId = "accept:1" });

        Assert.Equal("new_b", view.GetResult("b"));
        // the untouched row keeps what was written
        Assert.Null(view.GetResult("a"));
    }

    // ------------------------------------------------------------------
    // The rules (UiSelectionModel)
    // ------------------------------------------------------------------

    /// <summary>
    /// "Accept" means <c>Candidates[0]</c>, and the selection advances - the
    /// desktop window's Accept() followed by moveDownWard().
    /// </summary>
    [Fact]
    public void Accept_TakesTheFirstCandidateAndAdvances()
    {
        UiSelectionView view = View();

        view.Handle(new UiEvent { Kind = "key", Key = "ArrowLeft" });

        Assert.Equal("sig_a", view.GetResult("a"));
        Assert.Equal(1, view.SelectedIndex);
    }

    /// <summary>Right leaves the row out and advances.</summary>
    [Fact]
    public void Reject_ClearsTheValueAndAdvances()
    {
        UiSelectionView view = View();

        view.Handle(new UiEvent { Kind = "key", Key = "ArrowRight" });

        Assert.Null(view.GetResult("a"));
        Assert.Equal(1, view.SelectedIndex);
    }

    /// <summary>
    /// A row whose value is an expression keeps it when accepted: the candidates
    /// are whole names, so replacing <c>AAA[2:1]</c> would drop the select.
    /// </summary>
    [Fact]
    public void Accept_KeepsAnExpressionValue()
    {
        UiSelectionView view = new(new UiSelectionModel(new[]
        {
            new UiSelectionRow
            {
                Key = "d",
                Label = "d",
                CurrentValue = "AAA[2:1]",
                Candidates = new[] { "AAA" },
                KeepsExistingValue = true,
            },
        }))
        {
            Title = "keep",
        };

        view.Handle(new UiEvent { Kind = "key", Key = "ArrowLeft" });

        Assert.Equal("AAA[2:1]", view.GetResult("d"));
    }

    /// <summary>Down / Up clamp at both ends, like the desktop window.</summary>
    [Fact]
    public void ArrowKeys_MoveTheSelectionAndClamp()
    {
        UiSelectionView view = View();

        view.Handle(new UiEvent { Kind = "key", Key = "ArrowDown" });
        Assert.Equal(1, view.SelectedIndex);

        view.Handle(new UiEvent { Kind = "key", Key = "ArrowDown" });
        Assert.Equal(1, view.SelectedIndex);

        view.Handle(new UiEvent { Kind = "key", Key = "ArrowUp" });
        Assert.Equal(0, view.SelectedIndex);
    }

    /// <summary>The three states are one rule, shared by both hosts.</summary>
    [Theory]
    [InlineData(null, null, UiState.Empty)]
    [InlineData(null, "x", UiState.Accepted)]
    [InlineData("x", "x", UiState.Kept)]
    [InlineData("x", "y", UiState.Accepted)]
    [InlineData("x", null, UiState.Rejected)]
    public void StateOf_MatchesTheDesktopRule(string? current, string? result, UiState expected)
        => Assert.Equal(expected, UiSelectionModel.StateOf(current, result));

    // ------------------------------------------------------------------
    // Rendering
    // ------------------------------------------------------------------

    /// <summary>
    /// The row reads <c>.port(value) → candidate</c>, and the arrow only appears
    /// when the candidate differs from what will be written.
    /// </summary>
    [Fact]
    public void ARow_ReadsAsPortValueAndCandidate()
    {
        List<string> texts = Texts(View().Build());

        Assert.Contains(".a() \u2192 sig_a +1", texts);
        Assert.Contains(".b(old_b) \u2192 new_b", texts);
    }

    /// <summary>
    /// Only a row that HAS a candidate is emphasised (bold); a row with nothing
    /// to pick stays plain, so the bold marks the rows the user can act on.
    /// </summary>
    [Fact]
    public void OnlyARowWithCandidates_IsEmphasised()
    {
        UiSelectionView view = new(new UiSelectionModel(new[]
        {
            new UiSelectionRow { Key = "with", Label = "with", Candidates = new[] { "sig" } },
            new UiSelectionRow { Key = "without", Label = "without" },
        }))
        {
            Title = "emphasis",
        };

        List<UiNode> nodes = Flatten(view.Build());

        Assert.Equal(UiStyle.Emphasis, nodes.First(n => n.Id == "expr:0").Style);
        Assert.NotEqual(UiStyle.Emphasis, nodes.First(n => n.Id == "expr:1").Style);
    }

    /// <summary>
    /// A navigation list (Connection Check, the Property form) draws no per-row
    /// decision and no apply button: its rows are places, not values.
    /// </summary>
    [Fact]
    public void ANavigationList_DrawsNoDecisionControls()
    {
        UiSelectionView view = new(new UiSelectionModel(new[]
        {
            new UiSelectionRow { Key = "0", Label = "DRIVER   assign" },
            new UiSelectionRow { Key = "1", Label = "RECEIVER used" },
        }))
        {
            Title = "trace",
            RenderRow = (row, _) => "rendered:" + row.Key,
            Activate = (_, _) => System.Array.Empty<HostAction>(),
        };

        List<UiNode> nodes = Flatten(view.Build());

        Assert.DoesNotContain(nodes, n => n.Id == "accept:0");
        Assert.DoesNotContain(nodes, n => n.Id == "reject:0");
        Assert.DoesNotContain(nodes, n => n.Id == "apply");
        Assert.Contains("rendered:0", Texts(view.Build()));
    }

    /// <summary>
    /// A navigation row carries NO decision state, so the host does not dim it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported symptom.</b> A Connection Check row is coloured by the
    /// parser, but the colours looked washed out.
    /// </para>
    /// <para>
    /// <b>Why.</b> The row state is derived by comparing "what is written" with
    /// "what will be written" - a question only a row that WRITES something can
    /// answer. A destination has neither, so the state came out as
    /// <see cref="UiState.Empty"/>, which is a decision the row never made.
    /// </para>
    /// <para>
    /// A navigation row is not a decision, so it must report
    /// <see cref="UiState.None"/> - the same "not a stateful row" value the
    /// declaration documents.
    /// </para>
    /// </remarks>
    [Fact]
    public void ANavigationRow_HasNoDecisionState()
    {
        UiSelectionView view = new(new UiSelectionModel(new[]
        {
            new UiSelectionRow { Key = "0", Label = "DRIVER   assign" },
        }))
        {
            Title = "trace",
            RichRow = _ => new UiText { Text = "DRIVER assign", Tone = VerilogColorType.Keyword },
            Activate = (_, _) => System.Array.Empty<HostAction>(),
        };

        UiNode tree = view.Build();
        List<UiNode> nodes = Flatten(tree);

        // The row itself must not be marked Empty / Rejected / Kept: every one of
        // those is a decision state, and the glyph / CSS keyed off it would then
        // describe a decision the row never made. `None` maps to no CSS class at
        // all, which is exactly the "not a stateful row" the enum documents.
        UiNode row = nodes.First(n => n.Id == "select:0");
        Assert.NotEqual(UiState.Empty, row.State);
        Assert.NotEqual(UiState.Rejected, row.State);
        Assert.NotEqual(UiState.Kept, row.State);

        // ... and the coloured run must survive with its tone intact.
        UiText run = nodes.OfType<UiText>().First(t => t.Text.Contains("DRIVER"));
        Assert.Equal(VerilogColorType.Keyword, run.Tone);
    }

    /// <summary>
    /// A form with no rows explains itself and still offers a close button, so a
    /// host never has to special-case an empty form.
    /// </summary>
    [Fact]
    public void WithoutRows_TheFormExplainsItself()
    {
        UiSelectionView view = new(new UiSelectionModel(null))
        {
            Title = "empty",
            EmptyMessage = "nothing here",
        };

        Assert.Equal(0, view.RowCount);
        Assert.Contains("nothing here", Texts(view.Build()));

        UiActionResult result = view.Handle(new UiEvent { Kind = "click", NodeId = "cancel" });
        Assert.Contains(result.HostActions, a => a.Kind == "closePanel");
    }
}
