using Risc32.Demo;

namespace RISC32.Demo.Tests;

[TestClass]
public class CpuPortTests
{
    private sealed class EchoDevice : IPortDevice
    {
        public uint Last;
        public uint ReadPort(uint port) => Last + 1;
        public void WritePort(uint port, uint value) => Last = value;
    }

    [TestMethod]
    public void InOut_TalkToDevice()
    {
        var cpu = new Cpu32();
        var device = new EchoDevice();
        cpu.Ports.Attach(0x20, 0x20, device);
        cpu.Load(new Assembler32().Assemble("LDI R2, 41\nOUT 0x20, R2\nIN R1, 0x20\nHALT"));
        cpu.Run(100);
        Assert.AreEqual(41u, device.Last);
        Assert.AreEqual(42u, cpu.ReadRegister(1));
    }

    [TestMethod]
    public void Port_WithoutDevice_Fails()
    {
        var cpu = new Cpu32();
        cpu.Load(new Assembler32().Assemble("IN R1, 5\nHALT"));
        CpuException ex = Assert.ThrowsExactly<CpuException>(() => cpu.Run(100));
        Assert.AreEqual(CpuError.PortAccess, ex.Kind);
    }
}