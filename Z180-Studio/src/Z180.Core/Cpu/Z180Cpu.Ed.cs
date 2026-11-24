namespace Z180.Core.Cpu;

public sealed partial class Z180Cpu
{
    private void ExecuteEd()
    {
        byte op = FetchOp();
        bool z180 = Model == CpuModel.Z180;
        if (z180 && !EdValidZ180(op))
        {
            Trap(false);
            return;
        }
        States += EdT[op];
        int y = (op >> 3) & 7, z = op & 7;

        if (op < 0x40)
        {
            if (!z180) return;   // Z80: 2-byte NOP
            switch (z)
            {
                case 0:   // IN0 r,(n)
                    {
                        byte n = FetchByte();
                        byte v = _bus.In(n);
                        if (y != 6) SetR0(y, v);
                        F = (byte)((F & FlagC) | Sz53P[v]);
                        break;
                    }
                case 1:   // OUT0 (n),r
                    {
                        byte n = FetchByte();
                        _bus.Out(n, GetR0(y));
                        break;
                    }
                default:  // TST r / TST (HL)
                    Tst(y == 6 ? Read(HL) : GetR0(y));
                    break;
            }
            return;
        }

        if (op >= 0x80)
        {
            ExecuteBlock(op);
            return;
        }

        switch (z)
        {
            case 0:   // IN r,(C)
                {
                    byte v = _bus.In(BC);
                    WZ = (ushort)(BC + 1);
                    if (y != 6) SetR0(y, v);
                    F = (byte)((F & FlagC) | Sz53P[v]);
                    break;
                }
            case 1:   // OUT (C),r ; ED 71 = OUT (C),0 (Z80)
                _bus.Out(BC, y == 6 ? (byte)0 : GetR0(y));
                WZ = (ushort)(BC + 1);
                break;
            case 2:
                if ((y & 1) == 0) Sbc16(GetRp0(y >> 1)); else Adc16(GetRp0(y >> 1));
                break;
            case 3:
                {
                    ushort a = FetchWord();
                    if ((y & 1) == 0) WriteWord(a, GetRp0(y >> 1));
                    else SetRp0(y >> 1, ReadWord(a));
                    WZ = (ushort)(a + 1);
                    break;
                }
            case 4:
                if (z180 && y != 0)
                {
                    switch (y)
                    {
                        case 4: Tst(FetchByte()); break;                                   // TST n
                        case 6: Tst((byte)(_bus.In(C) & FetchByte())); break;              // TSTIO n
                        default:                                                           // MLT rr
                            {
                                int p = y >> 1;
                                ushort v = GetRp0(p);
                                SetRp0(p, (ushort)((v >> 8) * (v & 0xFF)));
                                break;
                            }
                    }
                }
                else
                {
                    byte v = A; A = 0; Sub8(v, 0);   // NEG (and its Z80 mirrors)
                }
                break;
            case 5:   // RETN / RETI (Z80 mirrors: RETN)
                PC = Pop(); WZ = PC;
                if (y != 1 || !z180) IFF1 = IFF2;   // Z180 RETI leaves IEF1 alone
                if (y == 1) Reti?.Invoke();          // Z80 peripherals decode RETI (daisy chain)
                break;
            case 6:
                if (z180 && y == 6)
                {
                    Sleeping = true;   // SLP
                }
                else
                {
                    IM = (y & 3) switch { 0 or 1 => 0, 2 => 1, _ => 2 };
                }
                break;
            default:
                switch (y)
                {
                    case 0: I = A; break;
                    case 1: R = A; break;
                    case 2: A = I; F = (byte)((F & FlagC) | Sz53[A] | (IFF2 ? FlagP : 0)); break;
                    case 3: A = R; F = (byte)((F & FlagC) | Sz53[A] | (IFF2 ? FlagP : 0)); break;
                    case 4:   // RRD
                        {
                            byte v = Read(HL);
                            Write(HL, (byte)(A << 4 | v >> 4));
                            A = (byte)((A & 0xF0) | (v & 0x0F));
                            F = (byte)((F & FlagC) | Sz53P[A]);
                            WZ = (ushort)(HL + 1);
                            break;
                        }
                    case 5:   // RLD
                        {
                            byte v = Read(HL);
                            Write(HL, (byte)(v << 4 | (A & 0x0F)));
                            A = (byte)((A & 0xF0) | v >> 4);
                            F = (byte)((F & FlagC) | Sz53P[A]);
                            WZ = (ushort)(HL + 1);
                            break;
                        }
                    default: break;   // Z80: NOP
                }
                break;
        }
    }

    private ushort GetRp0(int p) => p switch { 0 => BC, 1 => DE, 2 => HL, _ => SP };

    private void SetRp0(int p, ushort v)
    {
        switch (p)
        {
            case 0: BC = v; break;
            case 1: DE = v; break;
            case 2: HL = v; break;
            default: SP = v; break;
        }
    }

    private void Tst(byte v)
    {
        byte r = (byte)(A & v);
        F = (byte)(Sz53P[r] | FlagH);
    }

    private void ExecuteBlock(byte op)
    {
        switch (op)
        {
            case 0x83: case 0x8B: case 0x93: case 0x9B:   // OTIM, OTDM, OTIMR, OTDMR (Z180 only)
                {
                    if (Model != CpuModel.Z180) return;
                    int dir = (op & 0x08) == 0 ? 1 : -1;
                    byte v = Read(HL);
                    _bus.Out(C, v);
                    HL = (ushort)(HL + dir);
                    C = (byte)(C + dir);
                    int b = B - 1;
                    B = (byte)b;
                    F = (byte)(Sz53P[B] | ((B & 0x0F) == 0x0F ? FlagH : 0) | ((v & 0x80) != 0 ? FlagN : 0) | (b < 0 ? FlagC : 0));
                    if ((op & 0x10) != 0 && B != 0) { PC -= 2; States += RepeatExtra; }
                    return;
                }
        }

        if ((op & 0xE4) != 0xA0) return;   // Z80: undefined ED 80..FF = NOP
        bool inc = (op & 0x08) == 0;
        bool repeat = (op & 0x10) != 0;
        switch (op & 0x07)
        {
            case 0:   // LDI / LDD / LDIR / LDDR
                {
                    byte v = Read(HL);
                    Write(DE, v);
                    HL = (ushort)(HL + (inc ? 1 : -1));
                    DE = (ushort)(DE + (inc ? 1 : -1));
                    BC--;
                    int n = v + A;
                    F = (byte)((F & (FlagS | FlagZ | FlagC)) | (BC != 0 ? FlagP : 0) | (n & FlagX) | ((n & 0x02) << 4));
                    if (repeat && BC != 0) { PC -= 2; WZ = (ushort)(PC + 1); States += RepeatExtra; }
                    break;
                }
            case 1:   // CPI / CPD / CPIR / CPDR
                {
                    byte v = Read(HL);
                    int r = A - v;
                    int h = (A ^ v ^ r) & FlagH;
                    int n = r - (h != 0 ? 1 : 0);
                    HL = (ushort)(HL + (inc ? 1 : -1));
                    BC--;
                    WZ = (ushort)(WZ + (inc ? 1 : -1));
                    F = (byte)((F & FlagC) | FlagN | h | (r & FlagS) | ((r & 0xFF) == 0 ? FlagZ : 0) | (BC != 0 ? FlagP : 0)
                               | (n & FlagX) | ((n & 0x02) << 4));
                    if (repeat && BC != 0 && (r & 0xFF) != 0) { PC -= 2; WZ = (ushort)(PC + 1); States += RepeatExtra; }
                    break;
                }
            case 2:   // INI / IND / INIR / INDR
                {
                    byte v = _bus.In(BC);
                    WZ = (ushort)(BC + (inc ? 1 : -1));
                    Write(HL, v);
                    HL = (ushort)(HL + (inc ? 1 : -1));
                    B--;
                    int k = v + ((C + (inc ? 1 : -1)) & 0xFF);
                    BlockIoFlags(v, k);
                    if (repeat && B != 0) { PC -= 2; States += RepeatExtra; }
                    break;
                }
            case 3:   // OUTI / OUTD / OTIR / OTDR
                {
                    byte v = Read(HL);
                    B--;
                    _bus.Out(BC, v);
                    WZ = (ushort)(BC + (inc ? 1 : -1));
                    HL = (ushort)(HL + (inc ? 1 : -1));
                    int k = v + L;
                    BlockIoFlags(v, k);
                    if (repeat && B != 0) { PC -= 2; States += RepeatExtra; }
                    break;
                }
        }
    }

    private void BlockIoFlags(byte v, int k)
    {
        F = (byte)(Sz53[B] | ((v & 0x80) != 0 ? FlagN : 0) | (k > 0xFF ? FlagH | FlagC : 0) | Parity[(k & 7) ^ B]);
    }
}
