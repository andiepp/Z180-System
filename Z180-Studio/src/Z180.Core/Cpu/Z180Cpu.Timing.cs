namespace Z180.Core.Cpu;

/// <summary>
/// Z180 clock states per instruction (Z8018x user manual UM005004, instruction summary), without
/// wait states. Conditional instructions use the "not taken" value here; the executor adds the rest.
/// </summary>
public sealed partial class Z180Cpu
{
    private static readonly byte[] MainT = new byte[256];
    private static readonly byte[] IdxT = new byte[256];
    private static readonly byte[] CbT = new byte[256];
    private static readonly byte[] EdT = new byte[256];

    /// <summary>DD/FD opcodes the Z180 defines (all others TRAP).</summary>
    private static readonly bool[] IdxValid = new bool[256];

    // extra states when a condition is true / a block instruction repeats
    private const int JrTakenExtra = 2;     // JR cc 6 -> 8
    private const int JpTakenExtra = 3;     // JP cc 6 -> 9
    private const int CallTakenExtra = 10;  // CALL cc 6 -> 16
    private const int RetTakenExtra = 5;    // RET cc 5 -> 10
    private const int DjnzTakenExtra = 2;   // DJNZ 7 -> 9
    private const int RepeatExtra = 2;      // LDIR etc. 12 -> 14, OTIMR 14 -> 16

    /// <summary>Clock states of one CPU model; conditional and repeating instructions add the "taken" values.</summary>
    private sealed class Timing
    {
        public required byte[] Main, Idx, Cb, Ed;
        public required int CbIdxBit, CbIdxOther, JrTaken, JpTaken, CallTaken, RetTaken, DjnzTaken, Repeat, HaltIdle;
    }

    private static Timing Z180Timing = null!, Z80Timing = null!;

    private static void BuildTimingTables()
    {
        BuildZ180Tables();
        Z180Timing = new Timing
        {
            Main = MainT, Idx = IdxT, Cb = CbT, Ed = EdT,
            CbIdxBit = 15, CbIdxOther = 19,
            JrTaken = JrTakenExtra, JpTaken = JpTakenExtra, CallTaken = CallTakenExtra, RetTaken = RetTakenExtra,
            DjnzTaken = DjnzTakenExtra, Repeat = RepeatExtra, HaltIdle = 3,
        };
        Z80Timing = BuildZ80Timing();
    }

    /// <summary>
    /// Zilog Z80 T-states (UM0080, instruction summary). Not-taken values in the tables: JR cc 7/12,
    /// DJNZ 8/13, JP cc 10/10, CALL cc 10/17, RET cc 5/11, block repeats 16/21.
    /// </summary>
    private static Timing BuildZ80Timing()
    {
        byte[] main =
        [
            //0  1  2  3  4  5  6  7  8  9  A  B  C  D  E  F
             4,10, 7, 6, 4, 4, 7, 4, 4,11, 7, 6, 4, 4, 7, 4,   // 0x
             8,10, 7, 6, 4, 4, 7, 4,12,11, 7, 6, 4, 4, 7, 4,   // 1x
             7,10,16, 6, 4, 4, 7, 4, 7,11,16, 6, 4, 4, 7, 4,   // 2x
             7,10,13, 6,11,11,10, 4, 7,11,13, 6, 4, 4, 7, 4,   // 3x
             4, 4, 4, 4, 4, 4, 7, 4, 4, 4, 4, 4, 4, 4, 7, 4,   // 4x
             4, 4, 4, 4, 4, 4, 7, 4, 4, 4, 4, 4, 4, 4, 7, 4,   // 5x
             4, 4, 4, 4, 4, 4, 7, 4, 4, 4, 4, 4, 4, 4, 7, 4,   // 6x
             7, 7, 7, 7, 7, 7, 4, 7, 4, 4, 4, 4, 4, 4, 7, 4,   // 7x
             4, 4, 4, 4, 4, 4, 7, 4, 4, 4, 4, 4, 4, 4, 7, 4,   // 8x
             4, 4, 4, 4, 4, 4, 7, 4, 4, 4, 4, 4, 4, 4, 7, 4,   // 9x
             4, 4, 4, 4, 4, 4, 7, 4, 4, 4, 4, 4, 4, 4, 7, 4,   // Ax
             4, 4, 4, 4, 4, 4, 7, 4, 4, 4, 4, 4, 4, 4, 7, 4,   // Bx
             5,10,10,10,10,11, 7,11, 5,10,10, 0,10,17, 7,11,   // Cx
             5,10,10,11,10,11, 7,11, 5, 4,10,11,10, 0, 7,11,   // Dx
             5,10,10,19,10,11, 7,11, 5, 4,10, 4,10, 0, 7,11,   // Ex
             5,10,10, 4,10,11, 7,11, 5, 6,10, 4,10, 0, 7,11,   // Fx
        ];
        var idx = new byte[256];
        for (int op = 0; op < 256; op++) idx[op] = (byte)(main[op] + 4);   // prefix + base (also IXH/IXL forms)
        foreach (int op in new[] { 0x09, 0x19, 0x29, 0x39 }) idx[op] = 15;
        idx[0x21] = 14; idx[0x22] = 20; idx[0x23] = 10; idx[0x2A] = 20; idx[0x2B] = 10;
        idx[0x34] = 23; idx[0x35] = 23; idx[0x36] = 19;
        foreach (int op in new[] { 0x46, 0x4E, 0x56, 0x5E, 0x66, 0x6E, 0x7E }) idx[op] = 19;
        foreach (int op in new[] { 0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x77 }) idx[op] = 19;
        for (int op = 0x86; op <= 0xBE; op += 8) idx[op] = 19;
        idx[0xCB] = 0;
        idx[0xE1] = 14; idx[0xE3] = 23; idx[0xE5] = 15; idx[0xE9] = 8; idx[0xF9] = 10;

        var cb = new byte[256];
        for (int op = 0; op < 256; op++)
        {
            bool mem = (op & 7) == 6;
            bool bit = (op & 0xC0) == 0x40;
            cb[op] = (byte)(bit ? (mem ? 12 : 8) : (mem ? 15 : 8));
        }

        var ed = new byte[256];
        for (int op = 0; op < 256; op++) ed[op] = 8;   // undefined: two NOPs
        for (int y = 0; y < 8; y++)
        {
            ed[0x40 | y << 3] = 12;   // IN r,(C)
            ed[0x41 | y << 3] = 12;   // OUT (C),r
            ed[0x42 | y << 3] = 15;   // SBC/ADC HL,rr
            ed[0x43 | y << 3] = 20;   // LD (nn),rr / rr,(nn)
            ed[0x44 | y << 3] = 8;    // NEG
            ed[0x45 | y << 3] = 14;   // RETN/RETI
            ed[0x46 | y << 3] = 8;    // IM
        }
        ed[0x47] = 9; ed[0x4F] = 9; ed[0x57] = 9; ed[0x5F] = 9;   // LD I,A / R,A / A,I / A,R
        ed[0x67] = 18; ed[0x6F] = 18;                             // RRD, RLD
        foreach (int op in new[] { 0xA0, 0xA1, 0xA2, 0xA3, 0xA8, 0xA9, 0xAA, 0xAB,
                                   0xB0, 0xB1, 0xB2, 0xB3, 0xB8, 0xB9, 0xBA, 0xBB }) ed[op] = 16;

        return new Timing
        {
            Main = main, Idx = idx, Cb = cb, Ed = ed,
            CbIdxBit = 20, CbIdxOther = 23,
            JrTaken = 5, JpTaken = 0, CallTaken = 7, RetTaken = 6, DjnzTaken = 5, Repeat = 5, HaltIdle = 4,
        };
    }

    private static void BuildZ180Tables()
    {
        // ---- main page --------------------------------------------------------------------
        for (int op = 0; op < 256; op++)
        {
            int x = op >> 6, y = (op >> 3) & 7, z = op & 7;
            int t = 4;
            switch (x)
            {
                case 0:
                    t = z switch
                    {
                        0 => y switch { 0 => 3, 1 => 4, 2 => 7, 3 => 8, _ => 6 },          // NOP, EX AF, DJNZ (not taken), JR, JR cc
                        1 => (y & 1) == 0 ? 9 : 7,                                          // LD rr,nn / ADD HL,rr
                        2 => y switch { 0 or 2 => 7, 1 or 3 => 6, 4 => 16, 5 => 15, 6 => 13, _ => 12 },
                        3 => 4,                                                             // INC/DEC rr
                        4 or 5 => y == 6 ? 10 : 4,                                          // INC/DEC r / (HL)
                        6 => y == 6 ? 9 : 6,                                                // LD r,n / (HL),n
                        _ => y switch { 4 => 4, _ => 3 },                                   // RLCA..CCF, DAA 4
                    };
                    break;
                case 1:
                    t = op == 0x76 ? 3 : (z == 6 ? 6 : (y == 6 ? 7 : 4));
                    break;
                case 2:
                    t = z == 6 ? 6 : 4;
                    break;
                case 3:
                    t = z switch
                    {
                        0 => 5,                                                             // RET cc (not taken)
                        1 => y switch { 1 => 9, 3 => 3, 5 => 3, 7 => 4, _ => 9 },          // POP, RET, EXX, JP (HL), LD SP,HL
                        2 => 6,                                                             // JP cc (not taken)
                        3 => y switch { 0 => 9, 2 => 10, 3 => 9, 4 => 16, 5 => 3, _ => 3 }, // JP, OUT (n),A, IN A,(n), EX (SP),HL, EX DE,HL, DI/EI
                        4 => 6,                                                             // CALL cc (not taken)
                        5 => y == 1 ? 16 : 11,                                              // CALL / PUSH
                        6 => 6,                                                             // ALU n
                        _ => 11,                                                            // RST
                    };
                    break;
            }
            MainT[op] = (byte)t;
        }
        MainT[0xE9] = 3;   // JP (HL)
        MainT[0xD9] = 3;   // EXX
        MainT[0xF9] = 4;   // LD SP,HL
        MainT[0xC9] = 9;   // RET

        // ---- DD/FD page (Z180 defined set) ------------------------------------------------
        void Idx(int op, int t) { IdxT[op] = (byte)t; IdxValid[op] = true; }
        foreach (int op in new[] { 0x09, 0x19, 0x29, 0x39 }) Idx(op, 10);
        Idx(0x21, 12); Idx(0x22, 19); Idx(0x23, 7); Idx(0x2A, 18); Idx(0x2B, 7);
        Idx(0x34, 18); Idx(0x35, 18); Idx(0x36, 15);
        foreach (int op in new[] { 0x46, 0x4E, 0x56, 0x5E, 0x66, 0x6E, 0x7E }) Idx(op, 14);
        foreach (int op in new[] { 0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x77 }) Idx(op, 15);
        for (int op = 0x86; op <= 0xBE; op += 8) Idx(op, 14);
        Idx(0xCB, 0);   // DDCB: timing from CbIdx
        Idx(0xE1, 12); Idx(0xE3, 19); Idx(0xE5, 14); Idx(0xE9, 6); Idx(0xF9, 7);
        // undocumented forms (Z80 model only): prefix + base timing
        for (int op = 0; op < 256; op++)
            if (!IdxValid[op]) IdxT[op] = (byte)(MainT[op] + 3);

        // ---- CB page ----------------------------------------------------------------------
        for (int op = 0; op < 256; op++)
        {
            bool mem = (op & 7) == 6;
            bool bit = (op & 0xC0) == 0x40;
            CbT[op] = (byte)(bit ? (mem ? 9 : 6) : (mem ? 13 : 7));
        }

        // ---- ED page ----------------------------------------------------------------------
        for (int op = 0; op < 256; op++) EdT[op] = 6;   // undefined on Z80: 2-byte NOP
        for (int y = 0; y < 8; y++)
        {
            EdT[y << 3 | 0x00] = 12;   // IN0 r,(n)
            EdT[y << 3 | 0x01] = 13;   // OUT0 (n),r
            EdT[y << 3 | 0x04] = y == 6 ? (byte)10 : (byte)7;   // TST r / TST (HL)
            EdT[0x40 | y << 3] = 9;    // IN r,(C)
            EdT[0x41 | y << 3] = 10;   // OUT (C),r
        }
        foreach (int op in new[] { 0x42, 0x52, 0x62, 0x72, 0x4A, 0x5A, 0x6A, 0x7A }) EdT[op] = 10;
        foreach (int op in new[] { 0x43, 0x53, 0x63, 0x73 }) EdT[op] = 19;
        foreach (int op in new[] { 0x4B, 0x5B, 0x6B, 0x7B }) EdT[op] = 18;
        foreach (int op in new[] { 0x4C, 0x5C, 0x6C, 0x7C }) EdT[op] = 17;   // MLT
        EdT[0x44] = 6; EdT[0x45] = 12; EdT[0x4D] = 12;
        EdT[0x46] = 6; EdT[0x56] = 6; EdT[0x5E] = 6;
        EdT[0x47] = 6; EdT[0x4F] = 6; EdT[0x57] = 6; EdT[0x5F] = 6;
        EdT[0x64] = 9; EdT[0x74] = 12;   // TST n, TSTIO n
        EdT[0x67] = 16; EdT[0x6F] = 16;  // RRD, RLD
        EdT[0x76] = 8;                   // SLP
        foreach (int op in new[] { 0x83, 0x8B, 0x93, 0x9B }) EdT[op] = 14;   // OTIM, OTDM, OTIMR, OTDMR
        foreach (int op in new[] { 0xA0, 0xA1, 0xA2, 0xA3, 0xA8, 0xA9, 0xAA, 0xAB,
                                   0xB0, 0xB1, 0xB2, 0xB3, 0xB8, 0xB9, 0xBA, 0xBB }) EdT[op] = 12;
    }

    /// <summary>DDCB/FDCB states: BIT 15, others 19.</summary>
    private static int CbIdxT(int op) => (op & 0xC0) == 0x40 ? 15 : 19;

    /// <summary>ED opcodes the Z180 defines (all others TRAP).</summary>
    private static bool EdValidZ180(int op)
    {
        if (op < 0x40)
        {
            int z = op & 7, y = op >> 3;
            return z switch
            {
                0 => true,          // IN0 r,(n) incl. ED 30 (flags only)
                1 => y != 6,        // OUT0 (n),r
                4 => true,          // TST r / TST (HL)
                _ => false,
            };
        }
        if (op < 0x80)
        {
            int z = op & 7, y = (op >> 3) & 7;
            return z switch
            {
                0 => true,                              // IN r,(C), ED 70 = flags only
                1 => y != 6,                            // OUT (C),r
                2 or 3 => true,                         // SBC/ADC HL, LD (nn),rr / rr,(nn)
                4 => y switch { 0 or 1 or 3 or 4 or 5 or 6 or 7 => true, _ => false },   // NEG, MLT, TST n, TSTIO
                5 => y is 0 or 1,                       // RETN, RETI
                6 => y is 0 or 2 or 3 or 6,             // IM 0, IM 1, IM 2, SLP (76)
                _ => y != 6 && y != 7,                  // LD I,A / R,A / A,I / A,R / RRD / RLD
            };
        }
        return op switch
        {
            0x83 or 0x8B or 0x93 or 0x9B => true,
            0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA8 or 0xA9 or 0xAA or 0xAB => true,
            0xB0 or 0xB1 or 0xB2 or 0xB3 or 0xB8 or 0xB9 or 0xBA or 0xBB => true,
            _ => false,
        };
    }
}
