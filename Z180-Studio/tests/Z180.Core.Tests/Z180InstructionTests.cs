using Z180.Core.Cpu;
using static Z180.Core.Cpu.Z180Cpu;

namespace Z180.Core.Tests;

/// <summary>Z180 additions, TRAP, timing and interrupts (behaviour from the Z8018x user manual UM005004).</summary>
public class Z180InstructionTests
{
    private readonly TestBus _bus = new();
    private readonly Z180Cpu _cpu;

    public Z180InstructionTests()
    {
        _cpu = new Z180Cpu(_bus) { PC = 0x8000, SP = 0xF000, F = 0 };
    }

    /// <summary>Measured on the board's Z8S180: instructions never change F bits 5 and 3; POP AF loads them.</summary>
    [Fact]
    public void Undocumented_flag_bits_are_only_loaded_by_pop_af_and_ex_af()
    {
        Load(0x3E, 0x28, 0xC6, 0x00,          // LD A,28h ; ADD A,0     F stays 00h (Z80: 28h)
             0x01, 0xFF, 0x00, 0xC5, 0xF1,    // AF = 00FFh via POP AF
             0xAF,                            // XOR A                  F = 6Ch (Z80: 44h)
             0x08);                           // EX AF,AF'
        _cpu.Step(); _cpu.Step();
        Assert.Equal(0x00, _cpu.F);
        for (int i = 0; i < 3; i++) _cpu.Step();
        Assert.Equal(0xFF, _cpu.F);
        _cpu.Step();
        Assert.Equal(0x6C, _cpu.F);
        _cpu.AF_ = 0x0028;
        _cpu.Step();
        Assert.Equal(0x28, _cpu.F);
    }

    private void Load(params byte[] code) => _bus.Load(0x8000, code);

    private int Step() => _cpu.Step();

    // ---- MLT, TST, TSTIO ----------------------------------------------------------------------

    [Theory]
    [InlineData(0x4C, 0x1234, 0x03A8)]   // MLT BC
    [InlineData(0x5C, 0xFFFF, 0xFE01)]   // MLT DE
    [InlineData(0x6C, 0x0007, 0x0000)]   // MLT HL
    [InlineData(0x7C, 0x2010, 0x0200)]   // MLT SP
    public void Mlt_multiplies_high_by_low_byte(byte op, int value, int expected)
    {
        Load(0xED, op);
        switch (op)
        {
            case 0x4C: _cpu.BC = (ushort)value; break;
            case 0x5C: _cpu.DE = (ushort)value; break;
            case 0x6C: _cpu.HL = (ushort)value; break;
            default: _cpu.SP = (ushort)value; break;
        }
        _cpu.F = 0xA5;
        Assert.Equal(17, Step());
        int result = op switch { 0x4C => _cpu.BC, 0x5C => _cpu.DE, 0x6C => _cpu.HL, _ => _cpu.SP };
        Assert.Equal(expected, result);
        Assert.Equal(0xA5, _cpu.F);   // no flags changed
    }

    [Fact]
    public void Tst_register_sets_flags_without_changing_a()
    {
        Load(0xED, 0x04);   // TST B
        _cpu.A = 0xF0; _cpu.B = 0x0F; _cpu.F = FlagC | FlagN;
        Assert.Equal(7, Step());
        Assert.Equal(0xF0, _cpu.A);
        Assert.Equal(FlagZ | FlagH | FlagP, _cpu.F);
    }

    [Fact]
    public void Tst_immediate_and_memory()
    {
        Load(0xED, 0x64, 0x81, 0xED, 0x34);   // TST 81h ; TST (HL)
        _cpu.A = 0xC1; _cpu.HL = 0x9000; _bus.Memory[0x9000] = 0x40;
        Assert.Equal(9, Step());
        Assert.Equal(FlagS | FlagH | FlagP, _cpu.F);   // 81h: sign, even parity
        Assert.Equal(10, Step());
        Assert.Equal(FlagH, _cpu.F);                   // 40h: odd parity
    }

    [Fact]
    public void Tstio_reads_port_c_with_upper_address_zero()
    {
        Load(0xED, 0x74, 0x0F);   // TSTIO 0Fh
        _cpu.B = 0x55; _cpu.C = 0xC4; _bus.Ports[0x00C4] = 0x10;
        Assert.Equal(12, Step());
        Assert.Equal(0x00C4, _bus.InPorts.Single());
        Assert.Equal(FlagZ | FlagH | FlagP, _cpu.F);
    }

    // ---- IN0, OUT0, OTIM ----------------------------------------------------------------------

    [Fact]
    public void In0_and_out0_use_upper_address_zero()
    {
        Load(0xED, 0x38, 0xF4,     // IN0 A,(F4h)
             0xED, 0x09, 0xC5,     // OUT0 (C5h),C
             0xED, 0x30, 0xF4);    // IN0 (F4h): flags only
        _cpu.A = 0x12; _cpu.C = 0x77; _cpu.F = FlagC;
        _bus.Ports[0x00F4] = 0x80;
        Assert.Equal(12, Step());
        Assert.Equal(0x80, _cpu.A);
        Assert.Equal(FlagS | FlagC, _cpu.F);
        Assert.Equal(13, Step());
        Assert.Equal((0x00C5, 0x77), (_bus.Outputs[0].Port, _bus.Outputs[0].Value));
        _bus.Ports[0x00F4] = 0x00;
        Step();
        Assert.Equal(0x80, _cpu.A);
        Assert.Equal(FlagZ | FlagP | FlagC, _cpu.F);
    }

    [Fact]
    public void Otimr_outputs_a_block_to_incrementing_ports()
    {
        Load(0xED, 0x93);   // OTIMR
        _cpu.HL = 0x9000; _cpu.B = 3; _cpu.C = 0x40;
        _bus.Load(0x9000, 0x11, 0x22, 0x83);
        Assert.Equal(16, Step());
        Assert.Equal(0x8000, _cpu.PC);   // repeats
        Assert.Equal(16, Step());
        Assert.Equal(14, Step());
        Assert.Equal(0x8002, _cpu.PC);
        Assert.Equal(new (ushort, byte)[] { (0x40, 0x11), (0x41, 0x22), (0x42, 0x83) }, _bus.Outputs.ToArray());
        Assert.Equal(0x9003, _cpu.HL);
        Assert.Equal(0x43, _cpu.C);
        Assert.Equal(0, _cpu.B);
        Assert.Equal(FlagZ | FlagP | FlagN, _cpu.F);   // manual: S=0 Z=1 H=0 P=1, N = MSB of data, C=0
    }

    [Fact]
    public void Otdm_decrements_and_sets_flags_from_b()
    {
        Load(0xED, 0x8B);   // OTDM
        _cpu.HL = 0x9001; _cpu.B = 2; _cpu.C = 0x50;
        _bus.Memory[0x9001] = 0x05;
        Assert.Equal(14, Step());
        Assert.Equal((0x0050, 0x05), (_bus.Outputs[0].Port, _bus.Outputs[0].Value));
        Assert.Equal(0x9000, _cpu.HL);
        Assert.Equal(0x4F, _cpu.C);
        Assert.Equal(1, _cpu.B);
        Assert.Equal(0, _cpu.F & (FlagZ | FlagN));
    }

    // ---- TRAP ---------------------------------------------------------------------------------

    [Theory]
    [InlineData(new byte[] { 0xED, 0x54 }, false)]              // undefined ED opcode
    [InlineData(new byte[] { 0xED, 0x71 }, false)]              // OUT (C),0
    [InlineData(new byte[] { 0xDD, 0x24 }, false)]              // INC IXH
    [InlineData(new byte[] { 0xFD, 0x7D }, false)]              // LD A,IYL
    [InlineData(new byte[] { 0xDD, 0xEB }, false)]              // EX DE,HL with prefix
    [InlineData(new byte[] { 0xCB, 0x30 }, false)]              // SLL B
    [InlineData(new byte[] { 0xDD, 0xCB, 0x05, 0x36 }, true)]   // SLL (IX+5)
    [InlineData(new byte[] { 0xFD, 0xCB, 0x05, 0x00 }, true)]   // RLC (IY+5),B
    public void Undefined_opcode_traps_to_0000(byte[] code, bool ufo)
    {
        Load(code);
        _cpu.Itc = ItcIte0;
        Step();
        Assert.Equal(0x0000, _cpu.PC);
        Assert.Equal(ItcTrap | (ufo ? ItcUfo : 0) | ItcIte0, _cpu.Itc);
        ushort stacked = (ushort)(_bus.Memory[_cpu.SP] | _bus.Memory[_cpu.SP + 1] << 8);
        Assert.Equal(0x8000, stacked - (ufo ? 2 : 1));   // manual: start = stacked PC - 1 (UFO 0) or - 2 (UFO 1)
    }

    [Fact]
    public void Z80_model_executes_undocumented_opcodes()
    {
        var cpu = new Z180Cpu(_bus, CpuModel.Z80) { PC = 0x8000, SP = 0xF000 };
        Load(0xDD, 0x24, 0xED, 0x54, 0xCB, 0x30);   // INC IXH ; NEG mirror ; SLL B
        cpu.IX = 0x12FF; cpu.A = 1; cpu.B = 0x40;
        cpu.Step(); cpu.Step(); cpu.Step();
        Assert.Equal(0x13FF, cpu.IX);
        Assert.Equal(0xFF, cpu.A);
        Assert.Equal(0x81, cpu.B);
        Assert.Equal(0x8006, cpu.PC);
    }

    [Fact]
    public void Itc_trap_bit_can_be_cleared_but_not_set_and_ufo_is_read_only()
    {
        _cpu.Itc = ItcTrap | ItcUfo | ItcIte0;
        _cpu.WriteItc(0x87);   // writing 1 keeps TRAP
        Assert.Equal(ItcTrap | ItcUfo | 0x07, _cpu.Itc);
        _cpu.WriteItc(0x00);   // writing 0 clears it
        Assert.Equal(ItcUfo, _cpu.Itc);
        _cpu.WriteItc(0xC1);
        Assert.Equal(ItcUfo | ItcIte0, _cpu.Itc);
    }

    [Fact]
    public void Indexed_cb_with_memory_operand_is_defined()
    {
        Load(0xDD, 0xCB, 0xFE, 0x06,   // RLC (IX-2)
             0xFD, 0xCB, 0x01, 0x46);  // BIT 0,(IY+1)
        _cpu.IX = 0x9002; _cpu.IY = 0x9000; _bus.Memory[0x9000] = 0x81; _bus.Memory[0x9001] = 0x00;
        Assert.Equal(19, Step());
        Assert.Equal(0x03, _bus.Memory[0x9000]);
        Assert.Equal(15, Step());
        Assert.NotEqual(0, _cpu.F & FlagZ);
    }

    // ---- timing -------------------------------------------------------------------------------

    [Theory]
    [InlineData(new byte[] { 0x00 }, 3)]                    // NOP
    [InlineData(new byte[] { 0x41 }, 4)]                    // LD B,C
    [InlineData(new byte[] { 0x7E }, 6)]                    // LD A,(HL)
    [InlineData(new byte[] { 0x77 }, 7)]                    // LD (HL),A
    [InlineData(new byte[] { 0x3A, 0x00, 0x90 }, 12)]       // LD A,(nn)
    [InlineData(new byte[] { 0x32, 0x00, 0x90 }, 13)]       // LD (nn),A
    [InlineData(new byte[] { 0x2A, 0x00, 0x90 }, 15)]       // LD HL,(nn)
    [InlineData(new byte[] { 0x22, 0x00, 0x90 }, 16)]       // LD (nn),HL
    [InlineData(new byte[] { 0x09 }, 7)]                    // ADD HL,BC
    [InlineData(new byte[] { 0x34 }, 10)]                   // INC (HL)
    [InlineData(new byte[] { 0xC5 }, 11)]                   // PUSH BC
    [InlineData(new byte[] { 0xC1 }, 9)]                    // POP BC
    [InlineData(new byte[] { 0xCD, 0x00, 0x90 }, 16)]       // CALL nn
    [InlineData(new byte[] { 0xC9 }, 9)]                    // RET
    [InlineData(new byte[] { 0xC3, 0x00, 0x90 }, 9)]        // JP nn
    [InlineData(new byte[] { 0x18, 0x00 }, 8)]              // JR
    [InlineData(new byte[] { 0x28, 0x00 }, 6)]              // JR Z (not taken, Z=0)
    [InlineData(new byte[] { 0x20, 0x00 }, 8)]              // JR NZ (taken)
    [InlineData(new byte[] { 0xC4, 0x00, 0x90 }, 16)]       // CALL NZ (taken)
    [InlineData(new byte[] { 0xCC, 0x00, 0x90 }, 6)]        // CALL Z (not taken)
    [InlineData(new byte[] { 0xC0 }, 10)]                   // RET NZ (taken)
    [InlineData(new byte[] { 0xC8 }, 5)]                    // RET Z (not taken)
    [InlineData(new byte[] { 0xE3 }, 16)]                   // EX (SP),HL
    [InlineData(new byte[] { 0xFF }, 11)]                   // RST 38h
    [InlineData(new byte[] { 0xD3, 0x0D }, 10)]             // OUT (n),A
    [InlineData(new byte[] { 0xDB, 0x0D }, 9)]              // IN A,(n)
    [InlineData(new byte[] { 0xCB, 0x00 }, 7)]              // RLC B
    [InlineData(new byte[] { 0xCB, 0x46 }, 9)]              // BIT 0,(HL)
    [InlineData(new byte[] { 0xCB, 0xC6 }, 13)]             // SET 0,(HL)
    [InlineData(new byte[] { 0xDD, 0x7E, 0x01 }, 14)]       // LD A,(IX+1)
    [InlineData(new byte[] { 0xDD, 0x36, 0x01, 0x05 }, 15)] // LD (IX+1),n
    [InlineData(new byte[] { 0xDD, 0x34, 0x01 }, 18)]       // INC (IX+1)
    [InlineData(new byte[] { 0xDD, 0xE5 }, 14)]             // PUSH IX
    [InlineData(new byte[] { 0xDD, 0xE9 }, 6)]              // JP (IX)
    [InlineData(new byte[] { 0xED, 0x78 }, 9)]              // IN A,(C)
    [InlineData(new byte[] { 0xED, 0x79 }, 10)]             // OUT (C),A
    [InlineData(new byte[] { 0xED, 0x42 }, 10)]             // SBC HL,BC
    [InlineData(new byte[] { 0xED, 0x4B, 0x00, 0x90 }, 18)] // LD BC,(nn)
    [InlineData(new byte[] { 0xED, 0x43, 0x00, 0x90 }, 19)] // LD (nn),BC
    [InlineData(new byte[] { 0xED, 0x44 }, 6)]              // NEG
    [InlineData(new byte[] { 0xED, 0x6F }, 16)]             // RLD
    [InlineData(new byte[] { 0xED, 0x56 }, 6)]              // IM 1
    [InlineData(new byte[] { 0xED, 0xA0 }, 12)]             // LDI
    [InlineData(new byte[] { 0x27 }, 4)]                    // DAA
    [InlineData(new byte[] { 0xEB }, 3)]                    // EX DE,HL
    [InlineData(new byte[] { 0xD9 }, 3)]                    // EXX
    [InlineData(new byte[] { 0x08 }, 4)]                    // EX AF,AF'
    public void Instruction_states_match_the_z180_manual(byte[] code, int states)
    {
        Load(code);
        _cpu.F = 0;   // Z clear: NZ taken, Z not taken
        _cpu.HL = 0x9000; _cpu.IX = 0x9000;
        Assert.Equal(states, Step());
    }

    [Fact]
    public void Repeating_block_and_djnz_states()
    {
        Load(0xED, 0xB0);   // LDIR, BC = 2
        _cpu.HL = 0x9000; _cpu.DE = 0xA000; _cpu.BC = 2;
        Assert.Equal(14, Step());
        Assert.Equal(12, Step());
        Assert.Equal(0x8002, _cpu.PC);

        _cpu.PC = 0x8010; _bus.Load(0x8010, 0x10, 0xFE);   // DJNZ $
        _cpu.B = 2;
        Assert.Equal(9, Step());
        Assert.Equal(7, Step());
        Assert.Equal(0x8012, _cpu.PC);
    }

    [Fact]
    public void R_counts_opcode_fetches_including_prefixes()
    {
        Load(0x00, 0xDD, 0x23, 0xED, 0x44, 0xDD, 0xCB, 0x00, 0x46);
        _cpu.R = 0x80;
        Step(); Step(); Step(); Step();
        Assert.Equal(0x87, _cpu.R);   // 1 + 2 + 2 + 2, bit 7 kept
    }

    // ---- interrupts ---------------------------------------------------------------------------

    [Fact]
    public void Internal_interrupt_uses_i_il_and_the_fixed_vector()
    {
        Load(0xFB, 0x00, 0x00);   // EI ; NOP ; NOP
        _bus.Memory[0x802E] = 0x34; _bus.Memory[0x802F] = 0x12;
        _cpu.I = 0x80; _cpu.IL = 0x20;
        int pending = 0x0E;       // ASCI0
        _cpu.InternalInterrupt = () => pending;
        Step();                   // EI
        Step();                   // no interrupt right after EI: NOP runs
        Assert.Equal(0x8002, _cpu.PC);
        Assert.Equal(19, Step()); // accepted
        Assert.Equal(0x1234, _cpu.PC);
        Assert.False(_cpu.IFF1);
        ushort stacked = (ushort)(_bus.Memory[_cpu.SP] | _bus.Memory[_cpu.SP + 1] << 8);
        Assert.Equal(0x8002, stacked);
    }

    [Fact]
    public void Int0_mode_1_and_mode_2_and_ite0_mask()
    {
        Load(0x00, 0x00, 0x00);
        _cpu.IFF1 = _cpu.IFF2 = true; _cpu.IM = 1; _cpu.Int0Request = true;
        _cpu.Itc = 0;             // ITE0 = 0 masks INT0
        Step();
        Assert.Equal(0x8001, _cpu.PC);
        _cpu.Itc = ItcIte0;
        Assert.Equal(13, Step());
        Assert.Equal(0x0038, _cpu.PC);

        _cpu.PC = 0x8000; _cpu.IFF1 = true; _cpu.IM = 2; _cpu.I = 0x90;
        _cpu.Int0Vector = () => 0x10;
        _bus.Memory[0x9010] = 0x00; _bus.Memory[0x9011] = 0xA0;
        Assert.Equal(19, Step());
        Assert.Equal(0xA000, _cpu.PC);
    }

    [Fact]
    public void Nmi_saves_iff1_and_retn_restores_it_reti_does_not()
    {
        Load(0x00);
        _bus.Load(0x0066, 0xED, 0x45);   // RETN
        _cpu.IFF1 = _cpu.IFF2 = true;
        _cpu.NmiRequest = true;
        Assert.Equal(11, Step());
        Assert.Equal(0x0066, _cpu.PC);
        Assert.False(_cpu.IFF1);
        Assert.True(_cpu.IFF2);
        Step();
        Assert.True(_cpu.IFF1);
        Assert.Equal(0x8000, _cpu.PC);

        _bus.Load(0x9000, 0xED, 0x4D);   // RETI
        _cpu.PC = 0x9000; _cpu.IFF1 = false; _cpu.IFF2 = true;
        _cpu.SP -= 2;
        Step();
        Assert.False(_cpu.IFF1);
    }

    [Fact]
    public void Halt_and_slp_wait_for_an_interrupt()
    {
        Load(0x76, 0x00, 0xED, 0x76, 0x00);   // HALT ; NOP ; SLP ; NOP
        _cpu.IM = 1;
        Step();
        Assert.True(_cpu.Halted);
        Assert.Equal(3, Step());
        Assert.Equal(0x8001, _cpu.PC);
        _cpu.IFF1 = true; _cpu.Int0Request = true;
        Step();
        Assert.False(_cpu.Halted);
        Assert.Equal(0x0038, _cpu.PC);
        _cpu.Int0Request = false;

        _cpu.PC = 0x8002;
        Assert.Equal(8, Step());
        Assert.True(_cpu.Sleeping);
        Step();
        Assert.Equal(0x8004, _cpu.PC);
        _cpu.NmiRequest = true;
        Step();
        Assert.False(_cpu.Sleeping);
        Assert.Equal(0x0066, _cpu.PC);
    }
}
