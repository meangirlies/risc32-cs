namespace Risc32.Demo;

/// <summary>Подготовка диска: заголовок в секторе 0, программа с сектора 1.</summary>
public static class DiskLoader
{
    /// <summary>Сигнатура «RISC» в первом слове сектора 0.</summary>
    public const uint Magic = 0x5249_5343;

    public static void WriteProgram(Disk32 disk, IReadOnlyList<uint> program, uint entryPoint,
        Action<string>? log = null)
    {
        int size = disk.SectorSize;
        if (size < 3) throw new DiskException("Сектор слишком мал для заголовка.");
        
        if (program.Count > BootLoader.LoaderBase)
            throw new DiskException(
                $"Программа из {program.Count} слов не помещается ниже загрузчика (адрес 0x{BootLoader.LoaderBase:X})."); 
        int sectorsNeeded = (program.Count + size - 1) / size;
        if (1 + sectorsNeeded > disk.SectorCount)
            throw new DiskException("Программа не помещается на диск.");

        var header = new uint[size];
        header[0] = Magic;
        header[1] = (uint)program.Count;
        header[2] = entryPoint;
        disk.WriteSector(0, header);
        log?.Invoke($"ДИСК: записан сектор 0 (заголовок: слов {program.Count}, точка входа 0x{entryPoint:X8})");

        for (int i = 0; i < sectorsNeeded; i++)
        {
            var sector = new uint[size];
            int count = Math.Min(size, program.Count - i * size);
            for (int j = 0; j < count; j++) sector[j] = program[i * size + j];
            disk.WriteSector(1 + i, sector);
            log?.Invoke($"ДИСК: записан сектор {1 + i} ({count} слов)");
        }
    }
}