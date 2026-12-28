// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Visual.RelativeSizeAdjustment and RelativeOffsetAdjustment: a part of the parent's size is added to a visual's own size and offset. Uno has neither, so a
// visual with only a relative size (the usual way to fill an element, SetElementChildVisual with a size of 1,1) had none and was not painted. The sum is a
// formula of Uno's on the visual, which follows the parent's size; the application reads back what it set itself.
// Uno ends a visual's animations when it leaves its parent, so the formula is made at every insertion. An animation that the application starts on Size or
// Offset itself takes the place of the formula: the relative part is missing while it runs.
using System.Numerics;
using System.Runtime.CompilerServices;
using Muc = Microsoft.UI.Composition;

namespace XamlShim.Abi;

static class RelativeVisuals
{
    internal sealed class Rule
    {
        public Vector2 Size, RelativeSize;
        public Vector3 Offset, RelativeOffset;
        /* the visual of the element that has this one as its child: Uno puts a container without a size between the two */
        public WeakReference<Muc.Visual>? Element;
    }

    static readonly ConditionalWeakTable<Muc.Visual, Rule> rules = new();

    internal static Rule? Of(Muc.Visual visual) => rules.TryGetValue(visual, out var rule) ? rule : null;
    internal static Rule For(Muc.Visual visual) => rules.GetValue(visual, v => new Rule { Size = v.Size, Offset = v.Offset });

    /* a visual got another parent; element: the element's visual when it became the child of an element */
    internal static void Placed(Muc.Visual? visual, Muc.Visual? element = null)
    {
        if (visual == null || Of(visual) is not { } rule) return;      /* put_Relative... finds the element itself */
        rule.Element = element == null ? null : new(element);
        /* only what is relative: the other one is the application's alone, with an animation of its own perhaps */
        if (rule.RelativeSize != default) ApplySize(visual, rule);
        if (rule.RelativeOffset != default) ApplyOffset(visual, rule);
    }

    static Muc.Visual? Frame(Muc.Visual visual, Rule rule)
    {
        if (rule.Element != null && rule.Element.TryGetTarget(out var element) && visual.Parent?.Parent == element) return element;
        /* a child of an element that got its relative size after it was put there */
        return visual.Parent is { Size: { X: 0, Y: 0 }, Parent: { } above } between && IsElementContainer(between) ? above : visual.Parent;
    }

    static bool IsElementContainer(Muc.Visual visual) => visual.GetType() == typeof(Muc.ContainerVisual) && visual.Comment == "childVisual";

    internal static void ApplySize(Muc.Visual visual, Rule rule)
    {
        visual.StopAnimation("Size");
        visual.Size = rule.Size;
        if (rule.RelativeSize == default || Frame(visual, rule) is not { } frame) return;
        var sum = visual.Compositor.CreateExpressionAnimation("Vector2(x + frame.Size.X * rx, y + frame.Size.Y * ry)");
        Give(sum, frame, rule.Size.X, rule.Size.Y, rule.RelativeSize.X, rule.RelativeSize.Y);
        visual.StartAnimation("Size", sum);
    }

    internal static void ApplyOffset(Muc.Visual visual, Rule rule)
    {
        visual.StopAnimation("Offset");
        visual.Offset = rule.Offset;
        if (rule.RelativeOffset == default || Frame(visual, rule) is not { } frame) return;
        var sum = visual.Compositor.CreateExpressionAnimation("Vector3(x + frame.Size.X * rx, y + frame.Size.Y * ry, z)");
        Give(sum, frame, rule.Offset.X, rule.Offset.Y, rule.RelativeOffset.X, rule.RelativeOffset.Y);
        sum.SetScalarParameter("z", rule.Offset.Z);
        visual.StartAnimation("Offset", sum);
    }

    static void Give(Muc.ExpressionAnimation sum, Muc.Visual frame, float x, float y, float rx, float ry)
    {
        sum.SetReferenceParameter("frame", frame);
        sum.SetScalarParameter("x", x);
        sum.SetScalarParameter("y", y);
        sum.SetScalarParameter("rx", rx);
        sum.SetScalarParameter("ry", ry);
    }
}

public unsafe partial class UI_Composition_Visual
{
    Muc.Visual Visual => (Muc.Visual)UnoObject!;

    int IUI_Composition_IVisual2_Abi.get_RelativeSizeAdjustment(Vector2* result) { *result = RelativeVisuals.Of(Visual)?.RelativeSize ?? default; return 0; }
    int IUI_Composition_IVisual2_Abi.put_RelativeSizeAdjustment(Vector2 value)
    {
        if (value == default && RelativeVisuals.Of(Visual) == null) return 0;
        var rule = RelativeVisuals.For(Visual);
        if (value == rule.RelativeSize) return 0;
        rule.RelativeSize = value;
        RelativeVisuals.ApplySize(Visual, rule);
        return 0;
    }

    int IUI_Composition_IVisual2_Abi.get_RelativeOffsetAdjustment(Vector3* result) { *result = RelativeVisuals.Of(Visual)?.RelativeOffset ?? default; return 0; }
    int IUI_Composition_IVisual2_Abi.put_RelativeOffsetAdjustment(Vector3 value)
    {
        if (value == default && RelativeVisuals.Of(Visual) == null) return 0;
        var rule = RelativeVisuals.For(Visual);
        if (value == rule.RelativeOffset) return 0;
        rule.RelativeOffset = value;
        RelativeVisuals.ApplyOffset(Visual, rule);
        return 0;
    }

    int IUI_Composition_IVisual_Abi.get_Size(Vector2* result)
    {
        *result = RelativeVisuals.Of(Visual) is { } rule && rule.RelativeSize != default ? rule.Size : Reflect.GetStruct<Vector2>(this, "Size");
        return 0;
    }

    int IUI_Composition_IVisual_Abi.put_Size(Vector2 value)
    {
        var rule = RelativeVisuals.Of(Visual);
        if (rule != null) rule.Size = value;
        if (rule == null || rule.RelativeSize == default) Reflect.SetStruct(this, "Size", value);
        else RelativeVisuals.ApplySize(Visual, rule);
        return 0;
    }

    int IUI_Composition_IVisual_Abi.get_Offset(Vector3* result)
    {
        *result = RelativeVisuals.Of(Visual) is { } rule && rule.RelativeOffset != default ? rule.Offset : Reflect.GetStruct<Vector3>(this, "Offset");
        return 0;
    }

    int IUI_Composition_IVisual_Abi.put_Offset(Vector3 value)
    {
        var rule = RelativeVisuals.Of(Visual);
        if (rule != null) rule.Offset = value;
        if (rule == null || rule.RelativeOffset == default) Reflect.SetStruct(this, "Offset", value);
        else RelativeVisuals.ApplyOffset(Visual, rule);
        return 0;
    }
}

/* The order of the children: the last one is on top. Uno's InsertAbove puts the new one below its sibling and InsertBelow one place further down, which is an
 * error for the first child (put right in later versions of Uno; the self-test tells when the version here has it, too). */
public unsafe partial class UI_Composition_VisualCollection
{
    Muc.VisualCollection Children => (Muc.VisualCollection)UnoObject!;

    static Muc.Visual Child(IntPtr visual) => Boxing.Unbox(visual) as Muc.Visual ?? throw new ArgumentException("no visual of this compositor");

    int Insert(IntPtr newChild, IntPtr sibling, bool above)
    {
        var (child, beside) = (Child(newChild), Child(sibling));
        Muc.Visual? before = above ? null : beside;             /* the one that the new child comes before */
        bool found = false;
        foreach (var c in Children)
        {
            if (found && above) { before = c; break; }
            found |= ReferenceEquals(c, beside);
        }
        if (!found) return unchecked((int)0x80070057);
        if (before == null) Children.InsertAtTop(child);
        else Children.InsertAbove(child, before);
        RelativeVisuals.Placed(child);
        return 0;
    }

    int IUI_Composition_IVisualCollection_Abi.InsertAbove(IntPtr newChild, IntPtr sibling) => Insert(newChild, sibling, above: true);
    int IUI_Composition_IVisualCollection_Abi.InsertBelow(IntPtr newChild, IntPtr sibling) => Insert(newChild, sibling, above: false);
    int IUI_Composition_IVisualCollection_Abi.InsertAtTop(IntPtr newChild)
    {
        Reflect.Call(this, "InsertAtTop", new object?[] { Boxing.Unbox(newChild) });
        RelativeVisuals.Placed(Boxing.Unbox(newChild) as Muc.Visual);
        return 0;
    }
    int IUI_Composition_IVisualCollection_Abi.InsertAtBottom(IntPtr newChild)
    {
        Reflect.Call(this, "InsertAtBottom", new object?[] { Boxing.Unbox(newChild) });
        RelativeVisuals.Placed(Boxing.Unbox(newChild) as Muc.Visual);
        return 0;
    }
}
