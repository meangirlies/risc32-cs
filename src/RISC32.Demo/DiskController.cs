namespace Risc32.Demo;

/// <summary>Временные параметры диска в тактах процессора.</summary>
public sealed record DiskTiming(int SeekCyclesPerCylinder = 30, int CyclesPerSector = 8);

/// <summary>
/// Контроллер диска. Порты: 0x10 команда (запись), 0x11 номер сектора, 0x12 адрес в памяти,
/// 0x13 статус (чтение), 0x14 число секторов (чтение), 0x15 размер сектора в словах (чтение),
/// 0x16 время последней операции в тактах (чтение), 0x17 цилиндр под головкой (чтение),
/// 0x18 управление (бит 0: прерывание по завершению).
/// Операция занимает время: поиск дорожки + ожидание сектора под головкой + передача.
/// </summary>
public sealed class DiskController : IPortDevice, IClockedDevice
{
    public const uint PortCommand = 0x10;
    public const uint PortLba = 0x11;
    public const uint PortAddress = 0x12;
    public const uint PortStatus = 0x13;
    public const uint PortSectorCount = 0x14;
    public const uint PortSectorSize = 0x15;
    public const uint PortLastTime = 0x16;
    public const uint PortCylinder = 0x17;
    public const uint PortControl = 0x18;
    public const uint FirstPort = PortCommand;
    public const uint LastPort = PortControl;

    public const uint CmdRead = 1;    // сектор диска → память
    public const uint CmdWrite = 2;   // память → сектор диска

    public const uint StatusOk = 0;
    public const uint StatusBadSector = 1;
    public const uint StatusBadAddress = 2;
    public const uint StatusBadCommand = 3;
    public const uint StatusBusy = 4;

    public const uint ControlInterruptEnable = 1;

    private readonly Disk32 _disk;
    private readonly Memory32 _memory;
    private readonly InterruptController? _interrupts;
    private readonly int _irq;
    private readonly DiskTiming _timing;
    private readonly List<string> _journal = new();

    private uint _lba;
    private uint _address;
    private uint _status = StatusOk;
    private uint _control;
    private uint _lastTime;
    private int _cylinder;
    private long _now;

    // Текущая операция.
    private bool _busy;
    private long _remaining;
    private long _total;
    private uint _opCommand;
    private uint _opLba;
    private uint _opAddress;
    private int _opCylinder;
    private string _opText = "";

    public DiskController(Disk32 disk, Memory32 memory, InterruptController? interrupts = null,
        int irq = 1, DiskTiming? timing = null)
    {
        _disk = disk ?? throw new ArgumentNullException(nameof(disk));
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
        _timing = timing ?? new DiskTiming();
        if (_timing.SeekCyclesPerCylinder < 0 || _timing.CyclesPerSector <= 0)
            throw new ArgumentOutOfRangeException(nameof(timing));
        if (irq < 0 || irq >= InterruptController.Lines) throw new ArgumentOutOfRangeException(nameof(irq));
        _interrupts = interrupts;
        _irq = irq;
    }

    /// <summary>Журнал операций диска (для вывода после запуска).</summary>
    public IReadOnlyList<string> Journal => _journal;

    public uint ReadPort(uint port) => port switch
    {
        PortLba => _lba,
        PortAddress => _address,
        PortStatus => _status,
        PortSectorCount => (uint)_disk.SectorCount,
        PortSectorSize => (uint)_disk.SectorSize,
        PortLastTime => _lastTime,
        PortCylinder => (uint)_cylinder,
        PortControl => _control,
        _ => throw new CpuException(CpuError.PortAccess, $"Порт 0x{port:X4} диска нельзя читать."),
    };

    public void WritePort(uint port, uint value)
    {
        switch (port)
        {
            case PortCommand: Execute(value); break;
            case PortLba: _lba = value; break;
            case PortAddress: _address = value; break;
            case PortControl: _control = value; break;
            default:
                throw new CpuException(CpuError.PortAccess, $"В порт 0x{port:X4} диска нельзя писать.");
        }
    }

    /// <summary>Время идёт: блин вращается, головка едет, операция приближается к концу.</summary>
    public void Tick(long cycles)
    {
        _now += cycles;
        if (!_busy) return;
        _remaining -= cycles;
        if (_remaining <= 0) Complete();
    }

    private void Execute(uint command)
    {
        if (_busy)
            throw new CpuException(CpuError.PortAccess, "Команда отправлена диску, пока он занят предыдущей операцией.");
        if (command != CmdRead && command != CmdWrite) { Reject(StatusBadCommand, $"неизвестная команда {command}"); return; }
        if (_lba >= (uint)_disk.SectorCount) { Reject(StatusBadSector, $"сектор {_lba} вне диска"); return; }
        if ((ulong)_address + (uint)_disk.SectorSize > (ulong)_memory.WordCount)
        {
            Reject(StatusBadAddress, $"адрес 0x{_address:X8} вне памяти");
            return;
        }

        (int cylinder, int head, int sector) = _disk.Locate((int)_lba);
        long slot = _timing.CyclesPerSector;
        long seek = (long)Math.Abs(cylinder - _cylinder) * _timing.SeekCyclesPerCylinder;
        long period = _disk.SectorsPerTrack * slot;
        long arrival = _now + seek;                                       // когда головка встанет на дорожку
        long wait = (sector * slot - arrival % period + period) % period; // сколько ждать начала нужного сектора
        _total = seek + wait + slot;
        _remaining = _total;
        _busy = true;
        _status = StatusBusy;
        _opCommand = command;
        _opLba = _lba;
        _opAddress = _address;
        _opCylinder = cylinder;
        string verb = command == CmdRead ? "чтение" : "запись";
        _opText = $"ДИСК: {verb} сектора {_lba} (цил. {cylinder}, гол. {head}, сект. {sector}): " +
                  $"поиск {seek} + ожидание {wait} + передача {slot} = {_total} тактов; начато на такте {_now}";
    }

    private void Reject(uint status, string reason)
    {
        _status = status;
        _journal.Add($"ДИСК: команда отклонена ({reason}), статус {status}");
    }

    private void Complete()
    {
        int size = _disk.SectorSize;
        if (_opCommand == CmdRead)
        {
            uint[] sector = _disk.ReadSector((int)_opLba);
            for (int i = 0; i < size; i++) _memory.Write(_opAddress + (uint)i, sector[i]);
        }
        else
        {
            var sector = new uint[size];
            for (int i = 0; i < size; i++) sector[i] = _memory.Read(_opAddress + (uint)i);
            _disk.WriteSector((int)_opLba, sector);
        }
        _cylinder = _opCylinder;
        _lastTime = (uint)_total;
        _status = StatusOk;
        _busy = false;
        _journal.Add($"{_opText}; завершено на такте {_now}");
        if ((_control & ControlInterruptEnable) != 0) _interrupts?.Raise(_irq);
    }
}