namespace Risc32.Demo;

/// <summary>
/// Системный таймер. Порты: 0x00 — управление (бит 0: запуск), 0x01 — период в тактах,
/// 0x02 — сколько периодов уже прошло (только чтение). Каждый период поднимает запрос IRQ.
/// </summary>
public sealed class SystemTimer : IPortDevice, IClockedDevice
{
    public const uint PortControl = 0x00;
    public const uint PortPeriod = 0x01;
    public const uint PortTicks = 0x02;

    private readonly InterruptController _interrupts;
    private readonly int _irq;
    private bool _enabled;
    private uint _period;
    private long _accumulated;
    private uint _ticks;

    public SystemTimer(InterruptController interrupts, int irq = 0)
    {
        _interrupts = interrupts ?? throw new ArgumentNullException(nameof(interrupts));
        _irq = irq;
    }

    public void Tick(long cycles)
    {
        if (!_enabled || _period == 0) return;
        _accumulated += cycles;
        while (_accumulated >= _period)
        {
            _accumulated -= _period;
            _ticks++;
            _interrupts.Raise(_irq);
        }
    }

    public uint ReadPort(uint port) => port switch
    {
        PortControl => _enabled ? 1u : 0u,
        PortPeriod => _period,
        PortTicks => _ticks,
        _ => throw new CpuException(CpuError.PortAccess, $"Порт 0x{port:X4} таймера нельзя читать."),
    };

    public void WritePort(uint port, uint value)
    {
        switch (port)
        {
            case PortControl:
                bool enable = (value & 1) != 0;
                if (enable && !_enabled) _accumulated = 0;
                _enabled = enable;
                break;
            case PortPeriod:
                _period = value;
                break;
            default:
                throw new CpuException(CpuError.PortAccess, $"В порт 0x{port:X4} таймера нельзя писать.");
        }
    }
}