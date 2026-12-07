using Risc32.Demo;

namespace RISC32.Demo.Tests;

[TestClass]
public class DiskTimingTests
{
    // 2 цилиндра × 2 головки × 4 сектора по 8 слов; поиск 10 тактов на цилиндр, сектор 5 тактов (оборот = 20).
    private static DiskController Make(out Disk32 disk, out Memory32 memory, InterruptController? interrupts = null)
    {
        disk = new Disk32(2, 2, 4, 8);
        memory = new Memory32(1024);
        return new DiskController(disk, memory, interrupts, 1, new DiskTiming(10, 5));
    }

    private static void Read(DiskController c, uint lba, uint address = 0)
    {
        c.WritePort(DiskController.PortLba, lba);
        c.WritePort(DiskController.PortAddress, address);
        c.WritePort(DiskController.PortCommand, DiskController.CmdRead);
    }

    [TestMethod]
    public void Read_TimeIsSeekPlusRotationPlusTransfer()
    {
        DiskController c = Make(out _, out _);

        Read(c, 0);                                   // цил. 0, сектор 0: сразу под головкой: 0 + 0 + 5
        Assert.AreEqual(DiskController.StatusBusy, c.ReadPort(DiskController.PortStatus));
        c.Tick(4);
        Assert.AreEqual(DiskController.StatusBusy, c.ReadPort(DiskController.PortStatus));
        c.Tick(1);
        Assert.AreEqual(DiskController.StatusOk, c.ReadPort(DiskController.PortStatus));
        Assert.AreEqual(5u, c.ReadPort(DiskController.PortLastTime));

        Read(c, 8);                                   // цил. 1, сектор 0: поиск 10 + ожидание 5 + передача 5
        c.Tick(19);
        Assert.AreEqual(DiskController.StatusBusy, c.ReadPort(DiskController.PortStatus));
        c.Tick(1);
        Assert.AreEqual(20u, c.ReadPort(DiskController.PortLastTime));
        Assert.AreEqual(1u, c.ReadPort(DiskController.PortCylinder));

        Read(c, 9);                                   // следующий сектор сразу вслед: ожидание 0
        c.Tick(5);
        Assert.AreEqual(5u, c.ReadPort(DiskController.PortLastTime));

        Read(c, 9);                                   // тот же сектор только что проехал: ждём почти оборот
        c.Tick(19);
        Assert.AreEqual(DiskController.StatusBusy, c.ReadPort(DiskController.PortStatus));
        c.Tick(1);
        Assert.AreEqual(20u, c.ReadPort(DiskController.PortLastTime));
    }

    [TestMethod]
    public void Read_CopiesDataOnlyWhenFinished()
    {
        DiskController c = Make(out Disk32 disk, out Memory32 memory);
        disk.WriteSector(3, [1, 2, 3, 4, 5, 6, 7, 8]);
        Read(c, 3, 100);                              // сектор 3 при старте на такте 0: ожидание 15, всего 20
        c.Tick(19);
        Assert.AreEqual(0u, memory.Read(100));
        c.Tick(1);
        Assert.AreEqual(1u, memory.Read(100));
        Assert.AreEqual(8u, memory.Read(107));
    }

    [TestMethod]
    public void Command_WhileBusy_Fails()
    {
        DiskController c = Make(out _, out _);
        Read(c, 3);
        CpuException ex = Assert.ThrowsExactly<CpuException>(
            () => c.WritePort(DiskController.PortCommand, DiskController.CmdRead));
        Assert.AreEqual(CpuError.PortAccess, ex.Kind);
    }

    [TestMethod]
    public void BadSector_FailsImmediately_NotBusy()
    {
        DiskController c = Make(out _, out _);
        Read(c, 999);
        Assert.AreEqual(DiskController.StatusBadSector, c.ReadPort(DiskController.PortStatus));
        Read(c, 0);                                   // после ошибки диск принимает следующую команду
        Assert.AreEqual(DiskController.StatusBusy, c.ReadPort(DiskController.PortStatus));
    }

    [TestMethod]
    public void Completion_RaisesIrq_WhenEnabled()
    {
        var interrupts = new InterruptController();
        interrupts.WritePort(0x09, 77);               // обработчик IRQ1
        DiskController c = Make(out _, out _, interrupts);
        c.WritePort(DiskController.PortControl, DiskController.ControlInterruptEnable);
        Read(c, 0);
        c.Tick(5);
        Assert.IsTrue(interrupts.TryTake(out int irq, out uint vector));
        Assert.AreEqual(1, irq);
        Assert.AreEqual(77u, vector);
    }

    [TestMethod]
    public void Completion_NoIrq_WhenDisabled()
    {
        var interrupts = new InterruptController();
        interrupts.WritePort(0x09, 77);
        DiskController c = Make(out _, out _, interrupts);
        Read(c, 0);
        c.Tick(5);
        Assert.IsFalse(interrupts.TryTake(out _, out _));
    }

    [TestMethod]
    public void Disk_Locate_IsInverseOfToLba()
    {
        var disk = new Disk32(3, 2, 4, 8);
        for (int lba = 0; lba < disk.SectorCount; lba++)
        {
            (int cylinder, int head, int sector) = disk.Locate(lba);
            Assert.AreEqual(lba, disk.ToLba(cylinder, head, sector));
        }
    }

    [TestMethod]
    public void InterruptDrivenRead_CpuKeepsWorkingWhileDiskIsBusy()
    {
        const string program = """
            .entry start
            start:
                LDI  R1, handler
                OUT  0x09, R1
                LDI  R1, 1
                OUT  0x18, R1
                LDI  R1, 2
                OUT  0x11, R1
                LDI  R1, 100
                OUT  0x12, R1
                LDI  R1, 1
                OUT  0x10, R1
                EI
                LDI  R2, 0
                LDI  R3, 1
                LDI  R6, done
            work:
                ADD  R2, R2, R3
                LOAD R7, [R6]
                CMP  R7, R3
                JL   work
                DI
                HALT
            handler:
                PUSH R0
                PUSH R1
                LDI  R0, done
                LDI  R1, 1
                STORE R1, [R0]
                POP  R1
                POP  R0
                IRET
            done:
                .word 0
            """;

        var cpu = new Cpu32();
        var disk = new Disk32(2, 2, 4, 8);
        cpu.Ports.Attach(DiskController.FirstPort, DiskController.LastPort,
            new DiskController(disk, cpu.Memory, cpu.Interrupts, 1, new DiskTiming(10, 5)));
        cpu.Load(new Assembler32().Assemble(program));
        disk.WriteSector(2, [21, 22, 23, 24, 25, 26, 27, 28]);

        RunResult result = cpu.Run(10_000);

        Assert.AreEqual(21u, cpu.Memory.Read(100));
        Assert.AreEqual(28u, cpu.Memory.Read(107));
        Assert.IsTrue(cpu.ReadRegister(2) >= 3);      // пока диск искал сектор, процессор успел посчитать
        Assert.AreEqual(0, result.State.CallDepth);
    }
}