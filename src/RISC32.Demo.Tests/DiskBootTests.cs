using System.Text;
using Risc32.Demo;

namespace RISC32.Demo.Tests;

[TestClass]
public class DiskBootTests
{
    private static (Cpu32 Cpu, Disk32 Disk) Machine()
    {
        var cpu = new Cpu32();
        var disk = new Disk32(cylinders: 8, heads: 2, sectorsPerTrack: 16, sectorSize: 32);
        cpu.Ports.Attach(0x10, 0x15, new DiskController(disk, cpu.Memory));
        return (cpu, disk);
    }

    [TestMethod]
    public void BootFromDisk_RunsFactorial()
    {
        ProgramImage image = new Assembler32().Assemble(DemoProgram.Source);
        var (cpu, disk) = Machine();
        DiskLoader.WriteProgram(disk, image.Words, image.EntryPoint);
        uint entry = BootLoader.Boot(cpu);
        for (int i = 0; i < image.Words.Count; i++)
            Assert.AreEqual(image.Words[i], cpu.Memory.Read((uint)i));
        cpu.Start(entry, image);
        cpu.Run(1000);
        Assert.AreEqual(120u, cpu.ReadRegister(0));
    }

    [TestMethod]
    public void BootFromDisk_LoadsMultiSectorProgram()
    {
        var text = new StringBuilder();
        for (int i = 0; i < 100; i++) text.AppendLine($".word {i * 3 + 1}");
        ProgramImage image = new Assembler32().Assemble(text.ToString());
        var (cpu, disk) = Machine();
        DiskLoader.WriteProgram(disk, image.Words, image.EntryPoint);
        BootLoader.Boot(cpu);
        for (int i = 0; i < image.Words.Count; i++)
            Assert.AreEqual(image.Words[i], cpu.Memory.Read((uint)i));
    }

    [TestMethod]
    public void BootFromEmptyDisk_Fails()
    {
        var (cpu, _) = Machine();
        Assert.ThrowsExactly<DiskException>(() => BootLoader.Boot(cpu));
    }

    [TestMethod]
    public void BootFromDisk_PreservesStringData()
    {
        ProgramImage image = new Assembler32().Assemble("""
            message: .string "Hello, мир!"
            HALT
            """);

        var (cpu, disk) = Machine();

        DiskLoader.WriteProgram(disk, image.Words, image.EntryPoint);
        uint entry = BootLoader.Boot(cpu);

        Assert.AreEqual(image.EntryPoint, entry);

        for (int i = 0; i < image.Words.Count; i++)
        {
            Assert.AreEqual(
                image.Words[i],
                cpu.Memory.Read((uint)i),
                $"Слово по адресу {i} отличается после загрузки с диска.");
        }

        uint stringAddress = image.Symbols["message"];
        Assert.AreEqual(
            image.Words[(int)stringAddress],
            cpu.Memory.Read(stringAddress));
    }
}