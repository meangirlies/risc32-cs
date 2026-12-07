using Risc32.Demo;

namespace RISC32.Demo.Tests;

[TestClass]
public class AssemblerPortTests
{
    [TestMethod]
    public void PortInstructions_Assemble()
    {
        ProgramImage image = new Assembler32().Assemble("IN R1, 3\nOUT 0x11, R2\nHALT");
        Assert.AreEqual(0x50100003u, image.Words[0]);
        Assert.AreEqual(0x51200011u, image.Words[1]);
    }
}