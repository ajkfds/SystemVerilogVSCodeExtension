using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using SystemVerilogCore.Ui;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// <see cref="UiForm"/> is the mutable, event-carrying layer a C# author builds;
/// <see cref="UiNode"/> stays the immutable wire tree the client renders.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the split matters.</b> The node types are <c>init</c>-only on purpose -
/// a tree that changes under the serialiser is a bug - so holding form state in
/// them means writing the same shape once per state. The items are ordinary
/// mutable objects with handlers, and <see cref="UiForm.Build"/> is the single
/// place that projects them onto the wire.
/// </para>
/// <para>
/// <b>What these tests protect.</b> The framework must not become a second
/// vocabulary (only the four node types may be emitted), the generated ids must
/// be stable across renders, and an event must reach the handler without any id
/// string being parsed.
/// </para>
/// </remarks>
public class UiFormTests
{
    /// <summary>Every node in the tree, depth first.</summary>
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
    // Building
    // ------------------------------------------------------------------

    /// <summary>
    /// <c>Contents</c> is the UI: adding an item adds a node, in order.
    /// </summary>
    [Fact]
    public void Contents_AreRenderedInOrder()
    {
        UiForm form = new() { Title = "T" };
        form.Contents.Add(new UiLabel { Text = "first" });
        form.Contents.Add(new UiSeparator());
        form.Contents.Add(new UiLabel { Text = "second" });

        UiStack root = Assert.IsType<UiStack>(form.Build());

        // title, first, hr, second
        Assert.Equal(4, root.Children.Count);
        Assert.Equal("T", Assert.IsType<UiText>(root.Children[0]).Text);
        Assert.Equal("first", Assert.IsType<UiText>(root.Children[1]).Text);
        Assert.IsType<UiDivider>(root.Children[2]);
        Assert.Equal("second", Assert.IsType<UiText>(root.Children[3]).Text);
    }

    /// <summary>
    /// A panel renders its children through the same rules, so nesting is just
    /// panels inside panels.
    /// </summary>
    [Fact]
    public void Panels_Nest()
    {
        UiForm form = new();
        UiPanel outer = form.Add(new UiPanel { Horizontal = true, Gap = 8 });
        UiPanel inner = new() { Gap = 2 };
        inner.Items.Add(new UiLabel { Text = "deep" });
        outer.Items.Add(inner);

        UiStack root = Assert.IsType<UiStack>(form.Build());
        UiStack outerNode = Assert.IsType<UiStack>(root.Children[0]);
        Assert.True(outerNode.Horizontal);
        Assert.Equal(8, outerNode.Gap);

        UiStack innerNode = Assert.IsType<UiStack>(outerNode.Children[0]);
        Assert.Equal("deep", Assert.IsType<UiText>(innerNode.Children[0]).Text);
    }

    /// <summary>
    /// <c>Visible = false</c> removes the item from the tree without removing it
    /// from the model, which is what makes a conditional row cheap.
    /// </summary>
    [Fact]
    public void AnInvisibleItem_IsNotRendered()
    {
        UiForm form = new();
        form.Add(new UiLabel { Text = "shown" });
        form.Add(new UiLabel { Text = "hidden", Visible = false });

        Assert.Equal(new[] { "shown" }, Texts(form.Build()));
    }

    /// <summary>
    /// The framework must not invent a widget: everything it emits is one of the
    /// node types the wire vocabulary defines, so no host has to guess.
    /// </summary>
    /// <remarks>
    /// The list is closed on purpose. Adding a type here is a change on BOTH
    /// sides of the wire (see <c>uiRenderer.js</c>), so this test is the gate that
    /// stops one being slipped in as "just another item".
    /// </remarks>
    [Fact]
    public void OnlyTheExistingNodeTypesAreEmitted()
    {
        UiForm form = new() { Title = "t", Subtitle = "s" };
        UiPanel panel = form.Add(new UiPanel());
        panel.Items.Add(new UiLabel { Text = "x" });
        panel.Items.Add(new UiButtonItem { Label = "b" });
        panel.Items.Add(new UiSeparator());
        panel.Items.Add(new UiInputItem { Label = "i" });

        HashSet<Type> allowed = new()
        {
            typeof(UiStack), typeof(UiText), typeof(UiButton), typeof(UiDivider),
            typeof(UiInput),
        };

        Assert.All(Flatten(form.Build()), node => Assert.Contains(node.GetType(), allowed));
    }

    // ------------------------------------------------------------------
    // Text fields
    // ------------------------------------------------------------------

    /// <summary>
    /// A field renders its label, value, read-only / multi-line / enabled state,
    /// so the host has everything it needs to draw the box.
    /// </summary>
    [Fact]
    public void AnInput_RendersItsLabelValueAndState()
    {
        UiForm form = new();
        form.Add(new UiInputItem
        {
            Id = "cmd",
            Label = "Command line",
            Value = "xrun -f f.f",
            MultiLine = true,
            IsReadOnly = true,
            Enabled = false,
            Placeholder = "type here",
        });

        UiInput input = Assert.Single(Flatten(form.Build()).OfType<UiInput>());
        Assert.Equal("cmd", input.Id);
        Assert.Equal("Command line", input.Label);
        Assert.Equal("xrun -f f.f", input.Value);
        Assert.True(input.MultiLine);
        Assert.True(input.IsReadOnly);
        Assert.False(input.Enabled);
        Assert.Equal("type here", input.Placeholder);
    }

    /// <summary>
    /// Typing reaches the item's <see cref="UiInputItem.Changed"/> handler, and
    /// the item's value is already the new text by the time it runs.
    /// </summary>
    /// <remarks>
    /// The whole point of the input feature: the server owns the value, the host
    /// only reports what was typed. A handler that had to read
    /// <c>uiEvent.Value</c> itself would make every form re-implement "apply the
    /// event", which is what this layer exists to avoid.
    /// </remarks>
    [Fact]
    public void Typing_UpdatesTheValueAndNotifiesTheHandler()
    {
        UiForm form = new();
        UiInputItem field = form.Add(new UiInputItem { Id = "f", Value = "before" });

        string? seen = null;
        field.Changed = _ => seen = field.Value;

        form.Handle(new UiEvent { NodeId = "f", Kind = "input", Value = "after" });

        Assert.Equal("after", field.Value);
        Assert.Equal("after", seen);
    }

    /// <summary>
    /// An input event does NOT run the item's click handler: typing is not
    /// "activating the row".
    /// </summary>
    /// <remarks>
    /// The two handlers are separate so a form can re-validate on every keystroke
    /// without every row having to inspect <see cref="UiEvent.Kind"/> to know what
    /// happened.
    /// </remarks>
    [Fact]
    public void Typing_DoesNotRunTheClickHandler()
    {
        UiForm form = new();
        UiInputItem field = form.Add(new UiInputItem { Id = "f" });

        bool clicked = false;
        bool changed = false;
        field.Clicked = _ => clicked = true;
        field.Changed = _ => changed = true;

        form.Handle(new UiEvent { NodeId = "f", Kind = "input", Value = "x" });

        Assert.True(changed);
        Assert.False(clicked);
    }

    /// <summary>
    /// A read-only field refuses an edit, so a client cannot change a value the
    /// server declared immutable.
    /// </summary>
    /// <remarks>
    /// The host should not send the event at all (the box is read-only), but the
    /// server must not depend on that: the value it shows is the value it
    /// resolved, and a hostile or buggy client must not be able to replace it.
    /// </remarks>
    [Fact]
    public void AReadOnlyField_IgnoresAnEdit()
    {
        UiForm form = new();
        UiInputItem field = form.Add(new UiInputItem
        {
            Id = "f",
            Value = "resolved",
            IsReadOnly = true,
        });

        bool changed = false;
        field.Changed = _ => changed = true;

        form.Handle(new UiEvent { NodeId = "f", Kind = "input", Value = "tampered" });

        Assert.Equal("resolved", field.Value);
        Assert.False(changed);
    }

    /// <summary>
    /// An <c>input</c> event aimed at something that is not a field still reaches
    /// its click handler, which is the payload path older rows use.
    /// </summary>
    /// <remarks>
    /// The Messages pane's scope switch sends <c>kind: "input"</c> with a
    /// <c>value</c> and expects the row's handler. Routing every input to a field
    /// would silently break it.
    /// </remarks>
    [Fact]
    public void AnInputEvent_OnANonField_StillReachesTheClickHandler()
    {
        UiForm form = new();
        UiLabel row = form.Add(new UiLabel { Id = "scope" });

        string? payload = null;
        row.Clicked = e => payload = e.Value;

        form.Handle(new UiEvent { NodeId = "scope", Kind = "input", Value = "workspace" });

        Assert.Equal("workspace", payload);
    }

    /// <summary>
    /// The field's wire shape is what the renderer expects.
    /// </summary>
    [Fact]
    public void AnInput_SerialisesToTheDocumentedShape()
    {
        UiForm form = new();
        form.Add(new UiInputItem
        {
            Id = "cmd",
            Label = "Command",
            Value = "run",
            MultiLine = true,
        });

        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(form.Build()));
        JsonElement node = doc.RootElement.GetProperty("children")[0];

        Assert.Equal("input", node.GetProperty("type").GetString());
        Assert.Equal("cmd", node.GetProperty("id").GetString());
        Assert.Equal("Command", node.GetProperty("label").GetString());
        Assert.Equal("run", node.GetProperty("value").GetString());
        Assert.True(node.GetProperty("multiLine").GetBoolean());
    }

    /// <summary>
    /// The emitted tree must still be the documented wire shape - the whole point
    /// of keeping <see cref="UiNode"/> immutable and unchanged.
    /// </summary>
    [Fact]
    public void TheTree_SerialisesToTheDocumentedShape()
    {
        UiForm form = new() { Title = "T" };
        form.Add(new UiLabel { Id = "lbl", Text = "hello", Kind = UiTextKind.Muted });
        form.Add(new UiButtonItem { Id = "btn", Label = "Go" });

        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(form.Build()));
        JsonElement root = doc.RootElement;

        Assert.Equal("stack", root.GetProperty("type").GetString());
        Assert.Equal("root", root.GetProperty("id").GetString());

        JsonElement label = root.GetProperty("children")[1];
        Assert.Equal("text", label.GetProperty("type").GetString());
        Assert.Equal("lbl", label.GetProperty("id").GetString());
        Assert.Equal("hello", label.GetProperty("text").GetString());
        Assert.Equal("muted", label.GetProperty("kind").GetString());

        JsonElement button = root.GetProperty("children")[2];
        Assert.Equal("button", button.GetProperty("type").GetString());
        // A button's caption is `label`, its identity is `id` - the two must not
        // be confused, which is what the first version of this test did.
        Assert.Equal("btn", button.GetProperty("id").GetString());
        Assert.Equal("Go", button.GetProperty("label").GetString());
    }

    // ------------------------------------------------------------------
    // Ids
    // ------------------------------------------------------------------

    /// <summary>
    /// A generated id must stay with its item across renders: a click that was in
    /// flight when the form re-rendered would otherwise address a different row.
    /// </summary>
    [Fact]
    public void GeneratedIds_AreStableAcrossRenders()
    {
        UiForm form = new();
        UiLabel first = form.Add(new UiLabel { Text = "a" });
        form.Add(new UiLabel { Text = "b" });

        string idBefore = Assert.IsType<UiText>(Flatten(form.Build()).OfType<UiText>().First()).Id!;

        // Insert a sibling in front: a position-based id would have shifted.
        form.Contents.Insert(0, new UiLabel { Text = "inserted" });
        form.Build();

        Assert.Equal(idBefore, Flatten(form.Build()).OfType<UiText>()
            .Single(t => t.Text == "a").Id);
    }

    /// <summary>
    /// Two forms never mint the same id, so an event for a superseded panel cannot
    /// hit an item of the new one.
    /// </summary>
    [Fact]
    public void GeneratedIds_AreUniqueAcrossForms()
    {
        UiForm a = new();
        a.Add(new UiLabel { Text = "x" });
        UiForm b = new();
        b.Add(new UiLabel { Text = "y" });

        string idA = Flatten(a.Build()).OfType<UiText>().Last().Id!;
        string idB = Flatten(b.Build()).OfType<UiText>().Last().Id!;

        Assert.NotEqual(idA, idB);
    }

    /// <summary>
    /// An author-supplied id wins, so a test (or a client) can address an item by
    /// name.
    /// </summary>
    [Fact]
    public void AnExplicitId_IsKept()
    {
        UiForm form = new();
        form.Add(new UiLabel { Id = "counts", Text = "3 errors" });

        UiText text = Flatten(form.Build()).OfType<UiText>().Single(t => t.Text == "3 errors");
        Assert.Equal("counts", text.Id);
    }

    // ------------------------------------------------------------------
    // Events
    // ------------------------------------------------------------------

    /// <summary>
    /// A click reaches the handler with no id parsing: the handler was registered
    /// on the item, and the framework looked the item up by the id it rendered.
    /// </summary>
    [Fact]
    public void AClick_ReachesTheHandlerWithNoIdParsing()
    {
        List<string> clicked = new();
        UiForm form = new();
        UiButtonItem a = form.Add(new UiButtonItem { Id = "a", Label = "A" });
        a.Clicked = _ => clicked.Add("a");
        UiButtonItem b = form.Add(new UiButtonItem { Id = "b", Label = "B" });
        b.Clicked = _ => clicked.Add("b");

        form.Build();
        form.Handle(new UiEvent { Kind = "click", NodeId = "b" });

        Assert.Equal(new[] { "b" }, clicked);
    }

    /// <summary>
    /// The handler receives the event, so it can use the payload the client sent
    /// instead of re-deriving it from the id.
    /// </summary>
    [Fact]
    public void TheHandler_ReceivesTheEvent()
    {
        string? seen = null;
        UiForm form = new();
        UiButtonItem button = form.Add(new UiButtonItem { Id = "scope", Label = "Scope" });
        button.Clicked = e => seen = e.Value;

        form.Build();
        form.Handle(new UiEvent { Kind = "click", NodeId = "scope", Value = "workspace" });

        Assert.Equal("workspace", seen);
    }

    /// <summary>
    /// An item with no handler is inert: the click is swallowed, not turned into
    /// an exception.
    /// </summary>
    [Fact]
    public void AnItemWithoutAHandler_IsInert()
    {
        UiForm form = new();
        form.Add(new UiLabel { Id = "plain", Text = "no handler" });

        form.Build();
        UiActionResult result = form.Handle(new UiEvent { Kind = "click", NodeId = "plain" });

        Assert.NotNull(result.Tree);
    }

    /// <summary>
    /// A handler that throws must not escape: a server-described form cannot be
    /// allowed to take the language server down.
    /// </summary>
    [Fact]
    public void AThrowingHandler_IsContained()
    {
        UiForm form = new();
        UiButtonItem button = form.Add(new UiButtonItem { Id = "boom", Label = "Boom" });
        button.Clicked = _ => throw new InvalidOperationException("boom");

        form.Build();
        UiActionResult result = form.Handle(new UiEvent { Kind = "click", NodeId = "boom" });

        Assert.NotNull(result.Tree);
    }

    // ------------------------------------------------------------------
    // Focus and keys
    // ------------------------------------------------------------------

    /// <summary>
    /// Focus moves through the focusable items in the order they are drawn, and
    /// clamps at both ends (wrapping would make "hold ArrowDown" overshoot).
    /// </summary>
    [Fact]
    public void Focus_MovesInDrawOrderAndClamps()
    {
        UiForm form = new();
        UiLabel a = form.Add(new UiLabel { Text = "a", Focusable = true });
        form.Add(new UiLabel { Text = "not focusable" });
        UiLabel b = form.Add(new UiLabel { Text = "b", Focusable = true });

        Assert.Equal(new UiItem[] { a, b }, form.Focusables());

        form.MoveFocus(1);
        Assert.Same(a, form.Focused);

        form.MoveFocus(1);
        Assert.Same(b, form.Focused);

        form.MoveFocus(1);      // clamps
        Assert.Same(b, form.Focused);

        form.MoveFocus(-5);     // clamps
        Assert.Same(a, form.Focused);
    }

    /// <summary>
    /// A key goes to the focused item; a handler that consumes it stops the bubble
    /// so the form-level handler does not also act on the same key.
    /// </summary>
    [Fact]
    public void AKey_GoesToTheFocusedItemAndBubbles()
    {
        List<string> calls = new();
        UiForm form = new();

        UiLabel row = form.Add(new UiLabel { Text = "row", Focusable = true });
        row.KeyPressed = e =>
        {
            calls.Add("row:" + e.Key);
            if (e.Key == "Enter") e.Handled = true;
        };
        form.KeyDown = e => calls.Add("form:" + e.Key);

        form.Build();
        form.Focused = row;

        form.Handle(new UiEvent { Kind = "key", Key = "ArrowDown" });
        form.Handle(new UiEvent { Kind = "key", Key = "Enter" });

        // ArrowDown was not consumed, so it reached the form; Enter was consumed.
        Assert.Equal(
            new[] { "row:ArrowDown", "form:ArrowDown", "row:Enter" },
            calls);
    }

    /// <summary>
    /// With no focus, the form's own handler still sees the key - otherwise a form
    /// whose rows are not focusable could not respond to anything.
    /// </summary>
    [Fact]
    public void WithNoFocus_TheFormStillSeesTheKey()
    {
        string? seen = null;
        UiForm form = new();
        form.KeyDown = e => seen = e.Key;

        form.Handle(new UiEvent { Kind = "key", Key = "Escape" });

        Assert.Equal("Escape", seen);
    }

    /// <summary>
    /// A click focuses the item it hits (when it can hold the focus), so a
    /// keyboard follow-up acts on the row the user just used.
    /// </summary>
    [Fact]
    public void AClick_FocusesTheItem()
    {
        UiForm form = new();
        UiLabel row = form.Add(new UiLabel { Id = "row", Text = "r", Focusable = true });

        form.Build();
        form.Handle(new UiEvent { Kind = "click", NodeId = "row" });

        Assert.Same(row, form.Focused);
    }

    // ------------------------------------------------------------------
    // Close
    // ------------------------------------------------------------------

    /// <summary>
    /// The client's <c>close</c> and a handler calling <see cref="UiForm.Close"/>
    /// both produce the close host action, so the panel cannot be left orphaned.
    /// </summary>
    [Fact]
    public void Closing_ReportsTheCloseAction()
    {
        UiForm form = new();
        form.Add(new UiLabel { Text = "x" });

        UiActionResult result = form.Handle(new UiEvent { Kind = "close" });

        Assert.True(form.IsClosed);
        Assert.Contains(result.HostActions, action => action.Kind == "closePanel");
    }

    /// <summary>
    /// A handler that closes the form must close the panel too: the user pressed
    /// the button, not the window's X.
    /// </summary>
    [Fact]
    public void AHandlerThatCloses_AlsoReportsTheCloseAction()
    {
        UiForm form = new();
        UiButtonItem done = form.Add(new UiButtonItem { Id = "done", Label = "Done" });
        done.Clicked = _ => form.Close();

        form.Build();
        UiActionResult result = form.Handle(new UiEvent { Kind = "click", NodeId = "done" });

        Assert.Contains(result.HostActions, action => action.Kind == "closePanel");
    }
}
