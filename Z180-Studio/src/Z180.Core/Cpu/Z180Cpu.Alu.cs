namespace Z180.Core.Cpu;

public sealed partial class Z180Cpu
{
    private void Add8(byte v, int carry)
    {
        int a = A;
        int r = a + v + carry;
        F = (byte)((r & (FlagS | FlagY | FlagX)) | ((r & 0xFF) == 0 ? FlagZ : 0) | ((a ^ v ^ r) & FlagH)
                   | (((a ^ ~v) & (a ^ r) & 0x80) >> 5) | ((r >> 8) & FlagC));
        A = (byte)r;
    }

    private void Sub8(byte v, int carry)
    {
        int a = A;
        int r = a - v - carry;
        F = (byte)((r & (FlagS | FlagY | FlagX)) | ((r & 0xFF) == 0 ? FlagZ : 0) | ((a ^ v ^ r) & FlagH)
                   | (((a ^ v) & (a ^ r) & 0x80) >> 5) | FlagN | ((r >> 8) & FlagC));
        A = (byte)r;
    }

    private void Cp8(byte v)
    {
        int a = A;
        int r = a - v;
        F = (byte)((r & FlagS) | (v & (FlagY | FlagX)) | ((r & 0xFF) == 0 ? FlagZ : 0) | ((a ^ v ^ r) & FlagH)
                   | (((a ^ v) & (a ^ r) & 0x80) >> 5) | FlagN | ((r >> 8) & FlagC));
    }

    private void And8(byte v) { A &= v; F = (byte)(Sz53P[A] | FlagH); }
    private void Xor8(byte v) { A ^= v; F = Sz53P[A]; }
    private void Or8(byte v) { A |= v; F = Sz53P[A]; }

    /// <summary>ALU operation 0..7 = ADD ADC SUB SBC AND XOR OR CP.</summary>
    private void Alu(int op, byte v)
    {
        switch (op)
        {
            case 0: Add8(v, 0); break;
            case 1: Add8(v, F & FlagC); break;
            case 2: Sub8(v, 0); break;
            case 3: Sub8(v, F & FlagC); break;
            case 4: And8(v); break;
            case 5: Xor8(v); break;
            case 6: Or8(v); break;
            default: Cp8(v); break;
        }
    }

    private byte Inc8(byte v)
    {
        byte r = (byte)(v + 1);
        F = (byte)((F & FlagC) | Sz53[r] | ((r & 0x0F) == 0 ? FlagH : 0) | (r == 0x80 ? FlagP : 0));
        return r;
    }

    private byte Dec8(byte v)
    {
        byte r = (byte)(v - 1);
        F = (byte)((F & FlagC) | FlagN | Sz53[r] | ((r & 0x0F) == 0x0F ? FlagH : 0) | (r == 0x7F ? FlagP : 0));
        return r;
    }

    private ushort Add16(ushort a, ushort b)
    {
        int r = a + b;
        F = (byte)((F & (FlagS | FlagZ | FlagP)) | ((r >> 8) & (FlagY | FlagX)) | (((a ^ b ^ r) >> 8) & FlagH) | ((r >> 16) & FlagC));
        WZ = (ushort)(a + 1);
        return (ushort)r;
    }

    private void Adc16(ushort b)
    {
        int a = HL;
        int r = a + b + (F & FlagC);
        F = (byte)(((r >> 8) & (FlagS | FlagY | FlagX)) | ((r & 0xFFFF) == 0 ? FlagZ : 0) | (((a ^ b ^ r) >> 8) & FlagH)
                   | ((((a ^ ~b) & (a ^ r)) & 0x8000) >> 13) | ((r >> 16) & FlagC));
        WZ = (ushort)(a + 1);
        HL = (ushort)r;
    }

    private void Sbc16(ushort b)
    {
        int a = HL;
        int r = a - b - (F & FlagC);
        F = (byte)(((r >> 8) & (FlagS | FlagY | FlagX)) | ((r & 0xFFFF) == 0 ? FlagZ : 0) | (((a ^ b ^ r) >> 8) & FlagH)
                   | ((((a ^ b) & (a ^ r)) & 0x8000) >> 13) | FlagN | ((r >> 16) & FlagC));
        WZ = (ushort)(a + 1);
        HL = (ushort)r;
    }

    private void Daa()
    {
        int a = A, corr = 0, carry = F & FlagC;
        if ((F & FlagH) != 0 || (a & 0x0F) > 9) corr |= 0x06;
        if (carry != 0 || a > 0x99) { corr |= 0x60; carry = FlagC; }
        int r = (F & FlagN) != 0 ? a - corr : a + corr;
        A = (byte)r;
        F = (byte)((F & FlagN) | carry | Sz53P[A] | ((a ^ A) & FlagH));
    }

    /// <summary>CB rotate/shift 0..7 = RLC RRC RL RR SLA SRA SLL SRL.</summary>
    private byte Shift(int op, byte v)
    {
        int c, r;
        switch (op)
        {
            case 0: c = v >> 7; r = (v << 1) | c; break;
            case 1: c = v & 1; r = (v >> 1) | (c << 7); break;
            case 2: c = v >> 7; r = (v << 1) | (F & FlagC); break;
            case 3: c = v & 1; r = (v >> 1) | ((F & FlagC) << 7); break;
            case 4: c = v >> 7; r = v << 1; break;
            case 5: c = v & 1; r = (v >> 1) | (v & 0x80); break;
            case 6: c = v >> 7; r = (v << 1) | 1; break;
            default: c = v & 1; r = v >> 1; break;
        }
        byte res = (byte)r;
        F = (byte)(Sz53P[res] | c);
        return res;
    }

    /// <summary>BIT n: X/Y come from <paramref name="xy"/> (the value for registers, WZ/address high byte for memory).</summary>
    private void Bit(int n, byte v, byte xy)
    {
        int set = v & (1 << n);
        F = (byte)((F & FlagC) | FlagH | (xy & (FlagY | FlagX)) | (set == 0 ? FlagZ | FlagP : 0) | (set & FlagS));
    }
}
