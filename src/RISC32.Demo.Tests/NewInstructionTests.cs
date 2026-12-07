using Risc32.Demo;

namespace RISC32.Demo.Tests;

[TestClass]
public class NewInstructionTests
{
    private const CpuFlags Z = CpuFlags.Zero, N = CpuFlags.Negative, C = CpuFlags.Carry, V = CpuFlags.Overflow;

    private static Cpu32 Run(string program)
    {
        var cpu = new Cpu32();
        cpu.Load(new Assembler32().Assemble(program));
        cpu.Run(1000);
        return cpu;
    }

    [TestMethod]
    public void Assembler_EncodesNewInstructions()
    {
        ProgramImage image = new Assembler32().Assemble(
            "NEG R1, R2\nINC R3, R3\nDEC R4, R5\nROL R1, R2, R3\nROR R1, R2, R3\nJMPR R3\nCALLR R3\nHALT");
        uint[] expected = [0x25120000, 0x26330000, 0x27450000, 0x31123000, 0x32123000, 0x4A300000, 0x4B300000, 0x01000000];
        CollectionAssert.AreEqual(expected, image.Words.ToArray());
    }

    [TestMethod]
    public void Disassembly_NewInstructions()
    {
        Assert.AreEqual("NEG R1, R2", Instruction32.Decode(0x25120000).Disassemble());
        Assert.AreEqual("ROL R1, R2, R3", Instruction32.Decode(0x31123000).Disassemble());
        Assert.AreEqual("JMPR R3", Instruction32.Decode(0x4A300000).Disassemble());
        Assert.AreEqual("CALLR R3", Instruction32.Decode(0x4B300000).Disassemble());
    }

    [TestMethod]
    public void UnaryInstructions_RejectThirdRegister()
    {
        Assert.ThrowsExactly<CpuException>(() => Instruction32.Decode(0x25123000));
        Assert.ThrowsExactly<CpuException>(() => Instruction32.EncodeR(Opcode.Neg, 1, 2, 3));
    }

    [TestMethod]
    public void Alu_NegIncDec_ValuesAndFlags()
    {
        Assert.AreEqual(0xFFFF_FFFBu, Alu32.Execute(Opcode.Neg, 5, 0).Value);
        Assert.AreEqual(N, Alu32.Execute(Opcode.Neg, 5, 0).Flags);
        Assert.AreEqual(Z | C, Alu32.Execute(Opcode.Neg, 0, 0).Flags);
        Assert.AreEqual(N | V, Alu32.Execute(Opcode.Neg, 0x8000_0000, 0).Flags);

        Assert.AreEqual(Z | C, Alu32.Execute(Opcode.Inc, 0xFFFF_FFFF, 0).Flags);
        Assert.AreEqual(N | V, Alu32.Execute(Opcode.Inc, 0x7FFF_FFFF, 0).Flags);
        Assert.AreEqual(Z | C, Alu32.Execute(Opcode.Dec, 1, 0).Flags);
        Assert.AreEqual(0xFFFF_FFFFu, Alu32.Execute(Opcode.Dec, 0, 0).Value);
        Assert.AreEqual(N, Alu32.Execute(Opcode.Dec, 0, 0).Flags);
    }

    [TestMethod]
    public void Alu_Rotate_WrapsBitsAndSetsCarry()
    {
        AluResult rol = Alu32.Execute(Opcode.Rol, 0x8000_0001, 1);
        Assert.AreEqual(3u, rol.Value);
        Assert.AreEqual(C, rol.Flags);

        AluResult ror = Alu32.Execute(Opcode.Ror, 1, 1);
        Assert.AreEqual(0x8000_0000u, ror.Value);
        Assert.AreEqual(N | C, ror.Flags);

        AluResult none = Alu32.Execute(Opcode.Rol, 0x1234_5678, 32);
        Assert.AreEqual(0x1234_5678u, none.Value);
        Assert.AreEqual(CpuFlags.None, none.Flags);
    }

    [TestMethod]
    public void UnaryInstructions_RunOnCpu()
    {
        Cpu32 cpu = Run("LDI R1, 5\nNEG R2, R1\nINC R3, R1\nDEC R4, R1\nHALT");
        Assert.AreEqual(-5, unchecked((int)cpu.ReadRegister(2)));
        Assert.AreEqual(6u, cpu.ReadRegister(3));
        Assert.AreEqual(4u, cpu.ReadRegister(4));
    }

    [TestMethod]
    public void Jmpr_JumpsToAddressInRegister()
    {
        Cpu32 cpu = Run("LDI R1, target\nJMPR R1\nLDI R2, 111\nHALT\ntarget:\nLDI R2, 222\nHALT");
        Assert.AreEqual(222u, cpu.ReadRegister(2));
    }

    [TestMethod]
    public void Callr_CallsAndReturns()
    {
        var cpu = new Cpu32();
        cpu.Load(new Assembler32().Assemble("LDI R1, func\nCALLR R1\nHALT\nfunc:\nLDI R2, 7\nRET"));
        RunResult result = cpu.Run(1000);
        Assert.AreEqual(7u, cpu.ReadRegister(2));
        Assert.AreEqual(0, result.State.CallDepth);
        Assert.IsTrue(result.State.Halted);
    }

    [TestMethod]
    public void Jmpr_OutsideMemory_Fails()
    {
        var cpu = new Cpu32();
        cpu.Load(new Assembler32().Assemble("LDI R1, 70000\nJMPR R1\nHALT"));
        CpuException ex = Assert.ThrowsExactly<CpuException>(() => cpu.Run(100));
        Assert.AreEqual(CpuError.MemoryAccess, ex.Kind);
    }
}