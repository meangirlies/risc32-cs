using Risc32.Demo;

namespace RISC32.Demo.Tests;

[TestClass]
public class DiskControllerTests
{
    // Ждём, пока статус диска (порт 0x13) перестанет быть 4 («занят»); в R2 остаётся итоговый статус.
    private const string WaitDisk = "LDI R3, 4\nwait:\nIN R2, 0x13\nCMP R2, R3\nJZ wait\n";

    private static (Cpu32 Cpu, Disk32 Disk) Setup(string program)
    {
        var cpu = new Cpu32();
        var disk = new Disk32(cylinders: 2, heads: 2, sectorsPerTrack: 4, sectorSize: 8);
        cpu.Ports.Attach(DiskController.FirstPort, DiskController.LastPort,
            new DiskController(disk, cpu.Memory, cpu.Interrupts));
        cpu.Load(new Assembler32().Assemble(program));
        return (cpu, disk);
    }

    [TestMethod]
    public void ReadCommand_CopiesSectorToMemory()
    {
        var (cpu, disk) = Setup(
            "LDI R1, 3\nOUT 0x11, R1\nLDI R1, 100\nOUT 0x12, R1\nLDI R1, 1\nOUT 0x10, R1\n" + WaitDisk + "HALT");
        disk.WriteSector(3, [11, 12, 13, 14, 15, 16, 17, 18]);
        cpu.Run(1000);
        Assert.AreEqual(11u, cpu.Memory.Read(100));
        Assert.AreEqual(18u, cpu.Memory.Read(107));
        Assert.AreEqual(0u, cpu.ReadRegister(2));
    }

    [TestMethod]
    public void WriteCommand_CopiesMemoryToSector()
    {
        var (cpu, disk) = Setup(
            "LDI R1, 5\nOUT 0x11, R1\nLDI R1, 200\nOUT 0x12, R1\nLDI R1, 2\nOUT 0x10, R1\n" + WaitDisk + "HALT");
        for (uint i = 0; i < 8; i++) cpu.Memory.Write(200 + i, 100 + i);
        cpu.Run(1000);
        Assert.AreEqual(100u, disk.ReadSector(5)[0]);
        Assert.AreEqual(107u, disk.ReadSector(5)[7]);
    }

    [TestMethod]
    public void BadSector_SetsStatus1()
    {
        var (cpu, _) = Setup(
            "LDI R1, 999\nOUT 0x11, R1\nLDI R1, 1\nOUT 0x10, R1\n" + WaitDisk + "HALT");
        cpu.Run(1000);
        Assert.AreEqual(DiskController.StatusBadSector, cpu.ReadRegister(2));
    }

    [TestMethod]
    public void BadMemoryAddress_SetsStatus2()
    {
        var (cpu, _) = Setup(
            "LDI R1, 70000\nOUT 0x12, R1\nLDI R1, 1\nOUT 0x10, R1\n" + WaitDisk + "HALT");
        cpu.Run(1000);
        Assert.AreEqual(DiskController.StatusBadAddress, cpu.ReadRegister(2));
    }
}