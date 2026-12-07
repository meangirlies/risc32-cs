namespace Risc32.Demo;

/// <summary>Ошибка работы с диском: неверный сектор, неверный размер данных и т. п.</summary>
public sealed class DiskException : Exception
{
    public DiskException(string message) : base(message) { }
}

/// <summary>
/// Эмулятор жёсткого диска. Геометрия: цилиндры (дорожки), головки (поверхности блинов)
/// и сектора на дорожке. Данные хранятся 32-битными словами, как и в Memory32.
/// </summary>
public sealed class Disk32
{
    private readonly uint[] _words;
    private const long MaxWords = 16_000_000;

    /// <summary>Помещается ли диск в допустимый размер (без переполнения при умножении).</summary>
    private static bool FitsLimit(int cylinders, int heads, int sectorsPerTrack, int sectorSize)
    {
        long total = (long)cylinders * heads;
        if (total <= MaxWords) total *= sectorsPerTrack;
        if (total <= MaxWords) total *= sectorSize;
        return total <= MaxWords;
    }

    /// <summary>Были ли записаны сектора после загрузки или последнего сохранения.</summary>
    public bool Modified { get; private set; }

    public Disk32(int cylinders = 4, int heads = 2, int sectorsPerTrack = 8, int sectorSize = 16)
    {
        if (cylinders <= 0) throw new ArgumentOutOfRangeException(nameof(cylinders));
        if (heads <= 0) throw new ArgumentOutOfRangeException(nameof(heads));
        if (sectorsPerTrack <= 0) throw new ArgumentOutOfRangeException(nameof(sectorsPerTrack));
        if (sectorSize <= 0) throw new ArgumentOutOfRangeException(nameof(sectorSize));

        if (!FitsLimit(cylinders, heads, sectorsPerTrack, sectorSize))
            throw new ArgumentOutOfRangeException(nameof(cylinders), $"Диск не может быть больше {MaxWords} слов.");

        Cylinders = cylinders;
        Heads = heads;
        SectorsPerTrack = sectorsPerTrack;
        SectorSize = sectorSize;
        _words = new uint[SectorCount * SectorSize];
    }

    public int Cylinders { get; }          // сколько дорожек на каждой поверхности
    public int Heads { get; }              // сколько головок (поверхностей блинов)
    public int SectorsPerTrack { get; }    // сколько секторов на одной дорожке
    public int SectorSize { get; }         // сколько слов в одном секторе
    public int SectorCount => Cylinders * Heads * SectorsPerTrack;

    private const uint FileMagic = 0x4432_3352;   // «R32D»

    /// <summary>Сохраняет содержимое диска в файл-образ.</summary>
    public void Save(string path)
    {
        using (var w = new BinaryWriter(File.Create(path)))
        {
            w.Write(FileMagic);
            w.Write(Cylinders);
            w.Write(Heads);
            w.Write(SectorsPerTrack);
            w.Write(SectorSize);
            foreach (uint word in _words) w.Write(word);
        }

        Modified = false;
    }

    /// <summary>Читает диск из файла-образа.</summary>
    public static Disk32 Load(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        try
        {
            if (r.ReadUInt32() != FileMagic)
                throw new DiskException("Файл не является образом диска.");
            int c = r.ReadInt32(), h = r.ReadInt32(), s = r.ReadInt32(), z = r.ReadInt32();
            if (c <= 0 || h <= 0 || s <= 0 || z < 3 || !FitsLimit(c, h, s, z))
                throw new DiskException("Недопустимая геометрия диска в файле.");
            var disk = new Disk32(c, h, s, z);
            for (int i = 0; i < disk._words.Length; i++) disk._words[i] = r.ReadUInt32();
            return disk;
        }
        catch (EndOfStreamException)
        {
            throw new DiskException("Файл образа повреждён или обрезан.");
        }
    }
    
    /// <summary>Перевод адреса «цилиндр/головка/сектор» в сквозной номер сектора (LBA).</summary>
    public int ToLba(int cylinder, int head, int sector)
    {
        if (cylinder < 0 || cylinder >= Cylinders)
            throw new DiskException($"Цилиндр {cylinder} вне диапазона 0..{Cylinders - 1}.");
        if (head < 0 || head >= Heads)
            throw new DiskException($"Головка {head} вне диапазона 0..{Heads - 1}.");
        if (sector < 0 || sector >= SectorsPerTrack)
            throw new DiskException($"Сектор {sector} вне диапазона 0..{SectorsPerTrack - 1}.");

        return (cylinder * Heads + head) * SectorsPerTrack + sector;
    }

    /// <summary>Обратный перевод: номер сектора (LBA) → цилиндр, головка, сектор на дорожке.</summary>
    public (int Cylinder, int Head, int Sector) Locate(int lba)
    {
        CheckLba(lba);
        int track = lba / SectorsPerTrack;
        return (track / Heads, track % Heads, lba % SectorsPerTrack);
    }

    public uint[] ReadSector(int lba)
    {
        CheckLba(lba);
        var result = new uint[SectorSize];
        Array.Copy(_words, lba * SectorSize, result, 0, SectorSize);
        return result;
    }

    public void WriteSector(int lba, uint[] data)
    {
        CheckLba(lba);
        if (data.Length != SectorSize)
            throw new DiskException($"Нужно ровно {SectorSize} слов, получено {data.Length}.");
        Array.Copy(data, 0, _words, lba * SectorSize, SectorSize);
        Modified = true;
    }

    private void CheckLba(int lba)
    {
        if (lba < 0 || lba >= SectorCount)
            throw new DiskException($"Сектор {lba} вне диска 0..{SectorCount - 1}.");
    }
}