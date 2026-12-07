namespace Risc32.Demo;

/// <summary>Устройство, подключаемое к портам процессора.</summary>
public interface IPortDevice
{
    uint ReadPort(uint port);
    void WritePort(uint port, uint value);
}

/// <summary>Устройство, которому нужно время: шина сообщает ему, сколько тактов прошло.</summary>
public interface IClockedDevice
{
    void Tick(long cycles);
}

/// <summary>Шина портов: знает, какое устройство отвечает за какой номер порта, и раздаёт им время.</summary>
public sealed class PortBus
{
    private readonly List<(uint First, uint Last, IPortDevice Device)> _devices = new();
    private readonly List<IClockedDevice> _clocked = new();

    public void Attach(uint firstPort, uint lastPort, IPortDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (lastPort < firstPort)
            throw new ArgumentException("Последний порт меньше первого.");
        foreach (var d in _devices)
            if (firstPort <= d.Last && lastPort >= d.First)
                throw new ArgumentException($"Порты 0x{firstPort:X}..0x{lastPort:X} уже заняты.");
        _devices.Add((firstPort, lastPort, device));
        if (device is IClockedDevice clocked && !_clocked.Contains(clocked)) _clocked.Add(clocked);
    }

    public uint Read(uint port) => Find(port).ReadPort(port);

    public void Write(uint port, uint value) => Find(port).WritePort(port, value);

    /// <summary>Сообщает всем «живым» устройствам, что прошло столько-то тактов.</summary>
    public void Tick(long cycles)
    {
        foreach (IClockedDevice device in _clocked) device.Tick(cycles);
    }

    private IPortDevice Find(uint port)
    {
        foreach (var d in _devices)
            if (port >= d.First && port <= d.Last) return d.Device;
        throw new CpuException(CpuError.PortAccess, $"К порту 0x{port:X4} не подключено устройство.");
    }
}