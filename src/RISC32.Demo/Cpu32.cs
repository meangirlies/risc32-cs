using System.Collections.ObjectModel;

namespace Risc32.Demo;

/// <summary>Учебное ядро RISC32: выборка, декодирование, исполнение, память и фиксация результата.</summary>
public sealed class Cpu32
{
    private readonly uint[] _registers = new uint[16];
    private ProgramImage? _image;
    private uint _pc;
    private uint _sp;
    private CpuFlags _flags;
    private bool _halted;
    private bool _interruptsEnabled;
    private int _steps;
    private int _callDepth;

    public Cpu32(int memoryWords = 65_536)
    {
        Memory = new Memory32(memoryWords);
        Interrupts = new InterruptController();
        Ports.Attach(InterruptController.PortVectorBase, 0x0F, Interrupts);
    }

    public Memory32 Memory { get; }
    public PortBus Ports { get; } = new();
    public InterruptController Interrupts { get; }
    public CpuState State => Snapshot();

    /// <summary>Сколько тактов прошло с момента запуска программы.</summary>
    public long Cycles { get; private set; }

    public bool InterruptsEnabled => _interruptsEnabled;

    public uint ReadRegister(int register)
    {
        CheckRegister(register);
        return _registers[register];
    }

    public void SetRegister(int register, uint value)
    {
        CheckRegister(register);
        _registers[register] = value;
    }

    public void Load(ProgramImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Words.Count == 0 || image.Words.Count > Memory.WordCount)
            throw new CpuException(CpuError.MemoryAccess,
                $"Образ из {image.Words.Count} слов не помещается в память из {Memory.WordCount} слов.");
        if (image.EntryPoint >= image.Words.Count)
            throw new CpuException(CpuError.MemoryAccess, $"Точка входа 0x{image.EntryPoint:X8} вне образа.");
        _image = image;
        Reset();
    }

    /// <summary>Возвращает загруженную программу и архитектурное состояние к начальному виду.</summary>
    public void Reset()
    {
        Memory.Clear();
        uint entry = 0;
        if (_image is not null)
        {
            for (uint i = 0; i < _image.Words.Count; i++) Memory.Write(i, _image.Words[(int)i]);
            entry = _image.EntryPoint;
        }
        ResetState(entry);
    }

    /// <summary>Запуск с заданного адреса на уже заполненной памяти (память не очищается).</summary>
    public void Start(uint entryPoint, ProgramImage? debugInfo = null)
    {
        if (entryPoint >= Memory.WordCount)
            throw new CpuException(CpuError.MemoryAccess, $"Точка входа 0x{entryPoint:X8} вне памяти.");
        _image = debugInfo;
        ResetState(entryPoint);
    }

    /// <summary>Начальное состояние процессора: регистры, флаги, стек, такты и прерывания. Память не трогает.</summary>
    private void ResetState(uint pc)
    {
        Array.Clear(_registers);
        _pc = pc;
        _sp = (uint)Memory.WordCount;
        _flags = CpuFlags.None;
        _halted = false;
        _interruptsEnabled = false;
        _steps = 0;
        _callDepth = 0;
        Cycles = 0;
        Interrupts.Reset();
    }

    /// <summary>Выполняет одну команду. Все проверки происходят до архитектурной фиксации.</summary>
    public StepTrace Step()
    {
        if (_halted) throw Fault(CpuError.StepAfterHalt, "Процессор уже остановлен командой HALT.");
        if (_pc >= Memory.WordCount) throw Fault(CpuError.MemoryAccess, "PC указывает за пределы памяти.");

        CpuState before = Snapshot();
        uint raw = Memory.Read(_pc);
        Instruction32 instruction;
        try { instruction = Instruction32.Decode(raw); }
        catch (CpuException ex) { throw Fault(ex.Kind, ex.Message); }

        uint[] registers = (uint[])_registers.Clone();
        uint nextPc = _pc + 1;
        uint nextSp = _sp;
        CpuFlags nextFlags = _flags;
        bool nextHalted = _halted;
        bool nextInterruptsEnabled = _interruptsEnabled;
        int nextDepth = _callDepth;
        (uint Address, uint Value)? pendingWrite = null;
        (uint Port, uint Value)? pendingOut = null;
        string execute = "Операция не изменяет данные.";
        string memory = "—";

        uint X() => _registers[instruction.B];   // первый источник: регистр из поля B
        uint Y() => _registers[instruction.C];   // второй источник: регистр из поля C

        // Единственный способ записать результат в регистр A вместе с флагами.
        void Write(uint value, CpuFlags flags)
        {
            registers[instruction.A] = value;
            nextFlags = flags;
        }

        // Для команд, не считающих в АЛУ (LDI, MOV, LOAD, POP, IN): флаги только Z и N по значению.
        void Result(uint value) => Write(value, Alu32.Zn(value));

        switch (instruction.Opcode)
        {
            case Opcode.Nop:
                execute = "NOP: состояние данных не изменяется.";
                break;
            case Opcode.Halt:
                nextHalted = true;
                execute = "HALT: установлен признак останова.";
                break;
            case Opcode.Ei:
                nextInterruptsEnabled = true;
                execute = "EI: прерывания разрешены.";
                break;
            case Opcode.Di:
                nextInterruptsEnabled = false;
                execute = "DI: прерывания запрещены.";
                break;
            case Opcode.Iret:
            {
                if (nextDepth == 0) throw Fault(CpuError.StackUnderflow, "IRET вне обработчика прерывания.");
                uint target = PeekStack(nextSp);
                ValidateTarget(target, "Адрес возврата");
                uint restored = PeekStack(nextSp + 1) & 0xF;
                nextSp += 2;
                nextPc = target;
                nextFlags = (CpuFlags)restored;
                nextDepth--;
                nextInterruptsEnabled = true;
                execute = $"IRET: PC ← 0x{target:X8}, флаги восстановлены, прерывания разрешены.";
                memory = $"READ  stack[0x{_sp:X8}] → return 0x{target:X8}, флаги 0x{restored:X}.";
                break;
            }
            case Opcode.Ldi:
                Result(unchecked((uint)instruction.Immediate));
                execute = $"R{instruction.A} ← {instruction.Immediate}.";
                break;
            case Opcode.Mov:
                Result(X());
                execute = $"R{instruction.A} ← R{instruction.B}.";
                break;
            case Opcode.Load:
            {
                uint address = EffectiveAddress(X(), instruction.Immediate);
                uint value = Memory.Read(address);
                Result(value);
                execute = $"Вычислен адрес 0x{address:X8}.";
                memory = $"READ  mem[0x{address:X8}] → 0x{value:X8}.";
                break;
            }
            case Opcode.Store:
            {
                uint address = EffectiveAddress(_registers[instruction.B], instruction.Immediate);
                uint value = _registers[instruction.A];
                pendingWrite = (address, value);
                execute = $"Вычислен адрес 0x{address:X8}.";
                memory = $"WRITE mem[0x{address:X8}] ← 0x{value:X8}.";
                break;
            }
            case Opcode.Push:
            {
                uint address = PushAddress(nextSp);
                uint value = _registers[instruction.A];
                pendingWrite = (address, value);
                nextSp = address;
                execute = $"PUSH R{instruction.A}: SP уменьшается.";
                memory = $"WRITE stack[0x{address:X8}] ← 0x{value:X8}.";
                break;
            }
            case Opcode.Pop:
            {
                uint value = PeekStack(nextSp);
                Result(value);
                nextSp++;
                execute = $"POP R{instruction.A}: SP увеличивается.";
                memory = $"READ  stack[0x{_sp:X8}] → 0x{value:X8}.";
                break;
            }
            case Opcode.Add:
            case Opcode.Sub:
            case Opcode.Mul:
            case Opcode.Div:
            case Opcode.Mod:
            case Opcode.Neg:
            case Opcode.Inc:
            case Opcode.Dec:
            case Opcode.And:
            case Opcode.Or:
            case Opcode.Xor:
            case Opcode.Not:
            case Opcode.Shl:
            case Opcode.Shr:
            case Opcode.Sar:
            case Opcode.Rol:
            case Opcode.Ror:
            case Opcode.Cmp:
            {
                // Операнды АЛУ: у CMP регистры из полей A и B, у остальных команд поля B и C (X() и Y()).
                bool isCmp = instruction.Opcode == Opcode.Cmp;
                uint x = isCmp ? _registers[instruction.A] : X();
                uint y = isCmp ? _registers[instruction.B] : Y();
                AluResult alu;
                try { alu = Alu32.Execute(instruction.Opcode, x, y); }
                catch (CpuException ex) { throw Fault(ex.Kind, ex.Message); }
                // CMP только выставляет флаги, остальные ещё и записывают результат в регистр A.
                if (isCmp) nextFlags = alu.Flags;
                else Write(alu.Value, alu.Flags);
                execute = alu.Description;
                break;
            }
            case Opcode.Jmp:
            case Opcode.Jz:
            case Opcode.Jnz:
            case Opcode.Jl:
            case Opcode.Jle:
            case Opcode.Jg:
            case Opcode.Jge:
            {
                bool taken = BranchCondition(instruction.Opcode, _flags);
                if (taken) nextPc = JumpTarget(nextPc, instruction.Immediate);
                execute = taken ? $"Условие истинно: PC ← 0x{nextPc:X8}." : "Условие ложно: переход не выполнен.";
                break;
            }
            case Opcode.Call:
            case Opcode.Callr:
            {
                // CALL: цель относительно PC; CALLR: цель в регистре A. Дальше одинаково: адрес возврата на стек.
                bool viaRegister = instruction.Opcode == Opcode.Callr;
                uint target;
                if (viaRegister)
                {
                    target = _registers[instruction.A];
                    ValidateTarget(target, "Адрес вызова");
                }
                else target = JumpTarget(nextPc, instruction.Immediate);
                uint address = PushAddress(nextSp);
                pendingWrite = (address, nextPc);
                nextSp = address;
                nextPc = target;
                nextDepth++;
                string name = viaRegister ? "CALLR" : "CALL";
                execute = $"{name} 0x{target:X8}: сохранён адрес возврата 0x{before.Pc + 1:X8}.";
                memory = $"WRITE stack[0x{address:X8}] ← return 0x{before.Pc + 1:X8}.";
                break;
            }
            case Opcode.Jmpr:
            {
                uint target = _registers[instruction.A];
                ValidateTarget(target, "Адрес перехода");
                nextPc = target;
                execute = $"JMPR: PC ← R{instruction.A} = 0x{target:X8}.";
                break;
            }
            case Opcode.Ret:
            {
                if (nextDepth == 0) throw Fault(CpuError.StackUnderflow, "RET без соответствующего CALL.");
                uint target = PeekStack(nextSp);
                ValidateTarget(target, "Адрес возврата");
                nextSp++;
                nextPc = target;
                nextDepth--;
                execute = $"RET: PC ← сохранённый адрес 0x{target:X8}.";
                memory = $"READ  stack[0x{_sp:X8}] → return 0x{target:X8}.";
                break;
            }
            case Opcode.In:
            {
                uint port = PortNumber(instruction.Immediate);
                uint value = ReadPort(port);
                Result(value);
                execute = $"R{instruction.A} ← порт 0x{port:X4}.";
                memory = $"PORT  0x{port:X4} → 0x{value:X8}.";
                break;
            }
            case Opcode.Out:
            {
                uint port = PortNumber(instruction.Immediate);
                uint value = _registers[instruction.A];
                pendingOut = (port, value);
                execute = $"Порт 0x{port:X4} ← R{instruction.A}.";
                memory = $"PORT  0x{port:X4} ← 0x{value:X8}.";
                break;
            }
            default:
                throw Fault(CpuError.InvalidInstruction, $"Команда {instruction.Opcode} не реализована.");
        }

        if (pendingWrite is { } write) Memory.Write(write.Address, write.Value);
        if (pendingOut is { } outWrite) WritePort(outWrite.Port, outWrite.Value);
        Array.Copy(registers, _registers, registers.Length);
        _pc = nextPc; _sp = nextSp; _flags = nextFlags;
        _halted = nextHalted; _callDepth = nextDepth; _steps++;
        _interruptsEnabled = nextInterruptsEnabled;

        // Время: команда заняла несколько тактов, устройства на шине узнают об этом.
        int cost = Timing.Cost(instruction.Opcode);
        Cycles += cost;
        Ports.Tick(cost);

        // После команды процессор смотрит, не просит ли кто-нибудь внимания.
        string interruptNote = TakeInterrupt();

        CpuState after = Snapshot();
        SourceLocation? source = null;
        _image?.SourceMap.TryGetValue(before.Pc, out source);
        string writeBack = DescribeChanges(before, after) + interruptNote;
        return new StepTrace(_steps, raw, instruction, source, before, after,
            $"PC=0x{before.Pc:X8}; слово=0x{raw:X8}.",
            $"{instruction.Format}-формат: {instruction.Disassemble()}.", execute, memory, writeBack);
    }

    public RunResult Run(int maxSteps, Action<StepTrace>? traceSink = null)
    {
        if (maxSteps <= 0) throw new CpuException(CpuError.StepLimit, "Лимит шагов должен быть положительным.");
        int executed = 0;
        while (!_halted)
        {
            if (executed >= maxSteps)
                throw Fault(CpuError.StepLimit, $"Превышен лимит {maxSteps} шагов.");
            StepTrace trace = Step();
            traceSink?.Invoke(trace);
            executed++;
        }
        return new RunResult(Snapshot(), executed);
    }

    /// <summary>
    /// Если прерывания разрешены и есть запрос, входит в обработчик: кладёт в стек флаги и адрес возврата,
    /// запрещает прерывания и переходит по адресу из контроллера. Возвращает пояснение для трассы.
    /// </summary>
    private string TakeInterrupt()
    {
        if (_halted || !_interruptsEnabled || !Interrupts.TryTake(out int irq, out uint vector)) return "";
        ValidateTarget(vector, "Адрес обработчика прерывания");
        uint flagsAddress = PushAddress(_sp);
        uint returnAddress = PushAddress(flagsAddress);
        uint savedPc = _pc;
        Memory.Write(flagsAddress, (uint)_flags);
        Memory.Write(returnAddress, savedPc);
        _sp = returnAddress;
        _pc = vector;
        _interruptsEnabled = false;
        _callDepth++;
        Cycles += Timing.InterruptEntryCost;
        Ports.Tick(Timing.InterruptEntryCost);
        return $" ПРЕРЫВАНИЕ IRQ{irq}: флаги и адрес возврата 0x{savedPc:X8} сохранены в стеке, PC ← 0x{vector:X8}.";
    }

    private uint EffectiveAddress(uint basis, int offset)
    {
        long address = (long)basis + offset;
        if (address < 0 || address >= Memory.WordCount)
            throw Fault(CpuError.MemoryAccess, $"Эффективный адрес {address} вне памяти.");
        return (uint)address;
    }

    private uint PortNumber(int immediate)
    {
        if (immediate < 0) throw Fault(CpuError.PortAccess, $"Номер порта {immediate} отрицателен.");
        return (uint)immediate;
    }

    private uint ReadPort(uint port)
    {
        try { return Ports.Read(port); }
        catch (CpuException ex) { throw Fault(ex.Kind, ex.Message); }
    }

    private void WritePort(uint port, uint value)
    {
        try { Ports.Write(port, value); }
        catch (CpuException ex) { throw Fault(ex.Kind, ex.Message); }
    }

    private uint JumpTarget(uint followingPc, int offset)
    {
        long target = (long)followingPc + offset;
        if (target < 0 || target >= Memory.WordCount)
            throw Fault(CpuError.MemoryAccess, $"Цель перехода {target} вне памяти.");
        return (uint)target;
    }

    private void ValidateTarget(uint target, string role)
    {
        if (target >= Memory.WordCount)
            throw Fault(CpuError.MemoryAccess, $"{role} 0x{target:X8} вне памяти.");
    }

    private uint PushAddress(uint sp)
    {
        uint floor = (uint)(_image?.Words.Count ?? 0);
        if (sp <= floor)
            throw Fault(CpuError.StackOverflow, "Стек столкнулся с загруженной программой и данными.");
        return sp - 1;
    }

    private uint PeekStack(uint sp)
    {
        if (sp >= Memory.WordCount) throw Fault(CpuError.StackUnderflow, "Стек пуст.");
        return Memory.Read(sp);
    }

    private static bool BranchCondition(Opcode op, CpuFlags flags)
    {
        bool z = flags.HasFlag(CpuFlags.Zero);
        bool n = flags.HasFlag(CpuFlags.Negative);
        bool v = flags.HasFlag(CpuFlags.Overflow);
        return op switch
        {
            Opcode.Jmp => true, Opcode.Jz => z, Opcode.Jnz => !z,
            Opcode.Jl => n != v, Opcode.Jle => z || n != v,
            Opcode.Jg => !z && n == v, Opcode.Jge => n == v,
            _ => false,
        };
    }

    private CpuState Snapshot() => new(
        new ReadOnlyCollection<uint>((uint[])_registers.Clone()),
        _pc, _sp, _flags, _halted, _steps, _callDepth);

    private CpuException Fault(CpuError kind, string message)
    {
        SourceLocation? source = null;
        _image?.SourceMap.TryGetValue(_pc, out source);
        return new CpuException(kind, message, _pc, source?.SourceName, source?.LineNumber, source?.Text);
    }

    private static string DescribeChanges(CpuState before, CpuState after)
    {
        var changes = new List<string>();
        for (int i = 0; i < 16; i++)
            if (before.Registers[i] != after.Registers[i])
                changes.Add($"R{i}: 0x{before.Registers[i]:X8}→0x{after.Registers[i]:X8}");
        if (before.Flags != after.Flags) changes.Add($"FLAGS: {before.Flags}→{after.Flags}");
        if (before.Sp != after.Sp) changes.Add($"SP: 0x{before.Sp:X8}→0x{after.Sp:X8}");
        if (before.Pc != after.Pc) changes.Add($"PC: 0x{before.Pc:X8}→0x{after.Pc:X8}");
        if (before.CallDepth != after.CallDepth) changes.Add($"DEPTH: {before.CallDepth}→{after.CallDepth}");
        if (before.Halted != after.Halted) changes.Add("HALTED=true");
        return changes.Count == 0 ? "Нет архитектурных изменений." : string.Join("; ", changes) + ".";
    }

    private static void CheckRegister(int register)
    {
        if (register is < 0 or > 15) throw new ArgumentOutOfRangeException(nameof(register));
    }
}