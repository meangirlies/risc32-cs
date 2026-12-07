using Risc32.Demo;

namespace RISC32.Demo.Tests;

[TestClass]
public class DiskRobustnessTests
{
    private const string CounterProgram = """
        .equ SECTOR, 20
        .equ BUFFER, 4096
        .equ MAGIC, 0x1234
        .entry start
        start:
            LDI  R10, 0
            LDI  R13, 4
            LDI  R7, 1
            LDI  R1, SECTOR
            OUT  0x11, R1
            LDI  R1, BUFFER
            OUT  0x12, R1
            OUT  0x10, R7
            CALL wait_disk
            LDI  R6, BUFFER
            LOAD R2, [R6]
            LDI  R3, MAGIC
            CMP  R2, R3
            JZ   known
            STORE R3, [R6]
            LDI  R4, 0
            STORE R4, [R6 + 1]
        known:
            LOAD R4, [R6 + 1]
            INC  R4, R4
            STORE R4, [R6 + 1]
            LDI  R1, SECTOR
            OUT  0x11, R1
            LDI  R1, BUFFER
            OUT  0x12, R1
            LDI  R1, 2
            OUT  0x10, R1
            CALL wait_disk
            HALT
        wait_disk:
            IN   R9, 0x13
            CMP  R9, R13
            JZ   wait_disk
            RET
        """;

    private static string TempPath(string extension) =>
        Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}{extension}");

    private static (int Code, string Output, string Error) Cli(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int code = DemoApplication.Run(args, TextReader.Null, output, error);
        return (code, output.ToString(), error.ToString());
    }

    private static Cpu32 Machine(Disk32 disk)
    {
        var cpu = new Cpu32();
        cpu.Ports.Attach(DiskController.FirstPort, DiskController.LastPort,
            new DiskController(disk, cpu.Memory, cpu.Interrupts));
        return cpu;
    }

    private static Disk32 DiskWithHeader(uint magic, uint length, uint entry)
    {
        var disk = new Disk32(8, 2, 16, 32);
        var header = new uint[32];
        header[0] = magic;
        header[1] = length;
        header[2] = entry;
        disk.WriteSector(0, header);
        return disk;
    }

    // ---------- Заголовок диска и границы загрузчика ----------

    [TestMethod]
    [DataRow(0xDEADBEEFu, 10u, 0u)]                         // чужая сигнатура
    [DataRow(DiskLoader.Magic, 0u, 0u)]                     // нулевая длина
    [DataRow(DiskLoader.Magic, BootLoader.LoaderBase + 1, 0u)] // программа дошла бы до загрузчика
    [DataRow(DiskLoader.Magic, 0xFFFFFFFFu, 0u)]            // длина «минус один»
    [DataRow(DiskLoader.Magic, 10u, 10u)]                   // точка входа сразу за программой
    [DataRow(DiskLoader.Magic, 10u, 0xFFFFFFFFu)]           // точка входа «минус один»
    public void Boot_RejectsDamagedHeader(uint magic, uint length, uint entry)
    {
        Cpu32 cpu = Machine(DiskWithHeader(magic, length, entry));
        Assert.ThrowsExactly<DiskException>(() => BootLoader.Boot(cpu));
    }

    [TestMethod]
    public void Boot_AcceptsEntryAtLastWord()
    {
        var disk = new Disk32(8, 2, 16, 32);
        uint[] program = new uint[10];
        DiskLoader.WriteProgram(disk, program, 9);
        Assert.AreEqual(9u, BootLoader.Boot(Machine(disk)));
    }

    [TestMethod]
    public void WriteProgram_RejectsProgramThatWouldReachLoader()
    {
        var disk = new Disk32(64, 2, 16, 32);
        Assert.ThrowsExactly<DiskException>(
            () => DiskLoader.WriteProgram(disk, new uint[BootLoader.LoaderBase + 1], 0));
    }

    // ---------- Предел размера и признак изменения ----------

    [TestMethod]
    public void Disk_TooLarge_IsRejectedWithoutOverflow()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new Disk32(100_000, 100_000, 100_000, 100_000));
    }

    [TestMethod]
    public void Disk_Modified_TracksWritesAndSave()
    {
        string path = TempPath(".img");
        try
        {
            var disk = new Disk32(2, 2, 4, 8);
            Assert.IsFalse(disk.Modified);
            disk.WriteSector(1, new uint[8]);
            Assert.IsTrue(disk.Modified);
            disk.Save(path);
            Assert.IsFalse(disk.Modified);
            Assert.IsFalse(Disk32.Load(path).Modified);
        }
        finally { File.Delete(path); }
    }

    // ---------- Сохранение записанного программой ----------

    [TestMethod]
    public void BootDisk_SavesSectorsWrittenByProgram()
    {
        string asm = TempPath(".asm"), img = TempPath(".img");
        try
        {
            File.WriteAllText(asm, CounterProgram);
            Assert.AreEqual(0, Cli(asm, "--write-disk", img).Code);

            for (uint run = 1; run <= 3; run++)
            {
                var result = Cli("--boot-disk", img);
                Assert.AreEqual(0, result.Code, result.Error);
                Assert.IsTrue(result.Output.Contains("Образ диска обновлён"));
                Assert.AreEqual(run, Disk32.Load(img).ReadSector(20)[1]);
            }
            Assert.AreEqual(0x1234u, Disk32.Load(img).ReadSector(20)[0]);
        }
        finally { File.Delete(asm); File.Delete(img); }
    }

    [TestMethod]
    public void BootDisk_DoesNotTouchImage_WhenProgramOnlyReads()
    {
        string asm = TempPath(".asm"), img = TempPath(".img");
        try
        {
            File.WriteAllText(asm, "LDI R1, 1\nHALT");
            Cli(asm, "--write-disk", img);
            byte[] before = File.ReadAllBytes(img);

            var result = Cli("--boot-disk", img);
            Assert.AreEqual(0, result.Code, result.Error);
            Assert.IsFalse(result.Output.Contains("Образ диска обновлён"));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(img));
        }
        finally { File.Delete(asm); File.Delete(img); }
    }

    // ---------- Геометрия диска из командной строки ----------

    [TestMethod]
    public void Geometry_CreatesDiskOfRequestedSize_AndItBoots()
    {
        string img = TempPath(".img");
        try
        {
            Assert.AreEqual(0, Cli("--geometry", "4", "2", "8", "16", "--write-disk", img).Code);
            Disk32 disk = Disk32.Load(img);
            Assert.AreEqual(4, disk.Cylinders);
            Assert.AreEqual(2, disk.Heads);
            Assert.AreEqual(8, disk.SectorsPerTrack);
            Assert.AreEqual(16, disk.SectorSize);

            var run = Cli("--boot-disk", img);
            Assert.AreEqual(0, run.Code, run.Error);
            Assert.IsTrue(run.Output.Contains("R0 =0x00000078"));
        }
        finally { File.Delete(img); }
    }

    [TestMethod]
    [DataRow("--geometry 0 2 8 16 --disk")]
    [DataRow("--geometry 4 2 8 --disk")]
    [DataRow("--geometry 4 2 8 16")]
    [DataRow("--geometry 2 2 2 2 --disk")]
    [DataRow("--geometry 100000 100000 100000 100000 --disk")]
    public void Geometry_InvalidArguments_AreRejected(string arguments)
    {
        var result = Cli(arguments.Split(' '));
        Assert.AreEqual(2, result.Code);
    }

    // ---------- Проверки параметров --disasm и --listing ----------

    [TestMethod]
    public void Listing_WithoutDisasm_IsRejected()
    {
        var result = Cli("--listing", "output.lst");
        Assert.AreEqual(2, result.Code);
    }

    [TestMethod]
    [DataRow("--disasm --disk")]
    [DataRow("--disk --disasm")]
    public void Disasm_WithExecutionMode_IsRejected(string arguments)
    {
        var result = Cli(arguments.Split(' '));
        Assert.AreEqual(2, result.Code);
    }

    [TestMethod]
    public void Disasm_WithoutInput_IsRejected()
    {
        var result = Cli("--disasm");
        Assert.AreEqual(2, result.Code);
    }

    [TestMethod]
    public void Listing_SamePathAsInput_IsRejected()
    {
        string asm = TempPath(".asm");

        try
        {
            File.WriteAllText(asm, "HALT");

            var result = Cli(asm, "--disasm", "--listing", asm);

            Assert.AreEqual(2, result.Code);
        }
        finally
        {
            File.Delete(asm);
        }
    }

    [TestMethod]
    public void Listing_SamePathAsBootDisk_IsRejected()
    {
        string img = TempPath(".img");

        try
        {
            var result = Cli("--boot-disk", img, "--disasm", "--listing", img);

            Assert.AreEqual(2, result.Code);
        }
        finally
        {
            File.Delete(img);
        }
    }
}