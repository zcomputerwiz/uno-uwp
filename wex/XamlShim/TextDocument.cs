// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// RichEditBox.TextDocument (Windows.UI.Text): Uno's Microsoft.UI.Text document, its ranges, selection and formats. The
// document is a runtime class; the others are known by their interfaces only, so their shims here carry no class name
// and name their interfaces themselves (the generated table goes by class name).
// MathML goes through ITextDocument4 (the Calculator's equation boxes), which Uno names GetMathML and SetMathML.
using UnoText = Microsoft.UI.Text;

namespace XamlShim.Abi;

public unsafe partial class UI_Text_RichEditTextDocument
{
    UnoText.RichEditTextDocument Document => (UnoText.RichEditTextDocument)UnoObject!;

    int IUI_Text_ITextDocument_Abi.GetText(uint options, IntPtr* value)
    {
        const uint allowFinalEop = 0x2, formatRtf = 0x2000;
        string? text;
        if (Document.GetMathMode() == UnoText.RichEditMathMode.MathOnly && (options & formatRtf) == 0)
        {
            /* Uno refuses plain text of a mathematics document; the Calculator asks for it to see whether its equation box
             * is empty. The whole range gives it. */
            Document.GetRange(0, int.MaxValue).GetText((UnoText.TextGetOptions)options, out text);
            if ((options & allowFinalEop) == 0 && text?.EndsWith('\r') == true) text = text[..^1];
        }
        else Document.GetText((UnoText.TextGetOptions)options, out text);
        *value = HString.Create(text ?? "");
        return 0;
    }

    int IUI_Text_ITextDocument4_Abi.SetMathMode(int mode)
    {
        Document.SetMathMode((UnoText.RichEditMathMode)mode);
        if (Document.GetMathMode() == UnoText.RichEditMathMode.MathOnly) LiveMathColor.Attach(Document);
        return 0;
    }

    int IUI_Text_ITextDocument4_Abi.GetMath(IntPtr* value)
    {
        Document.GetMathML(out var math);
        math = MathBuildUp.Convert(math ?? "");
        if (Ccw.Calls) Ccw.Log($"GetMath: {math}");
        *value = HString.Create(math);
        return 0;
    }

    int IUI_Text_ITextDocument4_Abi.SetMath(IntPtr value)
    {
        var math = HString.Read(value) ?? "";
        try { Document.SetMathML(math); }
        /* no MathML empties the document: Uno does that and then reports the text as invalid */
        catch (ArgumentException) when (math.Length == 0 && Document.GetMathMode() == UnoText.RichEditMathMode.MathOnly) { }
        return 0;
    }
}

public unsafe class TextRangeShim : ShimObject, IUI_Text_ITextRange_Abi
{
    public override string RuntimeClassName => "";
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
        [(UI_Text_ITextRange_Vtbl.Iid, UI_Text_ITextRange_Vtbl.Vtbl, UI_Text_ITextRange_Vtbl.Implements)];
    UnoText.ITextRange Range => (UnoText.ITextRange)UnoObject!;

    int IUI_Text_ITextRange_Abi.get_Character(char* result) { *result = Range.Character; return 0; }
    int IUI_Text_ITextRange_Abi.put_Character(char value) { Range.Character = value; return 0; }
    int IUI_Text_ITextRange_Abi.GetText(uint options, IntPtr* value)
    {
        Range.GetText((UnoText.TextGetOptions)options, out var text);
        *value = HString.Create(text ?? "");
        return 0;
    }
}

public sealed class TextSelectionShim : TextRangeShim, IUI_Text_ITextSelection_Abi
{
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
        [(UI_Text_ITextSelection_Vtbl.Iid, UI_Text_ITextSelection_Vtbl.Vtbl, UI_Text_ITextSelection_Vtbl.Implements),
         (UI_Text_ITextRange_Vtbl.Iid, UI_Text_ITextRange_Vtbl.Vtbl, UI_Text_ITextRange_Vtbl.Implements)];
}

public sealed class TextCharacterFormatShim : ShimObject, IUI_Text_ITextCharacterFormat_Abi
{
    public override string RuntimeClassName => "";
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
        [(UI_Text_ITextCharacterFormat_Vtbl.Iid, UI_Text_ITextCharacterFormat_Vtbl.Vtbl, UI_Text_ITextCharacterFormat_Vtbl.Implements)];
}

public sealed class TextParagraphFormatShim : ShimObject, IUI_Text_ITextParagraphFormat_Abi
{
    public override string RuntimeClassName => "";
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
        [(UI_Text_ITextParagraphFormat_Vtbl.Iid, UI_Text_ITextParagraphFormat_Vtbl.Vtbl, UI_Text_ITextParagraphFormat_Vtbl.Implements)];
}
