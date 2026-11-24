using System.IO;
using System.Xml;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;

namespace Z180.Studio.Editor;

/// <summary>Syntax colouring for zmac Z180 assembler and C (dark background).</summary>
public static class Syntax
{
    public const string Mnemonics =
        "ADC ADD AND BIT CALL CCF CP CPD CPDR CPI CPIR CPL DAA DEC DI DJNZ EI EX EXX HALT IM IN IN0 INC IND INDR INI INIR " +
        "JP JR LD LDD LDDR LDI LDIR MLT NEG NOP OR OTDM OTDMR OTDR OTIM OTIMR OTIR OUT OUT0 OUTD OUTI POP PUSH RES RET RETI RETN " +
        "RL RLA RLC RLCA RLD RR RRA RRC RRCA RRD RST SBC SCF SET SLA SLP SRA SRL SUB TST TSTIO XOR";

    public const string Registers = "A B C D E H L I R AF BC DE HL SP IX IY IXH IXL IYH IYL NZ Z NC PO PE P M";

    public const string Directives =
        "ORG EQU DEFL DB DW DS DEFB DEFW DEFS DEFM TEXT ASCII END INCLUDE MACRO ENDM LOCAL IF ELSE ENDIF IFDEF IFNDEF " +
        "PHASE DEPHASE ASSERT Z180 Z80 ALIGN COND ENDC";

    private static IHighlightingDefinition? _asm, _c;

    public static IHighlightingDefinition Assembler => _asm ??= Load(AsmXshd());
    public static IHighlightingDefinition C => _c ??= Load(CXshd());

    public static IHighlightingDefinition For(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".c" or ".h" ? C : Assembler;

    private static IHighlightingDefinition Load(string xshd)
    {
        using var reader = XmlReader.Create(new StringReader(xshd));
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }

    private static string Words(string list) =>
        string.Join("", list.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w =>
            $"<Word>{System.Security.SecurityElement.Escape(w)}</Word>"));

    private static string AsmXshd() => $"""
        <SyntaxDefinition name="Z180 Assembler" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
          <Color name="Comment" foreground="#6A9955" fontStyle="italic"/>
          <Color name="String" foreground="#CE9178"/>
          <Color name="Number" foreground="#B5CEA8"/>
          <Color name="Mnemonic" foreground="#6CB6FF" fontWeight="bold"/>
          <Color name="Register" foreground="#C3A6FF"/>
          <Color name="Directive" foreground="#E8A33D"/>
          <Color name="Label" foreground="#4FB3BF"/>
          <RuleSet ignoreCase="true">
            <Span color="Comment" begin=";"/>
            <Span color="String"><Begin>"</Begin><End>"</End></Span>
            <Span color="String"><Begin>'(?=[^']{"{1,2}"}')</Begin><End>'</End></Span>
            <Keywords color="Mnemonic">{Words(Mnemonics)}</Keywords>
            <Rule color="Directive">(?&lt;![\w.])\.?\b({string.Join("|", Directives.Split(' '))})\b</Rule>
            <Keywords color="Register">{Words(Registers)}</Keywords>
            <Rule color="Label">^[A-Za-z_.@$][\w.@$]*:?(?=\s|$)</Rule>
            <Rule color="Number">\b(0x[0-9a-f]+|[0-9][0-9a-f]*h|[01]+b|\d+)\b|\$[0-9a-f]+|%[01]+</Rule>
          </RuleSet>
        </SyntaxDefinition>
        """;

    private static string CXshd() => $"""
        <SyntaxDefinition name="C" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
          <Color name="Comment" foreground="#6A9955" fontStyle="italic"/>
          <Color name="String" foreground="#CE9178"/>
          <Color name="Number" foreground="#B5CEA8"/>
          <Color name="Keyword" foreground="#6CB6FF" fontWeight="bold"/>
          <Color name="Type" foreground="#4FB3BF"/>
          <Color name="Preprocessor" foreground="#E8A33D"/>
          <Color name="Z88dk" foreground="#C3A6FF"/>
          <RuleSet>
            <Span color="Comment" begin="//"/>
            <Span color="Comment" multiline="true"><Begin>/\*</Begin><End>\*/</End></Span>
            <Span color="Preprocessor" begin="^\s*\#"/>
            <Span color="String"><Begin>"</Begin><End>"</End><RuleSet><Span begin="\\" end="."/></RuleSet></Span>
            <Span color="String"><Begin>'</Begin><End>'</End><RuleSet><Span begin="\\" end="."/></RuleSet></Span>
            <Keywords color="Keyword">{Words("if else for while do switch case default break continue return goto sizeof typedef struct union enum static extern const volatile register inline")}</Keywords>
            <Keywords color="Type">{Words("void char short int long float double signed unsigned bool uint8_t int8_t uint16_t int16_t uint32_t int32_t size_t")}</Keywords>
            <Keywords color="Z88dk">{Words("__sfr __at __z88dk_fastcall __z88dk_callee __smallc __naked __interrupt __critical __asm __endasm")}</Keywords>
            <Rule color="Number">\b(0x[0-9a-fA-F]+|0b[01]+|\d+(\.\d+)?)[uUlL]*\b</Rule>
          </RuleSet>
        </SyntaxDefinition>
        """;
}
