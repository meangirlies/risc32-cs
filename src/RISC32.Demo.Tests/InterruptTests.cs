using Risc32.Demo;

namespace RISC32.Demo.Tests;

[TestClass]
public class InterruptTests
{
    private const string TimerDemo = """
        .entry start
        start:
            LDI  R1, handler
            OUT  0x08, R1
            LDI  R1, 40
            OUT  0x01, R1
            LDI  R1, 1
            OUT  0x00, R1
            EI
            LDI  R2, 0
            LDI  R3, 1
            LDI  R4, 1
            LDI  R5, 5
            LDI  R6, counter
        work:
            ADD  R2, R2, R3
            ADD  R3, R3, R4
            LOAD R7, [R6]
            CMP  R7, R5
            JL   work
            DI
            HALT
        handler:
            PUSH R0
            PUSH R1
            LDI  R0, counter
            LOAD R1, [R0]
            INC  R1, R1
            STORE R1, [R0]
            POP  R1
            POP  R0
            IRET
        counter:
            .word 0
        """;

    private static Cpu32 Machine(string program, out ProgramImage image)
    {
        var cpu = new Cpu32();
        cpu.Ports.Attach(SystemTimer.PortControl, SystemTimer.PortTicks, new SystemTimer(cpu.Interrupts));
        image = new Assembler32().Assemble(program);
        cpu.Load(image);
        return cpu;
    }

    [TestMethod]
    public void Timer_InterruptsMainProgram_HandlerCounts()
    {
        Cpu32 cpu = Machine(TimerDemo, out ProgramImage image);
        RunResult result = cpu.Run(100_000);

        Assert.IsTrue(cpu.Memory.Read(image.Symbols["counter"]) >= 5);
        Assert.IsTrue(cpu.ReadRegister(7) >= 5);
        Assert.IsTrue(cpu.Cycles >= 5 * 40);
        Assert.AreEqual(0, result.State.CallDepth);
        Assert.IsFalse(cpu.InterruptsEnabled);
    }

    [TestMethod]
    public void Iret_RestoresFlagsAndReturnAddress()
    {
        Cpu32 cpu = Machine(
            "LDI R1, handler\nOUT 0x08, R1\nEI\nLDI R2, 5\nLDI R3, 5\nCMP R2, R3\nNOP\nHALT\nhandler:\nLDI R4, 1\nIRET",
            out _);
        for (int i = 0; i < 6; i++) cpu.Step();            // дошли до CMP включительно: флаги Z и C
        CpuFlags before = cpu.State.Flags;
        Assert.AreEqual(CpuFlags.Zero | CpuFlags.Carry, before);

        cpu.Interrupts.Raise(0);
        StepTrace entry = cpu.Step();                       // выполняется NOP и сразу вход в прерывание
        Assert.IsTrue(entry.WriteBack.Contains("ПРЕРЫВАНИЕ IRQ0"));
        Assert.AreEqual(1, cpu.State.CallDepth);
        Assert.IsFalse(cpu.InterruptsEnabled);

        cpu.Step();                                         // LDI R4, 1 — портит флаги
        Assert.AreEqual(CpuFlags.None, cpu.State.Flags);
        cpu.Step();                                         // IRET

        Assert.AreEqual(before, cpu.State.Flags);
        Assert.AreEqual(0, cpu.State.CallDepth);
        Assert.IsTrue(cpu.InterruptsEnabled);
        cpu.Run(100);
        Assert.AreEqual(1u, cpu.ReadRegister(4));
    }

    [TestMethod]
    public void DisabledInterrupts_StayPending()
    {
        Cpu32 cpu = Machine("LDI R1, handler\nOUT 0x08, R1\nNOP\nHALT\nhandler:\nLDI R4, 1\nIRET", out _);
        cpu.Interrupts.Raise(0);
        cpu.Run(100);
        Assert.AreEqual(0u, cpu.ReadRegister(4));
        Assert.AreEqual(1u, cpu.Interrupts.ReadPort(InterruptController.PortPending));
    }

    [TestMethod]
    public void Iret_OutsideHandler_Fails()
    {
        Cpu32 cpu = Machine("IRET\nHALT", out _);
        CpuException ex = Assert.ThrowsExactly<CpuException>(() => cpu.Run(10));
        Assert.AreEqual(CpuError.StackUnderflow, ex.Kind);
    }

    [TestMethod]
    public void EiDiIret_AssembleAndDisassemble()
    {
        ProgramImage image = new Assembler32().Assemble("EI\nDI\nIRET");
        CollectionAssert.AreEqual(new uint[] { 0x02000000, 0x03000000, 0x04000000 }, image.Words.ToArray());
        Assert.AreEqual("EI", Instruction32.Decode(0x02000000).Disassemble());
        Assert.AreEqual("IRET", Instruction32.Decode(0x04000000).Disassemble());
    }

    [TestMethod]
    public void Cycles_FollowTimingTable()
    {
        Cpu32 cpu = Machine("LDI R1, 6\nLDI R2, 3\nMUL R3, R1, R2\nDIV R4, R1, R2\nHALT", out _);
        cpu.Run(100);
        Assert.AreEqual(1 + 1 + 3 + 8 + 1, cpu.Cycles);
    }

    [TestMethod]
    public void SystemTimer_RaisesIrqEveryPeriod()
    {
        var controller = new InterruptController();
        var timer = new SystemTimer(controller);
        controller.WritePort(0x08, 100);
        timer.WritePort(SystemTimer.PortPeriod, 10);
        timer.WritePort(SystemTimer.PortControl, 1);

        timer.Tick(25);
        Assert.AreEqual(2u, timer.ReadPort(SystemTimer.PortTicks));
        Assert.IsTrue(controller.TryTake(out int irq, out uint vector));
        Assert.AreEqual(0, irq);
        Assert.AreEqual(100u, vector);

        timer.Tick(5);                                      // остаток 5 + 5 = полный период
        Assert.AreEqual(3u, timer.ReadPort(SystemTimer.PortTicks));
    }
}