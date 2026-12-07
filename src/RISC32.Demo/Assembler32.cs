using System.Globalization;
using System.Text.RegularExpressions;
using System.Text;
using System.IO;

namespace Risc32.Demo;

/// <summary>Небольшой двухпроходный ассемблер: первый проход собирает метки, второй кодирует слова.</summary>
public sealed class Assembler32
{
    private static readonly Regex LabelPattern = new(
        "^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);
    private static readonly Regex MemoryPattern = new(
        @"^\[\s*(R(?:1[0-5]|[0-9]))(?:\s*([+-])\s*(.+?))?\s*\]$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private sealed record SourceLine(string Text, string SourceName, int Number);

    private static List<SourceLine> ExpandIncludes(string source, string sourceName)
    {
        var result = new List<SourceLine>();
        var activeFiles = new HashSet<string>(
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);

        string? baseDirectory = sourceName == "<memory>"
            ? null
            : Path.GetDirectoryName(Path.GetFullPath(sourceName));

        if (sourceName != "<memory>")
            activeFiles.Add(Path.GetFullPath(sourceName));

        void Process(string[] lines, string currentName, string? currentDirectory)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                string original = lines[i];
                string code = StripComment(original).Trim();

                if (code.Length == 0)
                {
                    result.Add(new SourceLine(original, currentName, i + 1));
                    continue;
                }

                // .include должен быть отдельной директивой без метки.
                if (FirstToken(code).Equals(".include", StringComparison.OrdinalIgnoreCase))
                {
                    string argument = SplitFirst(code).Remainder;

                    if (argument.Length < 2 ||
                        argument[0] != '"' ||
                        argument[^1] != '"')
                    {
                        Fail(".include требует путь в двойных кавычках.",
                            currentName, i + 1, original);
                    }

                    if (currentDirectory is null)
                    {
                        Fail(".include нельзя использовать для исходного текста без пути к файлу.",
                            currentName, i + 1, original);
                    }

                    string relativePath = argument[1..^1];

                    if (string.IsNullOrWhiteSpace(relativePath))
                        Fail("Путь .include не может быть пустым.",
                            currentName, i + 1, original);

                    string fullPath = Path.GetFullPath(
                        Path.Combine(currentDirectory!, relativePath));

                    if (!activeFiles.Add(fullPath))
                        Fail($"Обнаружен циклический .include файла '{fullPath}'.",
                            currentName, i + 1, original);

                    string[] includedLines;

                    try
                    {
                        includedLines = File.ReadAllLines(fullPath);
                    }
                    catch (Exception ex) when (
                        ex is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        Fail($"Не удалось прочитать подключаемый файл '{fullPath}': {ex.Message}",
                            currentName, i + 1, original);
                        throw;
                    }

                    Process(
                        includedLines,
                        fullPath,
                        Path.GetDirectoryName(fullPath));

                    activeFiles.Remove(fullPath);
                }
                else
                {
                    result.Add(new SourceLine(original, currentName, i + 1));
                }
            }
        }

        Process(
            source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'),
            sourceName,
            baseDirectory);

        return result;
    }

    public ProgramImage Assemble(string source, string? sourceName = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        string name = string.IsNullOrWhiteSpace(sourceName) ? "<memory>" : sourceName;
        List<SourceLine> sourceLines = ExpandIncludes(source, name);
        var symbols = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var labels = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var parsed = new List<ParsedLine>();
        ParsedLine? entryDirective = null;
        uint address = 0;
        uint firstAddress = 0;

        const uint MaxAddress = 65_535;

        for (int i = 0; i < sourceLines.Count; i++)
        {
            SourceLine sourceLine = sourceLines[i];
            string original = sourceLine.Text;
            string lineSource = sourceLine.SourceName;
            int lineNumber = sourceLine.Number;
            string code = StripComment(original).Trim();
            if (code.Length == 0) continue;

            string? label = null;
            int colon = code.IndexOf(':');
            if (colon >= 0)
            {
                label = code[..colon].Trim();
                RequireLabel(label, lineSource, lineNumber, original);
                code = code[(colon + 1)..].Trim();

                if (code.Length == 0)
                {
                    if (!symbols.TryAdd(label, address))
                        Fail($"Метка '{label}' определена повторно.", lineSource, lineNumber, original);

                    labels.Add(label, address);
                    continue;
                }
            }

            string directive = FirstToken(code);
            var line = new ParsedLine(address, lineNumber, original, code, lineSource);

            if (directive.Equals(".org", StringComparison.OrdinalIgnoreCase))
            {
                string[] args;
                try
                {
                    args = SplitOperands(SplitFirst(code).Remainder);
                }
                catch (FormatException ex)
                {
                    Fail(ex.Message, lineSource, lineNumber, original);
                    throw;
                }

                if (args.Length != 1)
                    Fail("Директива .org требует ровно один адрес.", lineSource, lineNumber, original);

                long target;
                try
                {
                    target = Resolve(args[0], symbols, true);
                }
                catch (FormatException ex)
                {
                    Fail(ex.Message, lineSource, lineNumber, original);
                    throw;
                }

                if (target < 0 || target > MaxAddress)
                    Fail($"Адрес .org должен находиться в диапазоне 0..{MaxAddress}.",
                        lineSource, lineNumber, original);

                if ((uint)target < address)
                    Fail(".org не может перемещать адрес назад или перезаписывать уже размещённые данные.",
                        lineSource, lineNumber, original);

                address = (uint)target;

                if (label is not null)
                {
                    if (!symbols.TryAdd(label, address))
                        Fail($"Метка '{label}' определена повторно.", lineSource, lineNumber, original);

                    labels.Add(label, address);
                }

                continue;
            }

            if (label is not null)
            {
                if (!symbols.TryAdd(label, address))
                    Fail($"Метка '{label}' определена повторно.", lineSource, lineNumber, original);

                labels.Add(label, address);
            }

            if (directive.Equals(".equ", StringComparison.OrdinalIgnoreCase))
            {
                string[] args;
                try
                {
                    args = SplitOperands(SplitFirst(code).Remainder);
                }
                catch (FormatException ex)
                {
                    Fail(ex.Message, lineSource, lineNumber, original);
                    throw;
                }

                if (args.Length != 2)
                    Fail("Директива .equ требует имя и значение: .equ NAME, VALUE.",
                        lineSource, lineNumber, original);

                RequireLabel(args[0], lineSource, lineNumber, original);

                long value;
                try
                {
                    value = Resolve(args[1], symbols, true);
                }
                catch (FormatException ex)
                {
                    Fail(ex.Message, lineSource, lineNumber, original);
                    throw;
                }

                if (value < 0 || value > uint.MaxValue)
                    Fail("Значение .equ должно находиться в диапазоне 0..4294967295.",
                        lineSource, lineNumber, original);

                if (!symbols.TryAdd(args[0], (uint)value))
                    Fail($"Имя '{args[0]}' уже определено.", lineSource, lineNumber, original);

                continue;
            }

            if (directive.Equals(".entry", StringComparison.OrdinalIgnoreCase))
            {
                if (entryDirective is not null)
                    Fail("Директива .entry указана повторно.", lineSource, lineNumber, original);

                entryDirective = line;
                continue;
            }

            uint[]? stringWords = null;

            if (directive.Equals(".string", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    stringWords = EncodeStringDirective(SplitFirst(code).Remainder);
                }
                catch (FormatException ex)
                {
                    Fail(ex.Message, lineSource, lineNumber, original);
                    throw;
                }
            }

            int wordCount = stringWords?.Length ?? 1;
            ulong lastAddress = (ulong)address + (uint)wordCount - 1;

            if (lastAddress > MaxAddress)
                Fail($"Программа выходит за пределы памяти (максимальный адрес {MaxAddress}).",
                    lineSource, lineNumber, original);

            if (parsed.Count == 0)
                firstAddress = address;

            parsed.Add(line with { StringWords = stringWords });
            address += (uint)wordCount;
        }

        if (parsed.Count == 0)
            Fail("Исходный текст не содержит команд или данных.", name, 1, "");

        uint maxAddress = parsed.Max(line =>
            line.Address + (uint)(line.StringWords?.Length ?? 1) - 1);

        var words = new uint[(int)maxAddress + 1];
        var sourceMap = new Dictionary<uint, SourceLocation>();

        foreach (ParsedLine line in parsed)
        {
            try
            {
                if (line.StringWords is not null)
                {
                    for (int i = 0; i < line.StringWords.Length; i++)
                    {
                        uint wordAddress = line.Address + (uint)i;
                        words[(int)wordAddress] = line.StringWords[i];
                        sourceMap[wordAddress] =
                            new SourceLocation(line.SourceName, line.Number, line.Original);
                    }
                }
                else
                {
                    words[(int)line.Address] = EncodeLine(line, symbols);
                    sourceMap[line.Address] =
                        new SourceLocation(line.SourceName, line.Number, line.Original);
                }
            }
            catch (CpuException ex) when (ex.Kind != CpuError.Assembly)
            {
                Fail(ex.Message, line.SourceName, line.Number, line.Original);
            }
            catch (FormatException ex)
            {
                Fail(ex.Message, line.SourceName, line.Number, line.Original);
            }
        }

        uint entry = entryDirective is null
            ? firstAddress
            : ResolveEntry(entryDirective, symbols, entryDirective.SourceName);
        if (entry >= words.Length || !sourceMap.ContainsKey(entry))
            Fail($"Точка входа 0x{entry:X8} не указывает на команду или данные программы.",
                name, entryDirective?.Number ?? 1, entryDirective?.Original ?? "");

        return new ProgramImage(words, entry, symbols, sourceMap, labels);
    }

    private static uint[] EncodeStringDirective(string text)
    {
        if (text.Length < 2 || text[0] != '"')
            throw new FormatException(".string требует строковый литерал в двойных кавычках.");

        var value = new StringBuilder();
        int i = 1;
        bool closed = false;

        while (i < text.Length)
        {
            char c = text[i++];

            if (c == '"')
            {
                closed = true;
                break;
            }

            if (c != '\\')
            {
                value.Append(c);
                continue;
            }

            if (i >= text.Length)
                throw new FormatException("Незавершённая escape-последовательность в .string.");

            char escaped = text[i++];

            value.Append(escaped switch
            {
                '"' => '"',
                '\\' => '\\',
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                _ => throw new FormatException(
                    $"Неизвестная escape-последовательность '\\{escaped}' в .string.")
            });
        }

        if (!closed)
            throw new FormatException("Строка .string не закрыта двойной кавычкой.");

        if (!string.IsNullOrWhiteSpace(text[i..]))
            throw new FormatException("После строкового литерала .string обнаружен лишний текст.");

        byte[] bytes = Encoding.UTF8.GetBytes(value.ToString());
        int wordCount = (bytes.Length + 1 + 3) / 4;
        var words = new uint[wordCount];

        // Дополнительный нулевой байт — завершающий символ строки.
        for (int j = 0; j < bytes.Length; j++)
        {
            int wordIndex = j / 4;
            int byteShift = (j % 4) * 8;
            words[wordIndex] |= (uint)bytes[j] << byteShift;
        }

        return words;
    }

    private static uint EncodeLine(ParsedLine line, IReadOnlyDictionary<string, uint> symbols)
    {
        (string mnemonic, string rest) = SplitFirst(line.Statement);
        string op = mnemonic.ToUpperInvariant();
        string[] args = SplitOperands(rest);

        if (op == ".WORD")
        {
            Count(args, 1, op);
            long value = Resolve(args[0], symbols, true);
            if (value < int.MinValue || value > uint.MaxValue)
                throw new FormatException($"Значение .word {value} вне 32-битного диапазона.");
            return unchecked((uint)value);
        }

        return op switch
        {
            "NOP" => Simple(Opcode.Nop, args),
            "HALT" => Simple(Opcode.Halt, args),
            "RET" => Simple(Opcode.Ret, args),
            "EI" => Simple(Opcode.Ei, args),
            "DI" => Simple(Opcode.Di, args),
            "IRET" => Simple(Opcode.Iret, args),
            "LDI" => U(Opcode.Ldi, args, symbols),
            "MOV" => UnaryR(Opcode.Mov, args),
            "LOAD" => Memory(Opcode.Load, args, symbols),
            "STORE" => Memory(Opcode.Store, args, symbols),
            "PUSH" => S(Opcode.Push, args),
            "POP" => S(Opcode.Pop, args),
            "ADD" => R(Opcode.Add, args),
            "SUB" => R(Opcode.Sub, args),
            "MUL" => R(Opcode.Mul, args),
            "DIV" => R(Opcode.Div, args),
            "MOD" => R(Opcode.Mod, args),
            "AND" => R(Opcode.And, args),
            "OR" => R(Opcode.Or, args),
            "XOR" => R(Opcode.Xor, args),
            "NOT" => UnaryR(Opcode.Not, args),
            "SHL" => R(Opcode.Shl, args),
            "SHR" => R(Opcode.Shr, args),
            "SAR" => R(Opcode.Sar, args),
            "CMP" => Cmp(args),
            "JMP" => J(Opcode.Jmp, args, line.Address, symbols),
            "JZ" => J(Opcode.Jz, args, line.Address, symbols),
            "JNZ" => J(Opcode.Jnz, args, line.Address, symbols),
            "JL" => J(Opcode.Jl, args, line.Address, symbols),
            "JLE" => J(Opcode.Jle, args, line.Address, symbols),
            "JG" => J(Opcode.Jg, args, line.Address, symbols),
            "JGE" => J(Opcode.Jge, args, line.Address, symbols),
            "CALL" => J(Opcode.Call, args, line.Address, symbols),
            "JMPR" => S(Opcode.Jmpr, args),
            "CALLR" => S(Opcode.Callr, args),
            "NEG" => UnaryR(Opcode.Neg, args),
            "INC" => UnaryR(Opcode.Inc, args),
            "DEC" => UnaryR(Opcode.Dec, args),
            "ROL" => R(Opcode.Rol, args),
            "ROR" => R(Opcode.Ror, args),
            "IN" => PortIn(args),
            "OUT" => PortOut(args),
            _ => throw new FormatException($"Неизвестная команда или директива '{mnemonic}'."),
        };
    }

    private static uint Simple(Opcode op, string[] args)
    {
        Count(args, 0, op.ToString());
        return Instruction32.EncodeSimple(op);
    }

    private static uint R(Opcode op, string[] args)
    {
        Count(args, 3, op.ToString());
        return Instruction32.EncodeR(op, Register(args[0]), Register(args[1]), Register(args[2]));
    }

    private static uint UnaryR(Opcode op, string[] args)
    {
        Count(args, 2, op.ToString());
        return Instruction32.EncodeR(op, Register(args[0]), Register(args[1]));
    }

    private static uint Cmp(string[] args)
    {
        Count(args, 2, "CMP");
        return Instruction32.EncodeR(Opcode.Cmp, Register(args[0]), Register(args[1]));
    }

    private static uint U(Opcode op, string[] args, IReadOnlyDictionary<string, uint> symbols)
    {
        Count(args, 2, op.ToString());
        long value = Resolve(args[1], symbols, true);
        if (value < -524_288 || value > 524_287)
            throw new FormatException($"Значение {value} не помещается в знаковое поле 20 бит.");
        return Instruction32.EncodeU(op, Register(args[0]), (int)value);
    }

    private static uint Memory(Opcode op, string[] args, IReadOnlyDictionary<string, uint> symbols)
    {
        Count(args, 2, op.ToString());
        (int baseRegister, int offset) = MemoryOperand(args[1], symbols);
        return Instruction32.EncodeI(op, Register(args[0]), baseRegister, offset);
    }

    private static uint S(Opcode op, string[] args)
    {
        Count(args, 1, op.ToString());
        return Instruction32.EncodeS(op, Register(args[0]));
    }

    private static uint J(
        Opcode op,
        string[] args,
        uint address,
        IReadOnlyDictionary<string, uint> symbols)
    {
        Count(args, 1, op.ToString());

        string expression = args[0].Trim();

        bool containsSymbol = Regex.IsMatch(
            expression,
            @"[A-Za-z_][A-Za-z0-9_]*");

        long offset;

        if (containsSymbol)
        {
            long target = Resolve(expression, symbols, true);
            offset = target - (address + 1L);
        }
        else
        {
            offset = Resolve(expression, symbols, false);
        }

        if (offset < -8_388_608 || offset > 8_388_607)
            throw new FormatException(
                $"Смещение перехода {offset} не помещается в 24 бита.");

        return Instruction32.EncodeJ(op, (int)offset);
    }

        private static uint PortIn(string[] args)
    {
        Count(args, 2, "IN");
        return Instruction32.EncodeU(Opcode.In, Register(args[0]), Port(args[1]));
    }

    private static uint PortOut(string[] args)
    {
        Count(args, 2, "OUT");
        return Instruction32.EncodeU(Opcode.Out, Register(args[1]), Port(args[0]));
    }

    private static int Port(string text)
    {
        long port = ParseNumber(text);
        if (port < 0 || port > 0xFFFF)
            throw new FormatException($"Номер порта {port} вне диапазона 0..65535.");
        return (int)port;
    }

    private static (int Register, int Offset) MemoryOperand(string text, IReadOnlyDictionary<string, uint> symbols)
    {
        Match match = MemoryPattern.Match(text);

        if (!match.Success)
            throw new FormatException(
                $"Ожидался адрес вида [Rbase + offset], получено '{text}'.");

        int register = Register(match.Groups[1].Value);

        if (!match.Groups[3].Success)
            return (register, 0);

        string sign = match.Groups[2].Value;
        string expression = $"0 {sign} {match.Groups[3].Value}";

        long offset = Resolve(expression, symbols, true);

        if (offset < short.MinValue || offset > short.MaxValue)
            throw new FormatException(
                $"Смещение памяти {offset} не помещается в 16 бит.");

        return (register, (int)offset);
    }

    private static int Register(string text)
    {
        string value = text.Trim();
        if (value.Length < 2 || char.ToUpperInvariant(value[0]) != 'R' ||
            !int.TryParse(value[1..], NumberStyles.None, CultureInfo.InvariantCulture, out int register) ||
            register is < 0 or > 15)
            throw new FormatException($"Неизвестный регистр '{text}', ожидается R0..R15.");
        return register;
    }

    private static uint ResolveEntry(ParsedLine line, IReadOnlyDictionary<string, uint> symbols, string sourceName)
    {
        (_, string rest) = SplitFirst(line.Statement);
        string[] args = SplitOperands(rest);
        if (args.Length != 1) Fail("Директива .entry требует ровно одну метку или адрес.", sourceName, line.Number, line.Original);
        long value = Resolve(args[0], symbols, true);
        if (value < 0 || value > uint.MaxValue)
            Fail($"Адрес точки входа {value} вне 32-битного диапазона.", sourceName, line.Number, line.Original);
        return (uint)value;
    }

    private static long Resolve(
        string token,
        IReadOnlyDictionary<string, uint> symbols,
        bool labelAllowed)
    {
        string expression = token.Trim();

        if (expression.Length == 0)
            throw new FormatException("Пустое выражение.");

        long result = 0;
        int sign = 1;
        int termStart = 0;

        long ResolveTerm(string term)
        {
            term = term.Trim();

            if (term.Length == 0)
                throw new FormatException($"Некорректное выражение '{token}'.");

            if (labelAllowed && symbols.TryGetValue(term, out uint address))
                return address;

            if (LabelPattern.IsMatch(term))
                throw new FormatException($"Неизвестная метка '{term}'.");

            return ParseNumber(term);
        }

        try
        {
            for (int i = 1; i < expression.Length; i++)
            {
                char current = expression[i];

                if (current != '+' && current != '-')
                    continue;

                long termValue = ResolveTerm(expression[termStart..i]);
                result = checked(result + (sign == 1 ? termValue : -termValue));

                sign = current == '+' ? 1 : -1;
                termStart = i + 1;
            }

            long lastValue = ResolveTerm(expression[termStart..]);
            result = checked(result + (sign == 1 ? lastValue : -lastValue));

            return result;
        }
        catch (OverflowException)
        {
            throw new FormatException($"Переполнение в выражении '{token}'.");
        }
    }

    private static long ParseNumber(string text)
    {
        string value = text.Trim();
        bool negative = value.StartsWith("-", StringComparison.Ordinal);
        if (negative || value.StartsWith("+", StringComparison.Ordinal)) value = value[1..];
        int numberBase = 10;
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { numberBase = 16; value = value[2..]; }
        else if (value.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) { numberBase = 2; value = value[2..]; }
        if (value.Length == 0) throw new FormatException($"Некорректное число '{text}'.");
        try
        {
            long magnitude = Convert.ToInt64(value, numberBase);
            return negative ? -magnitude : magnitude;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            throw new FormatException($"Некорректное число '{text}'.");
        }
    }

    private static string[] SplitOperands(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];

        var result = new List<string>();
        int start = 0;
        int brackets = 0;
        bool inString = false;
        bool escaped = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (inString && c == '\\')
            {
                escaped = true;
                continue;
            }

            if (c == '"')
            {
                inString = !inString;
                continue;
            }

            if (inString)
                continue;

            if (c == '[')
            {
                brackets++;
            }
            else if (c == ']')
            {
                brackets--;
                if (brackets < 0)
                    throw new FormatException("Некорректный список операндов.");
            }
            else if (c == ',' && brackets == 0)
            {
                result.Add(text[start..i].Trim());
                start = i + 1;
            }
        }

        if (inString || escaped || brackets != 0)
            throw new FormatException("Некорректный список операндов.");

        result.Add(text[start..].Trim());

        if (result.Any(string.IsNullOrWhiteSpace))
            throw new FormatException("Некорректный список операндов.");

        return result.ToArray();
    }

    private static void Count(string[] args, int expected, string instruction)
    {
        if (args.Length != expected)
            throw new FormatException($"{instruction.ToUpperInvariant()}: ожидалось операндов: {expected}, получено: {args.Length}.");
    }

    private static string StripComment(string line)
    {
        bool inString = false;
        bool escaped = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];

            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (inString && c == '\\')
            {
                escaped = true;
                continue;
            }

            if (c == '"')
            {
                inString = !inString;
                continue;
            }

            if (c == ';' && !inString)
                return line[..i];
        }

        return line;
    }
    private static string FirstToken(string line) => SplitFirst(line).First;
    private static (string First, string Remainder) SplitFirst(string line)
    {
        int end = 0;
        while (end < line.Length && !char.IsWhiteSpace(line[end])) end++;
        return (line[..end], line[end..].Trim());
    }

    private static void RequireLabel(string label, string source, int number, string text)
    {
        if (!LabelPattern.IsMatch(label)) Fail($"Некорректное имя метки '{label}'.", source, number, text);
    }

    private static void Fail(string message, string source, int number, string text) =>
        throw new CpuException(CpuError.Assembly, message, sourceName: source, lineNumber: number, sourceText: text);

    private sealed record ParsedLine(
    uint Address,
    int Number,
    string Original,
    string Statement,
    string SourceName,
    uint[]? StringWords = null);
}
