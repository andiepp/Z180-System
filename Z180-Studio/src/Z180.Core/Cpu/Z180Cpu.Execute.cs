namespace Z180.Core.Cpu;

public sealed partial class Z180Cpu
{
    // ---- register access with IX/IY substitution ----------------------------------------------

    private ushort HLx
    {
        get => _idx switch { 0 => HL, 1 => IX, _ => IY };
        set { switch (_idx) { case 0: HL = value; break; case 1: IX = value; break; default: IY = value; break; } }
    }

    /// <summary>Register 0..7 (B C D E H L - A); H/L become IXH/IXL or IYH/IYL under a prefix.</summary>
    private byte GetR(int r)
    {
        switch (r)
        {
            case 0: return B;
            case 1: return C;
            case 2: return D;
            case 3: return E;
            case 4: return _idx switch { 0 => H, 1 => (byte)(IX >> 8), _ => (byte)(IY >> 8) };
            case 5: return _idx switch { 0 => L, 1 => (byte)IX, _ => (byte)IY };
            default: return A;
        }
    }

    private void SetR(int r, byte v)
    {
        switch (r)
        {
            case 0: B = v; break;
            case 1: C = v; break;
            case 2: D = v; break;
            case 3: E = v; break;
            case 4:
                if (_idx == 0) H = v;
                else if (_idx == 1) IX = (ushort)(v << 8 | (IX & 0xFF));
                else IY = (ushort)(v << 8 | (IY & 0xFF));
                break;
            case 5:
                if (_idx == 0) L = v;
                else if (_idx == 1) IX = (ushort)((IX & 0xFF00) | v);
                else IY = (ushort)((IY & 0xFF00) | v);
                break;
            default: A = v; break;
        }
    }

    /// <summary>Register without substitution (used next to an (IX+d) operand).</summary>
    private byte GetR0(int r) => r switch { 0 => B, 1 => C, 2 => D, 3 => E, 4 => H, 5 => L, _ => A };

    private void SetR0(int r, byte v)
    {
        switch (r)
        {
            case 0: B = v; break;
            case 1: C = v; break;
            case 2: D = v; break;
            case 3: E = v; break;
            case 4: H = v; break;
            case 5: L = v; break;
            default: A = v; break;
        }
    }

    /// <summary>Address of the (HL) operand, or (IX+d)/(IY+d) with the displacement fetched now.</summary>
    private ushort MemOperand()
    {
        if (_idx == 0) return HL;
        sbyte d = (sbyte)FetchByte();
        ushort a = (ushort)(HLx + d);
        WZ = a;
        return a;
    }

    /// <summary>16-bit register pair 0..3 = BC DE HL(x) SP.</summary>
    private ushort GetRp(int p) => p switch { 0 => BC, 1 => DE, 2 => HLx, _ => SP };

    private void SetRp(int p, ushort v)
    {
        switch (p)
        {
            case 0: BC = v; break;
            case 1: DE = v; break;
            case 2: HLx = v; break;
            default: SP = v; break;
        }
    }

    /// <summary>Pair for PUSH/POP 0..3 = BC DE HL(x) AF.</summary>
    private ushort GetRp2(int p) => p == 3 ? AF : GetRp(p);

    private void SetRp2(int p, ushort v)
    {
        if (p == 3) AF = v; else SetRp(p, v);
    }

    private bool Cond(int c) => c switch
    {
        0 => (F & FlagZ) == 0,
        1 => (F & FlagZ) != 0,
        2 => (F & FlagC) == 0,
        3 => (F & FlagC) != 0,
        4 => (F & FlagP) == 0,
        5 => (F & FlagP) != 0,
        6 => (F & FlagS) == 0,
        _ => (F & FlagS) != 0,
    };

    // ---- instruction execution --------------------------------------------------------------

    private bool _flagsLoaded;

    /// <summary>
    /// Measured on the SC126's Z8S180 (2026-11-24): F bits 5 and 3 are never changed by
    /// instructions - ADD, XOR, AND, CP, ADD HL leave them as they were; only POP AF and
    /// EX AF,AF' load them. The Z80 model computes them as the Z80 does (ZEXALL).
    /// </summary>
    private void Execute()
    {
        if (Model != CpuModel.Z180)
        {
            ExecuteInstruction();
            return;
        }
        byte kept = (byte)(F & (FlagY | FlagX));
        _flagsLoaded = false;
        ExecuteInstruction();
        if (!_flagsLoaded) F = (byte)((F & ~(FlagY | FlagX)) | kept);
    }

    private void ExecuteInstruction()
    {
        _opStart = PC;
        _idx = 0;
        byte op = FetchOp();
        while (op == 0xDD || op == 0xFD)
        {
            int idx = op == 0xDD ? 1 : 2;
            byte next = FetchOp();
            if (Model == CpuModel.Z180 && !IdxValid[next])
            {
                Trap(false);
                return;
            }
            if (next == 0xDD || next == 0xFD || next == 0xED)
            {
                // Z80: the earlier prefix acts as a 4-state NOP
                States += 4;
                _idx = 0;
                if (next == 0xED) { op = next; break; }
                op = next;
                continue;
            }
            _idx = idx;
            op = next;
            break;
        }

        if (op == 0xCB)
        {
            if (_idx != 0) ExecuteIndexedCb(); else ExecuteCb();
            return;
        }
        if (op == 0xED)
        {
            ExecuteEd();
            return;
        }

        States += _idx == 0 ? _t.Main[op] : _t.Idx[op];
        int x = op >> 6, y = (op >> 3) & 7, z = op & 7;

        switch (x)
        {
            case 1:
                if (op == 0x76)
                {
                    Halted = true;
                }
                else if (z == 6)
                {
                    ushort a = MemOperand();
                    SetR0(y, Read(a));
                }
                else if (y == 6)
                {
                    ushort a = MemOperand();
                    Write(a, GetR0(z));
                }
                else
                {
                    SetR(y, GetR(z));
                }
                return;

            case 2:
                Alu(y, z == 6 ? Read(MemOperand()) : GetR(z));
                return;
        }

        switch (op)
        {
            case 0x00: break;
            case 0x08:
                {
                    ushort t = AF; AF = AF_; AF_ = t;
                    _flagsLoaded = true;
                    break;
                }
            case 0x10:
                B--;
                if (B != 0) { sbyte d = (sbyte)FetchByte(); PC = (ushort)(PC + d); WZ = PC; States += _t.DjnzTaken; }
                else PC++;
                break;
            case 0x18:
                {
                    sbyte d = (sbyte)FetchByte(); PC = (ushort)(PC + d); WZ = PC;
                    break;
                }
            case 0x20: case 0x28: case 0x30: case 0x38:
                if (Cond(y - 4)) { sbyte d = (sbyte)FetchByte(); PC = (ushort)(PC + d); WZ = PC; States += _t.JrTaken; }
                else PC++;
                break;

            case 0x01: case 0x11: case 0x21: case 0x31:
                SetRp(y >> 1, FetchWord());
                break;
            case 0x09: case 0x19: case 0x29: case 0x39:
                HLx = Add16(HLx, GetRp(y >> 1));
                break;

            case 0x02: Write(BC, A); WZ = (ushort)(((C + 1) & 0xFF) | A << 8); break;
            case 0x12: Write(DE, A); WZ = (ushort)(((E + 1) & 0xFF) | A << 8); break;
            case 0x0A: A = Read(BC); WZ = (ushort)(BC + 1); break;
            case 0x1A: A = Read(DE); WZ = (ushort)(DE + 1); break;
            case 0x22: { ushort a = FetchWord(); WriteWord(a, HLx); WZ = (ushort)(a + 1); break; }
            case 0x2A: { ushort a = FetchWord(); HLx = ReadWord(a); WZ = (ushort)(a + 1); break; }
            case 0x32: { ushort a = FetchWord(); Write(a, A); WZ = (ushort)(((a + 1) & 0xFF) | A << 8); break; }
            case 0x3A: { ushort a = FetchWord(); A = Read(a); WZ = (ushort)(a + 1); break; }

            case 0x03: case 0x13: case 0x23: case 0x33:
                SetRp(y >> 1, (ushort)(GetRp(y >> 1) + 1));
                break;
            case 0x0B: case 0x1B: case 0x2B: case 0x3B:
                SetRp(y >> 1, (ushort)(GetRp(y >> 1) - 1));
                break;

            case 0x04: case 0x0C: case 0x14: case 0x1C: case 0x24: case 0x2C: case 0x3C:
                SetR(y, Inc8(GetR(y)));
                break;
            case 0x05: case 0x0D: case 0x15: case 0x1D: case 0x25: case 0x2D: case 0x3D:
                SetR(y, Dec8(GetR(y)));
                break;
            case 0x34: { ushort a = MemOperand(); Write(a, Inc8(Read(a))); break; }
            case 0x35: { ushort a = MemOperand(); Write(a, Dec8(Read(a))); break; }

            case 0x06: case 0x0E: case 0x16: case 0x1E: case 0x26: case 0x2E: case 0x3E:
                SetR(y, FetchByte());
                break;
            case 0x36: { ushort a = MemOperand(); Write(a, FetchByte()); break; }

            case 0x07:
                {
                    int c = A >> 7; A = (byte)(A << 1 | c);
                    F = (byte)((F & (FlagS | FlagZ | FlagP)) | (A & (FlagY | FlagX)) | c);
                    break;
                }
            case 0x0F:
                {
                    int c = A & 1; A = (byte)(A >> 1 | c << 7);
                    F = (byte)((F & (FlagS | FlagZ | FlagP)) | (A & (FlagY | FlagX)) | c);
                    break;
                }
            case 0x17:
                {
                    int c = A >> 7; A = (byte)(A << 1 | (F & FlagC));
                    F = (byte)((F & (FlagS | FlagZ | FlagP)) | (A & (FlagY | FlagX)) | c);
                    break;
                }
            case 0x1F:
                {
                    int c = A & 1; A = (byte)(A >> 1 | (F & FlagC) << 7);
                    F = (byte)((F & (FlagS | FlagZ | FlagP)) | (A & (FlagY | FlagX)) | c);
                    break;
                }
            case 0x27: Daa(); break;
            case 0x2F:
                A ^= 0xFF;
                F = (byte)((F & (FlagS | FlagZ | FlagP | FlagC)) | FlagH | FlagN | (A & (FlagY | FlagX)));
                break;
            case 0x37:
                F = (byte)((F & (FlagS | FlagZ | FlagP)) | FlagC | (A & (FlagY | FlagX)));
                break;
            case 0x3F:
                F = (byte)((F & (FlagS | FlagZ | FlagP)) | ((F & FlagC) != 0 ? FlagH : FlagC) | (A & (FlagY | FlagX)));
                break;

            // ---- x = 3 ------------------------------------------------------------------------
            case 0xC0: case 0xC8: case 0xD0: case 0xD8: case 0xE0: case 0xE8: case 0xF0: case 0xF8:
                if (Cond(y)) { PC = Pop(); WZ = PC; States += _t.RetTaken; }
                break;
            case 0xC1: case 0xD1: case 0xE1: case 0xF1:
                SetRp2(y >> 1, Pop());
                if (op == 0xF1) _flagsLoaded = true;
                break;
            case 0xC5: case 0xD5: case 0xE5: case 0xF5:
                Push(GetRp2(y >> 1));
                break;
            case 0xC9: PC = Pop(); WZ = PC; break;
            case 0xD9:
                {
                    ushort t = BC; BC = BC_; BC_ = t;
                    t = DE; DE = DE_; DE_ = t;
                    t = HL; HL = HL_; HL_ = t;
                    break;
                }
            case 0xE9: PC = HLx; break;
            case 0xF9: SP = HLx; break;

            case 0xC2: case 0xCA: case 0xD2: case 0xDA: case 0xE2: case 0xEA: case 0xF2: case 0xFA:
                {
                    ushort a = FetchWord(); WZ = a;
                    if (Cond(y)) { PC = a; States += _t.JpTaken; }
                    break;
                }
            case 0xC3: PC = FetchWord(); WZ = PC; break;
            case 0xD3:
                {
                    byte n = FetchByte();
                    _bus.Out((ushort)(A << 8 | n), A);
                    WZ = (ushort)(A << 8 | ((n + 1) & 0xFF));
                    break;
                }
            case 0xDB:
                {
                    byte n = FetchByte();
                    ushort port = (ushort)(A << 8 | n);
                    A = _bus.In(port);
                    WZ = (ushort)(port + 1);
                    break;
                }
            case 0xE3:
                {
                    ushort v = ReadWord(SP);
                    WriteWord(SP, HLx);
                    HLx = v; WZ = v;
                    break;
                }
            case 0xEB:
                {
                    ushort t = DE; DE = HL; HL = t;   // never IX/IY
                    break;
                }
            case 0xF3: IFF1 = IFF2 = false; _afterEi = true; break;
            case 0xFB: IFF1 = IFF2 = true; _afterEi = true; break;

            case 0xC4: case 0xCC: case 0xD4: case 0xDC: case 0xE4: case 0xEC: case 0xF4: case 0xFC:
                {
                    ushort a = FetchWord(); WZ = a;
                    if (Cond(y)) { Push(PC); PC = a; States += _t.CallTaken; }
                    break;
                }
            case 0xCD:
                {
                    ushort a = FetchWord(); WZ = a;
                    Push(PC); PC = a;
                    break;
                }
            case 0xC6: case 0xCE: case 0xD6: case 0xDE: case 0xE6: case 0xEE: case 0xF6: case 0xFE:
                Alu(y, FetchByte());
                break;
            case 0xC7: case 0xCF: case 0xD7: case 0xDF: case 0xE7: case 0xEF: case 0xF7: case 0xFF:
                Push(PC); PC = (ushort)(y << 3); WZ = PC;
                break;
        }
    }

    // ---- CB page ------------------------------------------------------------------------------

    private void ExecuteCb()
    {
        byte op = FetchOp();
        int x = op >> 6, y = (op >> 3) & 7, z = op & 7;
        if (Model == CpuModel.Z180 && x == 0 && y == 6)
        {
            Trap(false);   // SLL is undefined on the Z180
            return;
        }
        States += _t.Cb[op];
        if (z == 6)
        {
            ushort a = HL;
            byte v = Read(a);
            switch (x)
            {
                case 0: Write(a, Shift(y, v)); break;
                case 1: Bit(y, v, (byte)(WZ >> 8)); break;
                case 2: Write(a, (byte)(v & ~(1 << y))); break;
                default: Write(a, (byte)(v | (1 << y))); break;
            }
            return;
        }
        byte r = GetR0(z);
        switch (x)
        {
            case 0: SetR0(z, Shift(y, r)); break;
            case 1: Bit(y, r, r); break;
            case 2: SetR0(z, (byte)(r & ~(1 << y))); break;
            default: SetR0(z, (byte)(r | (1 << y))); break;
        }
    }

    private void ExecuteIndexedCb()
    {
        sbyte d = (sbyte)FetchByte();
        byte op = FetchByte();   // the 4th byte is not an M1 cycle
        int x = op >> 6, y = (op >> 3) & 7, z = op & 7;
        if (Model == CpuModel.Z180 && (z != 6 || (x == 0 && y == 6)))
        {
            Trap(true);
            return;
        }
        States += ((op & 0xC0) == 0x40 ? _t.CbIdxBit : _t.CbIdxOther);
        ushort a = (ushort)(HLx + d);
        WZ = a;
        byte v = Read(a);
        byte res;
        switch (x)
        {
            case 0: res = Shift(y, v); break;
            case 1: Bit(y, v, (byte)(a >> 8)); return;
            case 2: res = (byte)(v & ~(1 << y)); break;
            default: res = (byte)(v | (1 << y)); break;
        }
        Write(a, res);
        if (z != 6) SetR0(z, res);   // undocumented copy to a register (Z80 only)
    }
}
