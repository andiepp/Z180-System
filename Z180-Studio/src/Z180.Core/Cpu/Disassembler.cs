namespace Z180.Core.Cpu;

/// <summary>One disassembled instruction.</summary>
public sealed record Instruction(ushort Address, int Length, string Mnemonic, string Operands, bool Defined)
{
    public string Text => Operands.Length == 0 ? Mnemonic : $"{Mnemonic} {Operands}";

    /// <summary>Address the instruction may transfer control to (JP/JR/CALL/DJNZ/RST nn), if fixed.</summary>
    public ushort? Target { get; init; }

    /// <summary>CALL, CALL cc or RST: returns to the next instruction.</summary>
    public bool IsCall { get; init; }

    public override string ToString() => Text;
}

/// <summary>
/// Z180 disassembler (zmac/Zilog mnemonics, hex as 1234h). Opcodes the Z180 does not define
/// (undocumented Z80 forms, which TRAP on the chip) are shown as DB.
/// </summary>
public static class Disassembler
{
    private static readonly string[] R = { "B", "C", "D", "E", "H", "L", "(HL)", "A" };
    private static readonly string[] Rp = { "BC", "DE", "HL", "SP" };
    private static readonly string[] Rp2 = { "BC", "DE", "HL", "AF" };
    private static readonly string[] Cc = { "NZ", "Z", "NC", "C", "PO", "PE", "P", "M" };
    private static readonly string[] Alu = { "ADD", "ADC", "SUB", "SBC", "AND", "XOR", "OR", "CP" };
    private static readonly string[] AluArg = { "A,", "A,", "", "A,", "", "", "", "" };
    private static readonly string[] Rot = { "RLC", "RRC", "RL", "RR", "SLA", "SRA", "SLL", "SRL" };

    public static string Hex8(int v) => FormatHex(v & 0xFF, 2);
    public static string Hex16(int v) => FormatHex(v & 0xFFFF, 4);

    // zmac-compatible: a leading digit, trailing h (0FFh)
    private static string FormatHex(int v, int digits)
    {
        string s = v.ToString(digits == 2 ? "X2" : "X4");
        return (char.IsLetter(s[0]) ? "0" : "") + s + "h";
    }

    /// <summary>
    /// Data bytes as a DB line: runs of printable characters as a string, the rest in hex
    /// (<c>DB "Hello",0Dh,0Ah,00h</c>). A run needs three characters, or two when a terminator
    /// (00h, CR, LF) follows - so that numbers such as 5678h do not show as "xV".
    /// </summary>
    public static string FormatData(IReadOnlyList<byte> bytes)
    {
        var parts = new List<string>();
        int i = 0;
        while (i < bytes.Count)
        {
            int j = i;
            while (j < bytes.Count && bytes[j] is >= 0x20 and < 0x7F and not (byte)'"') j++;
            bool terminated = j < bytes.Count && bytes[j] is 0x00 or 0x0D or 0x0A;
            if (j - i >= 3 || (j - i == 2 && terminated))
            {
                parts.Add("\"" + string.Concat(Enumerable.Range(i, j - i).Select(k => (char)bytes[k])) + "\"");
                i = j;
            }
            else
            {
                parts.Add(Hex8(bytes[i]));
                i++;
            }
        }
        return "DB " + string.Join(",", parts);
    }

    /// <summary>Disassembles the instruction at <paramref name="address"/>.</summary>
    /// <param name="symbol">Optional name for an address operand (e.g. a label).</param>
    public static Instruction Decode(Func<ushort, byte> read, ushort address, Func<ushort, string?>? symbol = null)
    {
        int pc = address;
        byte Next() => read((ushort)pc++);
        string Addr(ushort a) => symbol?.Invoke(a) ?? Hex16(a);

        byte op = Next();
        string idx = "HL";
        if (op == 0xDD || op == 0xFD)
        {
            idx = op == 0xDD ? "IX" : "IY";
            byte next = read((ushort)pc);
            if (!IsIndexedDefined(next))
                return new Instruction(address, 1, "DB", Hex8(op), false);
            pc++;
            op = next;
            if (op == 0xCB) return DecodeIndexedCb(read, address, ref pc, idx);
        }
        else if (op == 0xCB)
        {
            return DecodeCb(address, Next());
        }
        else if (op == 0xED)
        {
            return DecodeEd(read, address, ref pc, Addr);
        }

        int x = op >> 6, y = (op >> 3) & 7, z = op & 7, p = y >> 1, q = y & 1;
        bool ix = idx != "HL";

        string Mem()
        {
            if (!ix) return "(HL)";
            sbyte d = (sbyte)Next();
            return d < 0 ? $"({idx}-{Hex8(-d)})" : $"({idx}+{Hex8(d)})";
        }
        string Reg(int r) => r == 6 ? Mem() : R[r];
        string Pair(int pp) => pp == 2 ? idx : Rp[pp];
        string Pair2(int pp) => pp == 2 ? idx : Rp2[pp];

        Instruction Make(string m, string o = "", ushort? target = null, bool call = false) =>
            new(address, pc - address, m, o, true) { Target = target, IsCall = call };

        Instruction Rel(string m, string prefix)
        {
            sbyte d = (sbyte)Next();
            ushort t = (ushort)(pc + d);
            return Make(m, prefix + Addr(t), t);
        }

        switch (x)
        {
            case 0:
                switch (z)
                {
                    case 0:
                        return y switch
                        {
                            0 => Make("NOP"),
                            1 => Make("EX", "AF,AF'"),
                            2 => Rel("DJNZ", ""),
                            3 => Rel("JR", ""),
                            _ => Rel("JR", Cc[y - 4] + ","),
                        };
                    case 1:
                        if (q == 0) { ushort nn = Word(); return Make("LD", $"{Pair(p)},{Hex16(nn)}"); }
                        return Make("ADD", $"{idx},{Pair(p)}");
                    case 2:
                        switch (y)
                        {
                            case 0: return Make("LD", "(BC),A");
                            case 1: return Make("LD", "A,(BC)");
                            case 2: return Make("LD", "(DE),A");
                            case 3: return Make("LD", "A,(DE)");
                            case 4: return Make("LD", $"({Addr(Word())}),{idx}");
                            case 5: return Make("LD", $"{idx},({Addr(Word())})");
                            case 6: return Make("LD", $"({Addr(Word())}),A");
                            default: return Make("LD", $"A,({Addr(Word())})");
                        }
                    case 3: return Make(q == 0 ? "INC" : "DEC", Pair(p));
                    case 4: return Make("INC", Reg(y));
                    case 5: return Make("DEC", Reg(y));
                    case 6:
                        {
                            string dst = Reg(y);
                            return Make("LD", $"{dst},{Hex8(Next())}");
                        }
                    default:
                        return Make(new[] { "RLCA", "RRCA", "RLA", "RRA", "DAA", "CPL", "SCF", "CCF" }[y]);
                }
            case 1:
                if (op == 0x76) return Make("HALT");
                if (z == 6) return Make("LD", $"{R[y]},{Mem()}");
                if (y == 6) return Make("LD", $"{Mem()},{R[z]}");
                return Make("LD", $"{R[y]},{R[z]}");
            case 2:
                return Make(Alu[y], AluArg[y] + Reg(z));
            default:
                switch (z)
                {
                    case 0: return Make("RET", Cc[y]);
                    case 1:
                        if (q == 0) return Make("POP", Pair2(p));
                        return p switch
                        {
                            0 => Make("RET"),
                            1 => Make("EXX"),
                            2 => Make("JP", $"({idx})"),
                            _ => Make("LD", $"SP,{idx}"),
                        };
                    case 2: { ushort nn = Word(); return Make("JP", $"{Cc[y]},{Addr(nn)}", nn); }
                    case 3:
                        switch (y)
                        {
                            case 0: { ushort nn = Word(); return Make("JP", Addr(nn), nn); }
                            case 2: return Make("OUT", $"({Hex8(Next())}),A");
                            case 3: return Make("IN", $"A,({Hex8(Next())})");
                            case 4: return Make("EX", $"(SP),{idx}");
                            case 5: return Make("EX", "DE,HL");
                            case 6: return Make("DI");
                            default: return Make("EI");
                        }
                    case 4: { ushort nn = Word(); return Make("CALL", $"{Cc[y]},{Addr(nn)}", nn, true); }
                    case 5:
                        if (q == 0) return Make("PUSH", Pair2(p));
                        { ushort nn = Word(); return Make("CALL", Addr(nn), nn, true); }
                    case 6: return Make(Alu[y], AluArg[y] + Hex8(Next()));
                    default: return Make("RST", Hex8(y * 8), (ushort)(y * 8), true);
                }
        }

        ushort Word()
        {
            byte lo = Next(), hi = Next();
            return (ushort)(hi << 8 | lo);
        }
    }

    private static bool IsIndexedDefined(byte op) => op switch
    {
        0x09 or 0x19 or 0x29 or 0x39 or 0x21 or 0x22 or 0x23 or 0x2A or 0x2B or 0x34 or 0x35 or 0x36 => true,
        0x46 or 0x4E or 0x56 or 0x5E or 0x66 or 0x6E or 0x7E => true,
        0x70 or 0x71 or 0x72 or 0x73 or 0x74 or 0x75 or 0x77 => true,
        0x86 or 0x8E or 0x96 or 0x9E or 0xA6 or 0xAE or 0xB6 or 0xBE => true,
        0xCB or 0xE1 or 0xE3 or 0xE5 or 0xE9 or 0xF9 => true,
        _ => false,
    };

    private static Instruction DecodeCb(ushort address, byte op)
    {
        int x = op >> 6, y = (op >> 3) & 7, z = op & 7;
        if (x == 0 && y == 6) return new Instruction(address, 1, "DB", Hex8(0xCB), false);   // SLL: TRAP on the Z180
        return x switch
        {
            0 => new Instruction(address, 2, Rot[y], R[z], true),
            1 => new Instruction(address, 2, "BIT", $"{y},{R[z]}", true),
            2 => new Instruction(address, 2, "RES", $"{y},{R[z]}", true),
            _ => new Instruction(address, 2, "SET", $"{y},{R[z]}", true),
        };
    }

    private static Instruction DecodeIndexedCb(Func<ushort, byte> read, ushort address, ref int pc, string idx)
    {
        sbyte d = (sbyte)read((ushort)pc);
        byte op = read((ushort)(pc + 1));
        int x = op >> 6, y = (op >> 3) & 7, z = op & 7;
        if (z != 6 || (x == 0 && y == 6)) return new Instruction(address, 1, "DB", Hex8(read(address)), false);
        string mem = d < 0 ? $"({idx}-{Hex8(-d)})" : $"({idx}+{Hex8(d)})";
        return x switch
        {
            0 => new Instruction(address, 4, Rot[y], mem, true),
            1 => new Instruction(address, 4, "BIT", $"{y},{mem}", true),
            2 => new Instruction(address, 4, "RES", $"{y},{mem}", true),
            _ => new Instruction(address, 4, "SET", $"{y},{mem}", true),
        };
    }

    private static Instruction DecodeEd(Func<ushort, byte> read, ushort address, ref int pc, Func<ushort, string> addr)
    {
        byte op = read((ushort)pc++);
        int x = op >> 6, y = (op >> 3) & 7, z = op & 7, p = y >> 1, q = y & 1;
        Instruction Make(string m, string o, int length) => new(address, length, m, o, true);
        Instruction Undefined() => new(address, 1, "DB", Hex8(0xED), false);

        if (x == 0)
        {
            switch (z)
            {
                case 0:
                    {
                        byte n = read((ushort)pc);
                        return y == 6 ? Make("IN0", $"({Hex8(n)})", 3) : Make("IN0", $"{R[y]},({Hex8(n)})", 3);
                    }
                case 1:
                    if (y == 6) return Undefined();
                    return Make("OUT0", $"({Hex8(read((ushort)pc))}),{R[y]}", 3);
                case 4:
                    return Make("TST", R[y], 2);
                default:
                    return Undefined();
            }
        }
        if (x == 1)
        {
            switch (z)
            {
                case 0: return y == 6 ? Make("IN", "(C)", 2) : Make("IN", $"{R[y]},(C)", 2);
                case 1: return y == 6 ? Undefined() : Make("OUT", $"(C),{R[y]}", 2);
                case 2: return Make(q == 0 ? "SBC" : "ADC", $"HL,{Rp[p]}", 2);
                case 3:
                    {
                        ushort nn = (ushort)(read((ushort)pc) | read((ushort)(pc + 1)) << 8);
                        return q == 0 ? Make("LD", $"({addr(nn)}),{Rp[p]}", 4) : Make("LD", $"{Rp[p]},({addr(nn)})", 4);
                    }
                case 4:
                    return y switch
                    {
                        0 => Make("NEG", "", 2),
                        4 => Make("TST", Hex8(read((ushort)pc)), 3),
                        6 => Make("TSTIO", $"({Hex8(read((ushort)pc))})", 3),   // zmac syntax
                        1 or 3 or 5 or 7 => Make("MLT", Rp[p], 2),
                        _ => Undefined(),
                    };
                case 5:
                    return y switch { 0 => Make("RETN", "", 2), 1 => Make("RETI", "", 2), _ => Undefined() };
                case 6:
                    return y switch
                    {
                        0 => Make("IM", "0", 2),
                        2 => Make("IM", "1", 2),
                        3 => Make("IM", "2", 2),
                        6 => Make("SLP", "", 2),
                        _ => Undefined(),
                    };
                default:
                    return y switch
                    {
                        0 => Make("LD", "I,A", 2),
                        1 => Make("LD", "R,A", 2),
                        2 => Make("LD", "A,I", 2),
                        3 => Make("LD", "A,R", 2),
                        4 => Make("RRD", "", 2),
                        5 => Make("RLD", "", 2),
                        _ => Undefined(),
                    };
            }
        }
        string? block = op switch
        {
            0x83 => "OTIM", 0x8B => "OTDM", 0x93 => "OTIMR", 0x9B => "OTDMR",
            0xA0 => "LDI", 0xA1 => "CPI", 0xA2 => "INI", 0xA3 => "OUTI",
            0xA8 => "LDD", 0xA9 => "CPD", 0xAA => "IND", 0xAB => "OUTD",
            0xB0 => "LDIR", 0xB1 => "CPIR", 0xB2 => "INIR", 0xB3 => "OTIR",
            0xB8 => "LDDR", 0xB9 => "CPDR", 0xBA => "INDR", 0xBB => "OTDR",
            _ => null,
        };
        return block == null ? Undefined() : Make(block, "", 2);
    }
}
