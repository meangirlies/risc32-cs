using Risc32.Demo;

namespace RISC32.Demo.Tests;

[TestClass]
public class AluTests
{
    private const CpuFlags Z = CpuFlags.Zero, N = CpuFlags.Negative, C = CpuFlags.Carry, V = CpuFlags.Overflow;

    [TestMethod]
    public void Add_CarryAndZero()
    {
        AluResult r = Alu32.Execute(Opcode.Add, 0xFFFF_FFFF, 1);
        Assert.AreEqual(0u, r.Value);
        Assert.AreEqual(Z | C, r.Flags);
    }

    [TestMethod]
    public void Add_SignedOverflow()
    {
        AluResult r = Alu32.Execute(Opcode.Add, 0x7FFF_FFFF, 1);
        Assert.AreEqual(0x8000_0000u, r.Value);
        Assert.AreEqual(N | V, r.Flags);
    }

    [TestMethod]
    public void Sub_FlagsMatchTrace()
    {
        Assert.AreEqual(C, Alu32.Execute(Opcode.Sub, 5, 1).Flags);
        Assert.AreEqual(Z | C, Alu32.Execute(Opcode.Sub, 1, 1).Flags);
        AluResult r = Alu32.Execute(Opcode.Sub, 0, 1);
        Assert.AreEqual(0xFFFF_FFFFu, r.Value);
        Assert.AreEqual(N, r.Flags);
    }

    [TestMethod]
    public void Mul_LowBitsAndFlags()
    {
        AluResult small = Alu32.Execute(Opcode.Mul, 6, 7);
        Assert.AreEqual(42u, small.Value);
        Assert.AreEqual(CpuFlags.None, small.Flags);

        AluResult big = Alu32.Execute(Opcode.Mul, 0x10000, 0x10000);
        Assert.AreEqual(0u, big.Value);
        Assert.AreEqual(Z | C | V, big.Flags);
    }

    [TestMethod]
    public void DivMod_TruncateTowardZero()
    {
        uint minusSeven = unchecked((uint)-7);
        Assert.AreEqual(-3, unchecked((int)Alu32.Execute(Opcode.Div, minusSeven, 2).Value));
        Assert.AreEqual(-1, unchecked((int)Alu32.Execute(Opcode.Mod, minusSeven, 2).Value));
    }

    [TestMethod]
    public void DivMod_ByZero_Throws()
    {
        CpuException d = Assert.ThrowsExactly<CpuException>(() => Alu32.Execute(Opcode.Div, 5, 0));
        CpuException m = Assert.ThrowsExactly<CpuException>(() => Alu32.Execute(Opcode.Mod, 5, 0));
        Assert.AreEqual(CpuError.DivisionByZero, d.Kind);
        Assert.AreEqual(CpuError.DivisionByZero, m.Kind);
    }

    [TestMethod]
    public void Div_MinValueByMinusOne_SetsOverflow()
    {
        AluResult r = Alu32.Execute(Opcode.Div, 0x8000_0000, 0xFFFF_FFFF);
        Assert.AreEqual(0x8000_0000u, r.Value);
        Assert.AreEqual(N | V, r.Flags);
    }

    [TestMethod]
    public void Logic_AndOrXorNot()
    {
        Assert.AreEqual(8u, Alu32.Execute(Opcode.And, 0b1100, 0b1010).Value);
        Assert.AreEqual(14u, Alu32.Execute(Opcode.Or, 0b1100, 0b1010).Value);
        Assert.AreEqual(6u, Alu32.Execute(Opcode.Xor, 0b1100, 0b1010).Value);
        AluResult n = Alu32.Execute(Opcode.Not, 0, 0);
        Assert.AreEqual(0xFFFF_FFFFu, n.Value);
        Assert.AreEqual(N, n.Flags);
    }

    [TestMethod]
    public void Shifts_ValuesAndCarry()
    {
        Assert.AreEqual(16u, Alu32.Execute(Opcode.Shl, 1, 4).Value);
        Assert.AreEqual(Z | C, Alu32.Execute(Opcode.Shl, 0x8000_0000, 1).Flags);
        AluResult shr = Alu32.Execute(Opcode.Shr, 0x8000_0000, 31);
        Assert.AreEqual(1u, shr.Value);
        Assert.AreEqual(CpuFlags.None, shr.Flags);
        AluResult sar = Alu32.Execute(Opcode.Sar, 0x8000_0000, 1);
        Assert.AreEqual(0xC000_0000u, sar.Value);
        Assert.AreEqual(N, sar.Flags);
    }

    [TestMethod]
    public void Shift_CountUsesLow5Bits()
    {
        Assert.AreEqual(2u, Alu32.Execute(Opcode.Shl, 1, 33).Value);
        Assert.AreEqual(5u, Alu32.Execute(Opcode.Shl, 5, 32).Value);
    }

    [TestMethod]
    public void Cmp_EqualSetsZeroAndCarry()
    {
        AluResult r = Alu32.Execute(Opcode.Cmp, 3, 3);
        Assert.AreEqual(Z | C, r.Flags);
    }
}