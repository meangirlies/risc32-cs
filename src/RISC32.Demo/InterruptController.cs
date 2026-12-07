namespace Risc32.Demo;

/// <summary>
/// Контроллер прерываний (часть процессора). Порты: 0x08..0x0B — адрес обработчика линий IRQ0..IRQ3
/// (чтение и запись), 0x0C — маска ожидающих запросов (только чтение).
/// Линия без записанного адреса обработчика считается выключенной. Меньший номер IRQ — выше приоритет.
/// </summary>
public sealed class InterruptController : IPortDevice
{
    public const int Lines = 4;
    public const uint PortVectorBase = 0x08;
    public const uint PortPending = 0x0C;

    private readonly uint[] _vectors = new uint[Lines];
    private readonly bool[] _configured = new bool[Lines];
    private uint _pending;

    /// <summary>Устройство поднимает линию. Повторные сигналы до обработки сливаются в один.</summary>
    public void Raise(int irq)
    {
        if (irq < 0 || irq >= Lines) throw new ArgumentOutOfRangeException(nameof(irq));
        _pending |= 1u << irq;
    }

    /// <summary>Берёт самый приоритетный запрос с настроенным обработчиком и снимает его.</summary>
    public bool TryTake(out int irq, out uint vector)
    {
        for (int i = 0; i < Lines; i++)
        {
            if ((_pending & (1u << i)) != 0 && _configured[i])
            {
                _pending &= ~(1u << i);
                irq = i;
                vector = _vectors[i];
                return true;
            }
        }
        irq = -1;
        vector = 0;
        return false;
    }

    public void Reset()
    {
        Array.Clear(_vectors);
        Array.Clear(_configured);
        _pending = 0;
    }

    public uint ReadPort(uint port)
    {
        if (port >= PortVectorBase && port < PortVectorBase + Lines) return _vectors[port - PortVectorBase];
        if (port == PortPending) return _pending;
        throw new CpuException(CpuError.PortAccess, $"Порт 0x{port:X4} контроллера прерываний нельзя читать.");
    }

    public void WritePort(uint port, uint value)
    {
        if (port >= PortVectorBase && port < PortVectorBase + Lines)
        {
            _vectors[port - PortVectorBase] = value;
            _configured[port - PortVectorBase] = true;
            return;
        }
        throw new CpuException(CpuError.PortAccess, $"В порт 0x{port:X4} контроллера прерываний нельзя писать.");
    }
}