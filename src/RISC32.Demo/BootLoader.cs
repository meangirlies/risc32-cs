namespace Risc32.Demo;

/// <summary>Загрузчик: программа на ассемблере RISC32, читающая диск через порты IN/OUT.</summary>
public static class BootLoader
{
    public const uint LoaderBase = 0x8000;      // сюда кладётся код загрузчика
    public const uint HeaderBuffer = 0xC000;    // сюда читается сектор 0 (заголовок)

    // Результат: R3 = точка входа программы или 0xFFFFFFFF при ошибке.
    // Диск занимает время, поэтому после каждой команды загрузчик ждёт в wait_disk, пока статус не станет «не занят».
    private const string Source = """
        .entry boot
        boot:
            LDI  R7, 1               ; константа 1
            LDI  R10, 0              ; константа 0
            LDI  R13, 4              ; статус «диск занят»
            LDI  R8, {BUF}           ; буфер для заголовка
            IN   R0, 0x15            ; размер сектора в словах
            OUT  0x11, R10           ; сектор 0
            OUT  0x12, R8            ; в буфер
            OUT  0x10, R7            ; команда «читать»
            CALL wait_disk           ; R9 = статус после ожидания
            CMP  R9, R10
            JNZ  fail
            LOAD R1, [R8]            ; сигнатура
            LDI  R11, 0x5249
            LDI  R12, 16
            SHL  R11, R11, R12
            LDI  R12, 0x5343
            OR   R11, R11, R12
            CMP  R1, R11
            JNZ  fail
            LOAD R2, [R8 + 1]        ; сколько слов осталось загрузить
            LOAD R3, [R8 + 2]        ; точка входа
            LDI  R14, {MAX}          ; программа не должна доходить до кода загрузчика
            CMP  R2, R10
            JLE  fail                ; длина должна быть положительной
            CMP  R2, R14
            JG   fail                ; и не больше {MAX} слов
            CMP  R3, R10
            JL   fail                ; точка входа неотрицательна
            CMP  R3, R2
            JGE  fail                ; и лежит внутри программы
            LDI  R4, 1               ; номер сектора
            LDI  R5, 0               ; адрес в памяти
        next_sector:
            CMP  R2, R10
            JLE  done
            OUT  0x11, R4
            OUT  0x12, R5
            OUT  0x10, R7
            CALL wait_disk
            CMP  R9, R10
            JNZ  fail
            ADD  R5, R5, R0
            ADD  R4, R4, R7
            SUB  R2, R2, R0
            JMP  next_sector
        done:
            HALT
        fail:
            LDI  R3, -1
            HALT
        wait_disk:
            IN   R9, 0x13            ; статус диска
            CMP  R9, R13
            JZ   wait_disk           ; пока «занят», опрашиваем снова
            RET
        """;

    /// <summary>Запускает загрузчик на процессоре. Возвращает точку входа загруженной программы.</summary>
    public static uint Boot(Cpu32 cpu, Action<string>? log = null)
    {
        ProgramImage loader = new Assembler32().Assemble(
            Source.Replace("{BUF}", HeaderBuffer.ToString()).Replace("{MAX}", LoaderBase.ToString()), "boot-loader.asm");
        if (LoaderBase + (uint)loader.Words.Count > HeaderBuffer)
            throw new DiskException("Загрузчик слишком велик.");

        for (int i = 0; i < loader.Words.Count; i++)
            cpu.Memory.Write(LoaderBase + (uint)i, loader.Words[i]);
        log?.Invoke($"ЗАГРУЗЧИК: {loader.Words.Count} слов записано в память с адреса 0x{LoaderBase:X8}");

        cpu.Start(LoaderBase + loader.EntryPoint);
        RunResult result = cpu.Run(1_000_000);

        uint entry = cpu.ReadRegister(3);
        if (entry == uint.MaxValue)
            throw new DiskException("Загрузка не удалась: на диске нет программы или контроллер вернул ошибку.");
        log?.Invoke($"ЗАГРУЗЧИК: выполнено {result.ExecutedSteps} команд за {cpu.Cycles} тактов, точка входа программы 0x{entry:X8}");
        return entry;
    }
}