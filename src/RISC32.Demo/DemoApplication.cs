using System.Globalization;

namespace Risc32.Demo;

/// <summary>Тестируемая консольная оболочка симулятора.</summary>
public static class DemoApplication
{
    public static int Run(string[] args, TextReader input, TextWriter output, TextWriter error)
    {   

        Disk32? persistentDisk = null;      // образ, который нужно сохранить обратно в файл
        string? persistentPath = null;

        try
        {
            Options options = Parse(args);
            if (options.Help)
            {
                PrintHelp(output);
                return 0;
            }

            if (options.Disassemble)
            {
                ProgramImage disassemblyImage;

                if (options.BootDisk is { } disassemblyDiskPath)
                {
                    disassemblyImage = ReadDiskImage(Disk32.Load(disassemblyDiskPath));
                }
                else if (options.ProgramPath is { } sourcePath)
                {
                    string source = File.ReadAllText(sourcePath);
                    disassemblyImage = new Assembler32().Assemble(
                        source, Path.GetFullPath(sourcePath));
                }
                else
                {
                    throw new ArgumentException(
                        "--disasm требует файл .asm или параметр --boot-disk FILE.");
                }

                string listing = Disassembler.FormatListing(disassemblyImage);
                output.WriteLine(listing);

                if (options.ListingPath is { } listingPath)
                {
                    File.WriteAllText(listingPath, listing + Environment.NewLine);
                    output.WriteLine($"Листинг сохранён: {Path.GetFullPath(listingPath)}");
                }

                return 0;
            }

            bool builtIn = options.BootDisk is null && options.ProgramPath is null;
            bool traceEnabled = builtIn || options.Trace || options.Step;
            var cpu = new Cpu32();
            cpu.Ports.Attach(SystemTimer.PortControl, SystemTimer.PortTicks, new SystemTimer(cpu.Interrupts));
            var bootLog = new List<string>();
            DiskController? diskDevice = null;
            ProgramImage image;

            if (options.BootDisk is { } bootPath)
            {
                Disk32 disk = Disk32.Load(bootPath);
                persistentDisk = disk;
                persistentPath = bootPath;
                diskDevice = new DiskController(disk, cpu.Memory, cpu.Interrupts);
                cpu.Ports.Attach(DiskController.FirstPort, DiskController.LastPort, diskDevice);
                bootLog.Add($"ДИСК: загружен образ {Path.GetFullPath(bootPath)}");
                bootLog.Add($"ДИСК: {disk.Cylinders} цил. × {disk.Heads} гол. × {disk.SectorsPerTrack} сект. × {disk.SectorSize} слов");
                uint entry = BootLoader.Boot(cpu, bootLog.Add);
                image = ReadLoadedImage(disk, cpu.Memory, entry);
                cpu.Start(entry, image);
            }
            else
            {
                string source = builtIn ? DemoProgram.Source : File.ReadAllText(options.ProgramPath!);
                string sourceName = builtIn ? "factorial.asm (встроенный)" : Path.GetFullPath(options.ProgramPath!);
                image = new Assembler32().Assemble(source, sourceName);

                if (options.WriteDisk is { } imagePath)
                {
                    Disk32 disk = NewDisk(options.Geometry);
                    DiskLoader.WriteProgram(disk, image.Words, image.EntryPoint, output.WriteLine);
                    disk.Save(imagePath);
                    output.WriteLine($"Образ диска сохранён: {Path.GetFullPath(imagePath)}");
                    return 0;
                }

                if (options.UseDisk)
                {
                    Disk32 disk = NewDisk(options.Geometry);
                    diskDevice = new DiskController(disk, cpu.Memory, cpu.Interrupts);
                    cpu.Ports.Attach(DiskController.FirstPort, DiskController.LastPort, diskDevice);
                    bootLog.Add($"ДИСК: {disk.Cylinders} цил. × {disk.Heads} гол. × {disk.SectorsPerTrack} сект. × {disk.SectorSize} слов");
                    DiskLoader.WriteProgram(disk, image.Words, image.EntryPoint, bootLog.Add);
                    uint entry = BootLoader.Boot(cpu, bootLog.Add);
                    cpu.Start(entry, image);
                }
                else
                {
                    cpu.Load(image);
                }
            }

            output.WriteLine("RISC32.Demo — учебный 32-разрядный процессор");
            output.WriteLine("Каждая команда проходит FETCH → DECODE → EXECUTE → MEMORY → WRITEBACK.");
            output.WriteLine();
            if (bootLog.Count > 0)
            {
                foreach (string line in bootLog) output.WriteLine(line);
                output.WriteLine();
            }
            output.WriteLine("ЛИСТИНГ");
            output.WriteLine(TraceFormatter.FormatListing(image));
            output.WriteLine();
            output.WriteLine("ВЫПОЛНЕНИЕ");

            RunResult result;
            if (options.Step)
            {
                int executed = 0;
                while (!cpu.State.Halted)
                {
                    if (executed >= options.MaxSteps)
                        throw new CpuException(CpuError.StepLimit, $"Превышен лимит {options.MaxSteps} шагов.", cpu.State.Pc);
                    output.Write("Нажмите Enter для следующей команды... ");
                    input.ReadLine();
                    StepTrace step = cpu.Step();
                    output.WriteLine();
                    output.WriteLine(TraceFormatter.FormatStep(step));
                    executed++;
                }
                result = new RunResult(cpu.State, executed);
            }
            else
            {
                result = cpu.Run(options.MaxSteps, traceEnabled
                    ? step => output.WriteLine(TraceFormatter.FormatStep(step))
                    : null);
            }

            output.WriteLine();
            output.WriteLine("ИТОГОВОЕ СОСТОЯНИЕ");
            output.WriteLine(TraceFormatter.FormatState(result.State));
            output.WriteLine($"Тактов: {cpu.Cycles}");
            if (diskDevice is not null && diskDevice.Journal.Count > 0)
            {
                output.WriteLine();
                output.WriteLine("ЖУРНАЛ ДИСКА (такты с начала работы диска, включая загрузку)");
                foreach (string line in diskDevice.Journal) output.WriteLine(line);
            }
            if (builtIn) output.WriteLine($"Результат: R0 = {cpu.ReadRegister(0)}; ожидается 120 (5!).");

            if (options.Dump is { } dump)
            {
                output.WriteLine();
                output.WriteLine($"ДАМП ПАМЯТИ: начало 0x{dump.Start:X8}, слов {dump.Count}");
                output.WriteLine(TraceFormatter.FormatDump(cpu.Memory, dump.Start, dump.Count));
            }
            return 0;
        }
        catch (ArgumentException ex)
        {
            error.WriteLine($"Ошибка аргументов: {ex.Message}");
            error.WriteLine("Используйте --help для справки.");
            return 2;
        }
        catch (DiskException ex)
        {
            error.WriteLine($"Ошибка диска: {ex.Message}");
            return 1;
        }
        catch (CpuException ex)
        {
            error.WriteLine($"Ошибка {ex.Kind}: {ex}");
            return 1;
        }
        catch (IOException ex)
        {
            error.WriteLine($"Ошибка чтения программы: {ex.Message}");
            return 1;
        }
        catch (UnauthorizedAccessException ex)
        {
            error.WriteLine($"Нет доступа к программе: {ex.Message}");
            return 1;
        }
        finally
        {
            if (persistentDisk is { Modified: true } && persistentPath is not null)
            {
                try
                {
                    persistentDisk.Save(persistentPath);
                    output.WriteLine($"Образ диска обновлён: {Path.GetFullPath(persistentPath)}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    error.WriteLine($"Не удалось сохранить образ диска: {ex.Message}");
                }
            }
        }
    }

    private static Disk32 NewDisk((int Cylinders, int Heads, int SectorsPerTrack, int SectorSize)? geometry)
    {
        var g = geometry ?? (Cylinders: 8, Heads: 2, SectorsPerTrack: 16, SectorSize: 32);
        return new Disk32(g.Cylinders, g.Heads, g.SectorsPerTrack, g.SectorSize);
    }

    /// <summary>Читает программу непосредственно из файла-образа диска.</summary>
    private static ProgramImage ReadDiskImage(Disk32 disk)
    {
        uint[] header = disk.ReadSector(0);

        if (header[0] != DiskLoader.Magic)
            throw new DiskException("На диске отсутствует сигнатура программы RISC32.");

        uint length = header[1];
        uint entry = header[2];

        ulong capacity = (ulong)(disk.SectorCount - 1) * (uint)disk.SectorSize;

        if (length == 0 || length > capacity || entry >= length)
            throw new DiskException(
                "Заголовок диска содержит недопустимую длину программы или точку входа.");

        var words = new uint[(int)length];
        int copied = 0;

        for (int lba = 1; copied < words.Length; lba++)
        {
            uint[] sector = disk.ReadSector(lba);
            int count = Math.Min(sector.Length, words.Length - copied);

            Array.Copy(sector, 0, words, copied, count);
            copied += count;
        }

        return new ProgramImage(words, entry);
    }
    /// <summary>Образ для листинга по тому, что загрузчик положил в память (текста исходника у него нет).</summary>
    private static ProgramImage ReadLoadedImage(Disk32 disk, Memory32 memory, uint entry)
    {
        long length = disk.ReadSector(0)[1];
        if (length <= 0 || length > memory.WordCount)
            throw new DiskException("Заголовок диска повреждён.");
        var words = new uint[length];
        for (uint i = 0; i < length; i++) words[i] = memory.Read(i);
        return new ProgramImage(words, entry);
    }

    public static void PrintHelp(TextWriter output)
    {
        output.WriteLine("Использование: RISC32.Demo [program.asm] [параметры]");
        output.WriteLine("Без файла запускается наглядный рекурсивный пример 5!.");
        output.WriteLine("  --trace              показать пять стадий каждой команды");
        output.WriteLine("  --step               ждать Enter перед каждой командой");
        output.WriteLine("  --max-steps N        ограничить число команд (по умолчанию 100000)");
        output.WriteLine("  --dump START COUNT   вывести COUNT слов памяти");
        output.WriteLine("  --disk               загрузить программу с эмулируемого диска");
        output.WriteLine("  --write-disk FILE    записать программу в файл-образ диска и выйти");
        output.WriteLine("  --boot-disk FILE     загрузиться с файла-образа диска");
        output.WriteLine("  --geometry C H S W   геометрия нового диска: цилиндры, головки, секторов на дорожке, слов в секторе (по умолчанию 8 2 16 32)");
        output.WriteLine("  --help               показать эту справку");
        output.WriteLine("  --disasm             дизассемблировать файл программы или образ диска");
        output.WriteLine("  --listing FILE       сохранить результат --disasm в текстовый файл");
        output.WriteLine("Числа принимаются в десятичном, 0x-шестнадцатеричном и 0b-двоичном виде.");
    }

    private static Options Parse(string[] args)
    {
        string? path = null;
        bool trace = false, step = false, help = false;
        bool useDisk = false, disassemble = false;
        string? writeDisk = null, bootDisk = null, listingPath = null;
        int maxSteps = 100_000;
        (uint Start, int Count)? dump = null;
        (int Cylinders, int Heads, int SectorsPerTrack, int SectorSize)? geometry = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--trace": trace = true; break;
                case "--step": step = trace = true; break;
                case "--disk": useDisk = true; break;
                case "--geometry":
                    if (i + 4 >= args.Length)
                        throw new ArgumentException("--geometry требует четыре числа: ЦИЛИНДРЫ ГОЛОВКИ СЕКТОРА СЛОВ_В_СЕКТОРЕ.");
                    geometry = (ParsePositive(args[++i], "ЦИЛИНДРЫ"), ParsePositive(args[++i], "ГОЛОВКИ"),
                                ParsePositive(args[++i], "СЕКТОРА"), ParsePositive(args[++i], "СЛОВ_В_СЕКТОРЕ"));
                    break;
                case "--write-disk":
                    if (++i >= args.Length) throw new ArgumentException("--write-disk требует имя файла.");
                    writeDisk = args[i];
                    break;
                case "--boot-disk":
                    if (++i >= args.Length)
                        throw new ArgumentException("--boot-disk требует имя файла.");

                    bootDisk = args[i];
                    break;
                case "--help" or "-h": help = true; break;
                case "--max-steps":
                    if (++i >= args.Length || !int.TryParse(args[i], NumberStyles.None, CultureInfo.InvariantCulture, out maxSteps) || maxSteps <= 0)
                        throw new ArgumentException("--max-steps требует положительное целое число.");
                    break;
                case "--dump":
                    if (i + 2 >= args.Length) throw new ArgumentException("--dump требует START и COUNT.");
                    uint start = ParseUnsigned(args[++i], "START");
                    uint countValue = ParseUnsigned(args[++i], "COUNT");
                    if (countValue == 0 || countValue > int.MaxValue) throw new ArgumentException("COUNT должен быть от 1 до 2147483647.");
                    dump = (start, (int)countValue);
                    break;
                case "--disasm":
                    disassemble = true;
                    break;
                case "--listing":
                    if (++i >= args.Length)
                        throw new ArgumentException("--listing требует имя файла.");

                    listingPath = args[i];
                    break;
                default:
                    if (args[i].StartsWith("-", StringComparison.Ordinal))
                        throw new ArgumentException($"Неизвестный параметр '{args[i]}'.");
                    if (path is not null) throw new ArgumentException("Можно указать только один файл программы.");
                    path = args[i];
                    break;
            }
        }

        if (listingPath is not null && !disassemble)
            throw new ArgumentException("--listing можно использовать только вместе с --disasm.");

        if (disassemble && (writeDisk is not null || useDisk || trace || step || dump is not null))
            throw new ArgumentException("--disasm нельзя сочетать с режимами выполнения программы.");

        if (disassemble && path is null && bootDisk is null)
            throw new ArgumentException("--disasm требует файл .asm или параметр --boot-disk FILE.");

        string? inputPath = path ?? bootDisk;

        if (disassemble && inputPath is not null && listingPath is not null &&
            string.Equals(
                Path.GetFullPath(inputPath),
                Path.GetFullPath(listingPath),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Файл листинга не должен совпадать с входным файлом.");
        }

        if (bootDisk is not null && (path is not null || writeDisk is not null || useDisk))
            throw new ArgumentException("--boot-disk нельзя сочетать с программой, --write-disk и --disk.");

        if (geometry is not null)
        {
            if (bootDisk is not null || !(useDisk || writeDisk is not null))
                throw new ArgumentException("--geometry нужен вместе с --disk или --write-disk; у готового образа геометрия записана в файле.");
            if (geometry.Value.SectorSize < 3)
                throw new ArgumentException("В секторе должно быть не меньше 3 слов: в них хранится заголовок диска.");
        }

        return new Options(path, trace, step, help, maxSteps, dump, useDisk, writeDisk, bootDisk, disassemble, listingPath, geometry);
    }

    private static uint ParseUnsigned(string text, string name)
    {
        try
        {
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return Convert.ToUInt32(text[2..], 16);
            if (text.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) return Convert.ToUInt32(text[2..], 2);
            return uint.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            throw new ArgumentException($"{name}: некорректное беззнаковое число '{text}'.");
        }
    }

    private static int ParsePositive(string text, string name)
    {
        uint value = ParseUnsigned(text, name);
        if (value == 0 || value > int.MaxValue)
            throw new ArgumentException($"{name}: нужно число от 1 до {int.MaxValue}.");
        return (int)value;
    }

    private sealed record Options(
        string? ProgramPath,
        bool Trace,
        bool Step,
        bool Help,
        int MaxSteps,
        (uint Start, int Count)? Dump,
        bool UseDisk,
        string? WriteDisk,
        string? BootDisk,
        bool Disassemble,
        string? ListingPath,
        (int Cylinders, int Heads, int SectorsPerTrack, int SectorSize)? Geometry);
}