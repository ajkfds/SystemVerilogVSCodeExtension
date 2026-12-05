using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using SystemVerilogCore.Ui;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The generic row form: <see cref="UiSelectionFormController"/>.
///
/// <para>
/// <b>Why this exists.</b> The auto-connect form used to be the only
/// <see cref="IUiController"/> implementation, and the whole interaction model
/// (accept / reject / keep, the arrow keys, the selection, the state glyphs) lived
/// inside it. That made the model unusable for any other tool: a second snippet
/// with a per-row form would have copied it, and the two would drift. The model
/// now lives here and takes a plain description
/// (<see cref="UiSelectionForm"/>), so <b>any</b> C# can drive the same form.
/// </para>
///
/// <para>
/// These tests use a form with no parse tree at all: that is the point. If a
/// test needed the parser, the model would still be tied to auto-connect.
/// </para>
/// </summary>
public class UiSelectionFormControllerTests
{
    /// <summary>A form with two rows and a trivial apply callback.</summary>
    private static UiSelectionForm CreateForm(
        List<KeyValuePair<string, IReadOnlyDictionary<string, string?>>>? applied = null)
        => new()
        {
            Title = "test form",
            Subtitle = "pick something",
            Rows = new[]
            {
                new UiSelectionRow
                {
                    Key = "a",
                    Label = "a",
                    Direction = "input",
                    CurrentValue = null,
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
            },
            Apply = (index, selections) =>
            {
                applied?.Add(new KeyValuePair<string, IReadOnlyDictionary<string, string?>>(
                    "at" + index, selections));
                return new UiSelectionApplyResult { Start = 10, End = 20, NewText = "applied" };
            },
        };

    private static IEnumerable<UiNode> Flatten(UiNode node)
    {
        yield return node;
        if (node is not UiStack stack) yield break;
        foreach (UiNode child in stack.Children)
        {
            foreach (UiNode descendant in Flatten(child)) yield return descendant;
        }
    }

    private static List<string> Texts(UiNode tree)
        => Flatten(tree).OfType<UiText>().Select(t => t.Text).ToList();

    /// <summary>
    /// The form lists every row with the state the webview used to compute in
    /// <c>stateOf()</c>, and starts on the first one.
    /// </summary>
    [Fact]
    public void Build_ListsEveryRowAndStartsOnTheFirst()
    {
        UiSelectionFormController controller = new(CreateForm());
        UiNode tree = controller.Build();

        Assert.Equal(2, controller.RowCount);
        Assert.Equal(0, controller.SelectedIndex);

        List<string> texts = Texts(tree);
        // Nothing is written yet for "a", so the row shows the candidate arrow.
        Assert.Contains(".a() \u2192 sig_a +1", texts);
        // "b" already has a value, so the arrow points at the better candidate.
        Assert.Contains(".b(old_b) \u2192 new_b", texts);
    }

    /// <summary>
    /// Down / Up move the selection and clamp at both ends, exactly like the
    /// desktop window's moveDownWard / moveUpWard.
    /// </summary>
    [Fact]
    public void ArrowKeys_MoveTheSelectionAndClamp()
    {
        UiSelectionFormController controller = new(CreateForm());

        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowDown" });
        Assert.Equal(1, controller.SelectedIndex);

        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowDown" });
        Assert.Equal(1, controller.SelectedIndex);   // clamped at the last row

        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowUp" });
        Assert.Equal(0, controller.SelectedIndex);
    }

    /// <summary>
    /// Left / Space accept the best candidate and advance, which is the behaviour
    /// every host must show. It comes from the model, so a second form gets it
    /// without re-deriving it.
    /// </summary>
    [Fact]
    public void Accept_TakesTheFirstCandidateAndAdvances()
    {
        UiSelectionFormController controller = new(CreateForm());

        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowLeft" });

        Assert.Equal("sig_a", controller.GetResult("a"));
        Assert.Equal(1, controller.SelectedIndex);
    }

    /// <summary>Right leaves the row out and advances.</summary>
    [Fact]
    public void Reject_ClearsTheValueAndAdvances()
    {
        UiSelectionFormController controller = new(CreateForm());

        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowRight" });

        Assert.Null(controller.GetResult("a"));
        Assert.Equal(1, controller.SelectedIndex);
    }

    /// <summary>
    /// The row state is derived from the written value and the chosen one: the
    /// rule the webview used to hold in <c>stateOf()</c>.
    /// </summary>
    [Theory]
    [InlineData(null, null, UiState.Empty)]
    [InlineData(null, "x", UiState.Accepted)]
    [InlineData("x", "x", UiState.Kept)]
    [InlineData("x", "y", UiState.Accepted)]
    [InlineData("x", null, UiState.Rejected)]
    public void StateOf_MatchesTheDesktopRule(string? current, string? result, UiState expected)
        => Assert.Equal(expected, UiSelectionFormController.StateOf(current, result));

    /// <summary>
    /// A row whose written value is an expression keeps it when accepted: the
    /// candidates are whole names, so replacing <c>AAA[2:1]</c> would drop the
    /// select. This is the rule the webview held in <c>keepsExisting()</c>.
    /// </summary>
    [Fact]
    public void Accept_KeepsAnExpressionValue()
    {
        UiSelectionForm form = new()
        {
            Title = "keep",
            Rows = new[]
            {
                new UiSelectionRow
                {
                    Key = "d",
                    Label = "d",
                    CurrentValue = "AAA[2:1]",
                    Candidates = new[] { "AAA" },
                    KeepsExistingValue = true,
                },
            },
            Apply = (_, _) => new UiSelectionApplyResult { Start = 0, End = 1, NewText = "x" },
        };

        UiSelectionFormController controller = new(form);
        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowLeft" });

        Assert.Equal("AAA[2:1]", controller.GetResult("d"));
    }

    /// <summary>
    /// Enter applies the form: the host receives one text edit covering the
    /// target, the panel closes, and the callback saw the chosen values under the
    /// row KEYS (not indices - the caller maps them back to its own model).
    /// </summary>
    [Fact]
    public void Apply_EmitsOneTextEditAndPassesTheSelectionsByKey()
    {
        List<KeyValuePair<string, IReadOnlyDictionary<string, string?>>> applied = new();
        UiSelectionFormController controller = new(CreateForm(applied), resolveIndex: () => 42);

        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowLeft" });   // accept "a"
        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowLeft" });   // accept "b"

        UiActionResult result = controller.Handle(new UiEvent { Kind = "key", Key = "Enter" });

        Assert.Null(result.Tree);                       // the panel is going away
        Assert.Contains(result.HostActions, a => a.Kind == "closePanel");

        HostAction edit = Assert.Single(result.HostActions.Where(a => a.Kind == "applyTextEdits"));
        HostTextEdit textEdit = Assert.Single(edit.Edits!);
        Assert.Equal(10, textEdit.Start);
        Assert.Equal(20, textEdit.End);
        Assert.Equal("applied", textEdit.NewText);

        // the callback got the re-resolved index and the values by row key
        KeyValuePair<string, IReadOnlyDictionary<string, string?>> call = Assert.Single(applied);
        Assert.Equal("at42", call.Key);
        Assert.Equal("sig_a", call.Value["a"]);
        Assert.Equal("new_b", call.Value["b"]);
    }

    /// <summary>
    /// A target that moved away must be REPORTED, not silently applied to a
    /// different construct. The document can be edited while the panel is open.
    /// </summary>
    [Fact]
    public void Apply_WithAStaleTarget_ReportsAndKeepsThePanel()
    {
        UiSelectionForm form = CreateForm();
        UiSelectionFormController controller = new(form, resolveIndex: () => -1);

        UiActionResult result = controller.Handle(new UiEvent { Kind = "key", Key = "Enter" });

        Assert.NotNull(result.Tree);                    // the panel stays open
        Assert.DoesNotContain(result.HostActions, a => a.Kind == "applyTextEdits");
        Assert.Contains(form.StaleMessage, Texts(result.Tree!));
    }

    /// <summary>Escape closes without touching the document.</summary>
    [Fact]
    public void Escape_ClosesWithoutEditing()
    {
        UiSelectionFormController controller = new(CreateForm());

        UiActionResult result = controller.Handle(new UiEvent { Kind = "key", Key = "Escape" });

        Assert.Contains(result.HostActions, a => a.Kind == "closePanel");
        Assert.DoesNotContain(result.HostActions, a => a.Kind == "applyTextEdits");
    }

    /// <summary>
    /// Clicking a row selects it; its buttons decide that row (the mouse
    /// equivalent every webview offers).
    /// </summary>
    [Fact]
    public void Click_SelectsARowAndItsButtonsDecideIt()
    {
        UiSelectionFormController controller = new(CreateForm());

        controller.Handle(new UiEvent { Kind = "click", NodeId = "select:1" });
        Assert.Equal(1, controller.SelectedIndex);

        controller.Handle(new UiEvent { Kind = "click", NodeId = "accept:1" });
        Assert.Equal("new_b", controller.GetResult("b"));

        controller.Handle(new UiEvent { Kind = "click", NodeId = "reject:1" });
        Assert.Null(controller.GetResult("b"));
    }

    /// <summary>
    /// A form with no rows still renders, explains itself and can be closed.
    /// </summary>
    [Fact]
    public void WithoutRows_TheFormExplainsItself()
    {
        UiSelectionFormController controller = new(new UiSelectionForm
        {
            Title = "empty",
            EmptyMessage = "nothing here",
        });

        Assert.Equal(0, controller.RowCount);
        Assert.Contains("nothing here", Texts(controller.Build()));

        UiActionResult result = controller.Handle(new UiEvent { Kind = "click", NodeId = "cancel" });
        Assert.Contains(result.HostActions, a => a.Kind == "closePanel");
    }

    /// <summary>
    /// An event no node owns, or an apply callback that throws, must not take the
    /// server down: a server-described form runs inside the language server.
    /// </summary>
    [Fact]
    public void UnknownEventsAndThrowingApply_AreContained()
    {
        UiSelectionForm form = new()
        {
            Title = "boom",
            Rows = new[]
            {
                new UiSelectionRow { Key = "a", Label = "a", Candidates = new[] { "x" } },
            },
            Apply = (_, _) => throw new InvalidOperationException("boom"),
        };
        UiSelectionFormController controller = new(form);

        Assert.NotNull(controller.Handle(new UiEvent { Kind = "wat" }).Tree);
        Assert.NotNull(controller.Handle(new UiEvent { Kind = "click", NodeId = "nope" }).Tree);
        Assert.NotNull(controller.Handle(new UiEvent { Kind = "key", Key = "F7" }).Tree);

        // the throwing apply is reported instead of propagating
        UiActionResult applied = controller.Handle(new UiEvent { Kind = "key", Key = "Enter" });
        Assert.NotNull(applied.Tree);
        Assert.DoesNotContain(applied.HostActions, a => a.Kind == "applyTextEdits");
    }

    /// <summary>
    /// The tree is JSON round-trippable, because the client receives it as JSON:
    /// the polymorphic discriminator and the enum names must survive.
    /// </summary>
    [Fact]
    public void Build_SerialisesToTheDocumentedWireShape()
    {
        UiSelectionFormController controller = new(CreateForm());

        string json = JsonSerializer.Serialize(controller.Build());
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        Assert.Equal("stack", root.GetProperty("type").GetString());
        Assert.Contains("\"style\":\"selected\"", json);
        Assert.Contains("\"state\":\"empty\"", json);
        Assert.Contains("\"style\":\"primary\"", json);
    }

    /// <summary>
    /// A NAVIGATION list (Connection Check) uses the same form: clicking a row or
    /// pressing Enter performs the row's host operations instead of deciding it.
    ///
    /// <para>
    /// This is the whole point of the two hooks: the interaction model stays one
    /// implementation, so a list you jump from behaves exactly like a form you
    /// apply (same keys, same selection, same wire shape) without a second
    /// controller.
    /// </para>
    /// </summary>
    [Fact]
    public void NavigationList_ClickOrEnterPerformsTheRowAction()
    {
        List<int> activated = new();
        UiSelectionForm form = new()
        {
            Title = "trace",
            Rows = new[]
            {
                new UiSelectionRow { Key = "0", Label = "DRIVER   assign" },
                new UiSelectionRow { Key = "1", Label = "RECEIVER used" },
            },
            RenderRow = (row, _) => "rendered:" + row.Key,
            Activate = (index, key) =>
            {
                activated.Add(index);
                return new[]
                {
                    new HostAction { Kind = "reveal", Uri = "file:///a.sv", Line = index },
                };
            },
        };
        UiSelectionFormController controller = new(form);

        // The row renders through RenderRow, not as ".port(value) -> candidate".
        List<string> texts = Texts(controller.Build());
        Assert.Contains("rendered:0", texts);
        Assert.DoesNotContain(texts, t => t.Contains("->"));

        // Enter activates the selected row (there is nothing to apply).
        UiActionResult entered = controller.Handle(new UiEvent { Kind = "key", Key = "Enter" });
        Assert.Equal(new[] { 0 }, activated);
        Assert.Contains(entered.HostActions, a => a.Kind == "reveal");
        Assert.DoesNotContain(entered.HostActions, a => a.Kind == "closePanel");

        // Clicking a row activates THAT row, and the list stays open.
        UiActionResult clicked = controller.Handle(new UiEvent { Kind = "click", NodeId = "select:1" });
        Assert.Equal(new[] { 0, 1 }, activated);
        Assert.Equal(1, controller.SelectedIndex);
        Assert.Contains(clicked.HostActions, a => a.Kind == "reveal");

        // A navigation list offers no accept / reject decision per row.
        Assert.DoesNotContain(Flatten(controller.Build()), n => n.Id == "accept:0");
        Assert.DoesNotContain(Flatten(controller.Build()), n => n.Id == "reject:0");
    }

    /// <summary>
    /// A form that is NOT a navigation list keeps the old behaviour: a row click
    /// only selects, and Enter applies.
    /// </summary>
    [Fact]
    public void DecisionForm_StillSelectsOnClickAndAppliesOnEnter()
    {
        List<KeyValuePair<string, IReadOnlyDictionary<string, string?>>> applied = new();
        UiSelectionFormController controller = new(CreateForm(applied), resolveIndex: () => 0);

        controller.Handle(new UiEvent { Kind = "click", NodeId = "select:1" });
        Assert.Equal(1, controller.SelectedIndex);
        Assert.Empty(applied);

        UiActionResult result = controller.Handle(new UiEvent { Kind = "key", Key = "Enter" });
        Assert.Contains(result.HostActions, a => a.Kind == "applyTextEdits");
    }

    /// <summary>
    /// Group annotations become comment rows and are NOT selectable, so Up / Down
    /// always lands on a value (the desktop window's behaviour).
    /// </summary>
    [Fact]
    public void GroupAnnotations_RenderAsCommentRows()
    {
        UiSelectionFormController controller = new(new UiSelectionForm
        {
            Title = "grouped",
            Rows = new[]
            {
                new UiSelectionRow { Key = "a", Label = "a", Group = "clocks", Candidates = new[] { "x" } },
                new UiSelectionRow { Key = "b", Label = "b", Group = "clocks", Candidates = new[] { "y" } },
            },
        });

        List<string> texts = Texts(controller.Build());
        Assert.Contains("// clocks", texts);
        // only ONE comment row for the group, not one per row
        Assert.Equal(1, texts.Count(t => t == "// clocks"));
    }
}
