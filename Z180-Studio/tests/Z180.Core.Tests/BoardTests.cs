using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>SC126 model: Z180 on-chip peripherals, MMU, wait states, SC717 PIO and SC718 CTC.</summary>
public class BoardTests
{
    private readonly Sc126Board _board = new();

    /// <summary>Puts a program into the SCM flash at physical 0 and resets.</summary>
    private void Boot(params byte[] code)
    {
        code.CopyTo(_board.Flash(BootRom.Scm), 0);
        _board.Reset();
    }

    // common start: internal I/O to C0h, phi = XTAL (CCR bit 7), no memory/IO extra waits, SP = FF00h
    private static readonly byte[] Init =
    {
        0x3E, 0xC0, 0xED, 0x39, 0x3F,   // LD A,C0h ; OUT0 (3Fh),A   ICR
        0x3E, 0x80, 0xED, 0x39, 0xDF,   // LD A,80h ; OUT0 (DFh),A   CCR: phi = 18.432 MHz
        0x3E, 0x00, 0xED, 0x39, 0xF2,   // LD A,00h ; OUT0 (F2h),A   DCNTL: 0 memory waits, 1 I/O wait
        0x3E, 0x00, 0xED, 0x39, 0xF6,   // LD A,00h ; OUT0 (F6h),A   RCR: refresh off
        0x3E, 0x80, 0xED, 0x39, 0xF8,   // LD A,80h ; OUT0 (F8h),A   CBR = 80h
        0xED, 0x39, 0xFA,               //            OUT0 (FAh),A   CBAR = 80h: 8000h-FFFFh -> RAM 88000h
        0x31, 0x00, 0xFF,               // LD SP,FF00h
    };

    private static byte[] Program(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    [Fact]
    public void Reset_runs_at_half_xtal_with_maximum_wait_states()
    {
        Boot(0x00, 0x00, 0x00, 0x00);
        Assert.Equal(9.216e6, _board.Chip.PhiHz);
        _board.Chip.Rcr = 0;   // without refresh
        int s = _board.Step();
        Assert.Equal(3 + 3, s);   // NOP 3 states + 3 memory waits (DCNTL reset F0h)
        Assert.Equal(6 * 4, _board.Chip.TimeUnits);   // 1/(2 XTAL) units: 4 per state at phi = XTAL/2
    }

    [Fact]
    public void Init_sets_clock_waits_and_io_base()
    {
        Boot(Program(Init, new byte[] { 0x00, 0x76 }));
        _board.RunUntil(() => _board.Chip.Cpu.Halted, 0.01);
        Assert.Equal(18.432e6, _board.Chip.PhiHz);
        Assert.Equal(0xC0, _board.Chip.InternalBase);
        long before = _board.Chip.States;
        _board.Chip.Cpu.Halted = false;
        _board.Chip.Cpu.PC = (ushort)(Init.Length);
        Assert.Equal(3, _board.Step());   // NOP without waits
    }

    [Fact]
    public void Mmu_maps_bank_and_common_areas()
    {
        var chip = _board.Chip;
        _board.Reset();
        Assert.Equal(0x0F123, chip.Translate(0xF123));   // reset: identity
        chip.WriteInternal(0x3A, 0x84);   // CBAR: common 1 from 8000h, bank from 4000h
        chip.WriteInternal(0x39, 0x10);   // BBR
        chip.WriteInternal(0x38, 0x80);   // CBR
        Assert.Equal(0x01234, chip.Translate(0x1234));        // common 0
        Assert.Equal(0x14000, chip.Translate(0x4000));        // bank: + BBR * 4K
        Assert.Equal(0x88000, chip.Translate(0x8000));        // common 1: + CBR * 4K
        Assert.Equal(0x8FFFF, chip.Translate(0xFFFF));
    }

    [Fact]
    public void Asci1_sends_at_115200_baud()
    {
        var sent = new List<(byte, double)>();
        _board.Chip.Asci1.Transmitted += b => sent.Add((b, _board.Chip.Seconds));
        Boot(Program(Init, new byte[]
        {
            0x3E, 0x64, 0xED, 0x39, 0xC1,   // CNTLA1: RE TE 8N1
            0x3E, 0x00, 0xED, 0x39, 0xC3,   // CNTLB1: phi/160 = 115200
            0x3E, 0x41, 0xED, 0x39, 0xC7,   // TDR1 = 'A'
            0xED, 0x38, 0xC5,               // wait: IN0 A,(STAT1)
            0xE6, 0x02,                     // AND TDRE
            0x28, 0xF9,                     // JR Z,wait
            0x3E, 0x42, 0xED, 0x39, 0xC7,   // TDR1 = 'B'
            0x76,
        }));
        _board.RunFor(0.001);
        Assert.Equal(new byte[] { 0x41, 0x42 }, sent.Select(s => s.Item1).ToArray());
        double charTime = sent[1].Item2 - sent[0].Item2;
        Assert.InRange(charTime, 86.0e-6, 88.0e-6);   // 10 bits at 115200 = 86.8 us
    }

    [Fact]
    public void Ctc_timer_interrupts_in_mode_2_once_per_millisecond()
    {
        // vector table at 0100h: CTC channel 0 (vector 00h) -> ISR at 0200h
        var code = new byte[0x300];
        Program(Init, new byte[]
        {
            0x3E, 0x01, 0xED, 0x47,         // LD A,01h ; LD I,A
            0xED, 0x5E,                     // IM 2
            0x3E, 0x00, 0xD3, 0x88,         // CTC vector 00h
            0x3E, 0xA5, 0xD3, 0x88,         // ch0: interrupt, timer, /256, TC follows, control
            0x3E, 0x48, 0xD3, 0x88,         // TC = 72 -> 256 * 72 / 18.432 MHz = 1 ms
            0xFB,                           // EI
            0x18, 0xFE,                     // JR $
        }).CopyTo(code, 0);
        code[0x100] = 0x00; code[0x101] = 0x02;
        new byte[]
        {
            0x2A, 0x00, 0x90,               // LD HL,(9000h)
            0x23,                           // INC HL
            0x22, 0x00, 0x90,               // LD (9000h),HL
            0xFB,                           // EI
            0xED, 0x4D,                     // RETI
        }.CopyTo(code, 0x200);
        Boot(code);
        _board.RunFor(0.1005);
        int count = _board.ReadMemory(_board.Chip.Translate(0x9000)) | _board.ReadMemory(_board.Chip.Translate(0x9001)) << 8;
        Assert.InRange(count, 99, 101);
        Assert.Equal(count, _board.Ctc.Channels[0].ZeroCounts);
    }

    [Fact]
    public void Prt0_interrupt_uses_il_vector()
    {
        var code = new byte[0x300];
        Program(Init, new byte[]
        {
            0x3E, 0x01, 0xED, 0x47,         // I = 01h
            0x3E, 0x40, 0xED, 0x39, 0xF3,   // IL = 40h -> PRT0 vector at 0144h
            0x3E, 0x99, 0xED, 0x39, 0xCE,   // RLDR0L
            0xED, 0x39, 0xCC,               // TMDR0L (counter starts at FFFFh after reset)
            0x3E, 0x03, 0xED, 0x39, 0xCF,   // RLDR0H = 0399h -> (921+1) * 20 states = 1.0004 ms
            0xED, 0x39, 0xCD,               // TMDR0H
            0x3E, 0x11, 0xED, 0x39, 0xD0,   // TCR: TIE0, TDE0
            0xFB, 0x18, 0xFE,               // EI ; JR $
        }).CopyTo(code, 0);
        code[0x144] = 0x00; code[0x145] = 0x02;
        new byte[]
        {
            0xED, 0x38, 0xD0,               // IN0 A,(TCR)
            0xED, 0x38, 0xCC,               // IN0 A,(TMDR0L): clears TIF0
            0x2A, 0x00, 0x90, 0x23, 0x22, 0x00, 0x90,
            0xFB, 0xC9,                     // EI ; RET
        }.CopyTo(code, 0x200);
        Boot(code);
        _board.RunFor(0.0505);
        int count = _board.ReadMemory(_board.Chip.Translate(0x9000)) | _board.ReadMemory(_board.Chip.Translate(0x9001)) << 8;
        Assert.InRange(count, 49, 51);
    }

    [Fact]
    public void Pio_outputs_inputs_and_bit_mode_interrupt()
    {
        var pio = _board.Pio;
        _board.Reset();
        pio.SetInputs(1, 0x30);
        _board.WriteIo(0x6A, 0x0F);          // A: mode 0 (output)
        _board.WriteIo(0x68, 0x5A);
        Assert.Equal(0x5A, pio.A.PinLevels);

        _board.WriteIo(0x6B, 0xCF);          // B: mode 3
        _board.WriteIo(0x6B, 0xF0);          // bits 7..4 inputs, 3..0 outputs
        _board.WriteIo(0x6B, 0x20);          // vector 20h
        _board.WriteIo(0x6B, 0xB7);          // int enable, OR, active high, mask follows
        _board.WriteIo(0x6B, 0x7F);          // monitor bit 7 only
        _board.WriteIo(0x69, 0x05);
        Assert.Equal(0x35, _board.ReadIo(0x69));
        Assert.False(pio.B.Interrupt.Pending);
        pio.SetInputs(1, 0x80);
        Assert.True(pio.B.Interrupt.Pending);
        Assert.Equal(0x85, pio.B.PinLevels);
    }

    [Fact]
    public void Daisy_chain_serves_ctc_before_pio_and_reti_ends_service()
    {
        _board.Reset();
        _board.WriteIo(0x88, 0x40);              // CTC vector 40h
        _board.Ctc.Channels[2].Interrupt.Pending = true;
        _board.Pio.B.Vector = 0x20;
        _board.Pio.B.Interrupt.Pending = true;
        var cpu = _board.Chip.Cpu;
        Assert.Equal(0x44, cpu.Int0Vector!());   // channel 2: base + 2*2
        Assert.Equal(0xFF, cpu.Int0Vector!());   // PIO blocked while CTC in service
        _board.Ctc.Channels[2].Interrupt.InService = false;
        Assert.Equal(0x20, cpu.Int0Vector!());
    }
}
