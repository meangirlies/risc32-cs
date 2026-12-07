using Risc32.Demo;

namespace RISC32.Demo.Tests;

[TestClass]
public class DiskImageTests
{
    private static string TempImage() => Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.img");

    [TestMethod]
    public void DiskImage_SaveLoad_RoundTrip()
    {
        string path = TempImage();
        try
        {
            var disk = new Disk32(2, 2, 4, 8);
            disk.WriteSector(5, [1, 2, 3, 4, 5, 6, 7, 8]);
            disk.Save(path);
            Disk32 loaded = Disk32.Load(path);
            Assert.AreEqual(disk.SectorCount, loaded.SectorCount);
            CollectionAssert.AreEqual(disk.ReadSector(5), loaded.ReadSector(5));
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void WriteDisk_ThenBootDisk_RunsFromFile()
    {
        string path = TempImage();
        try
        {
            var out1 = new StringWriter();
            Assert.AreEqual(0, DemoApplication.Run(["--write-disk", path], TextReader.Null, out1, new StringWriter()));
            Assert.IsTrue(File.Exists(path));

            var out2 = new StringWriter();
            Assert.AreEqual(0, DemoApplication.Run(["--boot-disk", path], TextReader.Null, out2, new StringWriter()));
            Assert.IsTrue(out2.ToString().Contains("R0 =0x00000078"));
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void BootDisk_RejectsGarbageFile()
    {
        string path = TempImage();
        try
        {
            File.WriteAllText(path, "это не диск");
            var err = new StringWriter();
            Assert.AreEqual(1, DemoApplication.Run(["--boot-disk", path], TextReader.Null, new StringWriter(), err));
        }
        finally { File.Delete(path); }
    }
}