
using System.Text;

namespace Risc32.Demo;

/// <summary>Преобразует машинный образ программы в читаемый листинг с метками.</summary>
public static class Disassembler
{
    public static string FormatListing(ProgramImage image)
    {
        ArgumentNullException.ThrowIfNull(image);

        var labels = new SortedDictionary<uint, List<string>>();

        foreach (KeyValuePair<string, uint> symbol in image.Labels
                     .OrderBy(item => item.Value)
                     .ThenBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (symbol.Value < image.Words.Count)
                AddLabel(labels, symbol.Value, symbol.Key);
        }

        // Для дискового образа исходные имена меток недоступны.
        // Создаём адресные метки для внутренних целей переходов.
        for (int i = 0; i < image.Words.Count; i++)
        {
            try
            {
                Instruction32 instruction = Instruction32.Decode(image.Words[i]);
                if (!IsRelativeBranch(instruction.Opcode)) continue;

                long target = (long)i + 1 + instruction.Immediate;
                if (target < 0 || target >= image.Words.Count) continue;

                uint targetAddress = (uint)target;
                if (!labels.ContainsKey(targetAddress))
                    AddLabel(labels, targetAddress, $"loc_{targetAddress:X8}");
            }
            catch (CpuException)
            {
                // Некорректное слово будет показано как .word.
            }
        }

        var text = new StringBuilder();
        text.AppendLine("АДРЕС      СЛОВО       ДИЗАССЕМБЛИРОВАНО");

        for (int i = 0; i < image.Words.Count; i++)
        {
            uint address = (uint)i;

            if (labels.TryGetValue(address, out List<string>? names))
            {
                foreach (string name in names)
                    text.AppendLine($"           {name}:");
            }

            uint word = image.Words[i];
            string marker = address == image.EntryPoint ? ">" : " ";

            text.AppendLine(
                $"{marker}0x{address:X8}  0x{word:X8}  {FormatInstruction(word, address, labels)}");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>Декодирует одно слово; некорректные слова показывает как .word.</summary>
    public static string DisassembleWord(uint word)
    {
        try
        {
            return Instruction32.Decode(word).Disassemble();
        }
        catch (CpuException)
        {
            return $".word 0x{word:X8}";
        }
    }

    private static string FormatInstruction(
        uint word,
        uint address,
        IReadOnlyDictionary<uint, List<string>> labels)
    {
        try
        {
            Instruction32 instruction = Instruction32.Decode(word);

            if (IsRelativeBranch(instruction.Opcode))
            {
                long target = (long)address + 1 + instruction.Immediate;

                if (target >= 0 &&
                    target <= uint.MaxValue &&
                    labels.TryGetValue((uint)target, out List<string>? names))
                {
                    return $"{instruction.Opcode.ToString().ToUpperInvariant()} {names[0]}";
                }
            }

            return instruction.Disassemble();
        }
        catch (CpuException)
        {
            return $".word 0x{word:X8}";
        }
    }

    private static bool IsRelativeBranch(Opcode opcode) => opcode is
        Opcode.Jmp or Opcode.Jz or Opcode.Jnz or Opcode.Jl or
        Opcode.Jle or Opcode.Jg or Opcode.Jge or Opcode.Call;

    private static void AddLabel(
        IDictionary<uint, List<string>> labels,
        uint address,
        string name)
    {
        if (!labels.TryGetValue(address, out List<string>? names))
        {
            names = new List<string>();
            labels.Add(address, names);
        }

        names.Add(name);
    }
}
