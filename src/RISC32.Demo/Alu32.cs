using System.Numerics;
namespace Risc32.Demo;

/// <summary>Результат работы АЛУ: значение, флаги ZNCV и описание для трассы.</summary>
public readonly record struct AluResult(uint Value, CpuFlags Flags, string Description);

/// <summary>
/// Арифметико-логическое устройство. Не знает ни про регистры, ни про память:
/// на входе операция и два операнда, на выходе результат и флаги.
/// </summary>
public static class Alu32
{
    private const uint SignBit = 0x8000_0000;

    public static AluResult Execute(Opcode op, uint x, uint y)
    {
        switch (op)
        {
            case Opcode.Add:
            {
                uint result = unchecked(x + y);
                CpuFlags f = (ulong)x + y > uint.MaxValue ? CpuFlags.Carry : CpuFlags.None;
                if (((~(x ^ y) & (x ^ result)) & SignBit) != 0) f |= CpuFlags.Overflow;
                return Make(result, f, $"0x{x:X8} + 0x{y:X8} = 0x{result:X8}.");
            }
            case Opcode.Sub:
            {
                uint result = unchecked(x - y);
                return Make(result, SubFlags(x, y, result), $"0x{x:X8} − 0x{y:X8} = 0x{result:X8}.");
            }
            case Opcode.Mul:
            {
                ulong unsignedWide = (ulong)x * y;
                long signedWide = (long)(int)x * (int)y;
                uint result = unchecked((uint)unsignedWide);
                CpuFlags f = unsignedWide > uint.MaxValue ? CpuFlags.Carry : CpuFlags.None;
                if (signedWide is < int.MinValue or > int.MaxValue) f |= CpuFlags.Overflow;
                return Make(result, f, $"{(int)x} × {(int)y} = {(int)result} (младшие 32 бита).");
            }
            case Opcode.Div:
            case Opcode.Mod:
            {
                int sx = unchecked((int)x), sy = unchecked((int)y);
                if (sy == 0) throw new CpuException(CpuError.DivisionByZero, "Деление на ноль.");
                long wide = op == Opcode.Div ? (long)sx / sy : (long)sx % sy;
                uint result = unchecked((uint)wide);
                CpuFlags f = wide is < int.MinValue or > int.MaxValue ? CpuFlags.Overflow : CpuFlags.None;
                string text = op == Opcode.Div
                    ? $"{sx} / {sy} = {unchecked((int)result)}."
                    : $"{sx} % {sy} = {unchecked((int)result)}.";
                return Make(result, f, text);
            }
            case Opcode.And: return Make(x & y, CpuFlags.None, $"0x{x:X8} AND 0x{y:X8}.");
            case Opcode.Or: return Make(x | y, CpuFlags.None, $"0x{x:X8} OR 0x{y:X8}.");
            case Opcode.Xor: return Make(x ^ y, CpuFlags.None, $"0x{x:X8} XOR 0x{y:X8}.");
            case Opcode.Not: return Make(~x, CpuFlags.None, $"NOT 0x{x:X8}.");
            case Opcode.Shl:
            case Opcode.Shr:
            case Opcode.Sar:
            {
                int count = (int)(y & 31);
                uint result;
                bool carry;
                if (count == 0) { result = x; carry = false; }
                else if (op == Opcode.Shl)
                {
                    carry = ((x >> (32 - count)) & 1) != 0;
                    result = unchecked(x << count);
                }
                else if (op == Opcode.Shr)
                {
                    carry = ((x >> (count - 1)) & 1) != 0;
                    result = x >> count;
                }
                else
                {
                    carry = ((x >> (count - 1)) & 1) != 0;
                    result = unchecked((uint)((int)x >> count));
                }
                return Make(result, carry ? CpuFlags.Carry : CpuFlags.None,
                    $"{op.ToString().ToUpperInvariant()} 0x{x:X8} на {count} → 0x{result:X8}.");
            }
            case Opcode.Cmp:
            {
                uint result = unchecked(x - y);
                return Make(result, SubFlags(x, y, result),
                    $"CMP {(int)x} и {(int)y}: вычислено 0x{result:X8}, регистры не изменены.");
            }
            case Opcode.Neg:
            {
                AluResult r = Execute(Opcode.Sub, 0, x);
                return r with { Description = $"NEG {(int)x} = {(int)r.Value}." };
            }
            case Opcode.Inc:
            {
                AluResult r = Execute(Opcode.Add, x, 1);
                return r with { Description = $"INC 0x{x:X8} → 0x{r.Value:X8}." };
            }
            case Opcode.Dec:
            {
                AluResult r = Execute(Opcode.Sub, x, 1);
                return r with { Description = $"DEC 0x{x:X8} → 0x{r.Value:X8}." };
            }
            case Opcode.Rol:
            case Opcode.Ror:
            {
                int count = (int)(y & 31);
                bool left = op == Opcode.Rol;
                uint result = left ? BitOperations.RotateLeft(x, count) : BitOperations.RotateRight(x, count);
                // перенос: бит, который только что прошёл «по кругу» (при count = 0 вращения нет)
                bool carry = count != 0 && (left ? (result & 1) != 0 : (result & SignBit) != 0);
                return Make(result, carry ? CpuFlags.Carry : CpuFlags.None,
                    $"{op.ToString().ToUpperInvariant()} 0x{x:X8} на {count} → 0x{result:X8}.");
            }
            default:
                throw new CpuException(CpuError.InvalidInstruction, $"АЛУ не выполняет команду {op}.");
        }
    }

    private static AluResult Make(uint value, CpuFlags extra, string description) =>
        new(value, Zn(value) | extra, description);

        /// <summary>Флаги Z (ноль) и N (знак) по значению. Общее правило для АЛУ и для команд вроде LDI, LOAD, POP.</summary>
    public static CpuFlags Zn(uint value) =>
        (value == 0 ? CpuFlags.Zero : CpuFlags.None) |
        ((value & SignBit) != 0 ? CpuFlags.Negative : CpuFlags.None);

    private static CpuFlags SubFlags(uint x, uint y, uint result)
    {
        CpuFlags flags = x >= y ? CpuFlags.Carry : CpuFlags.None;
        if ((((x ^ y) & (x ^ result)) & SignBit) != 0) flags |= CpuFlags.Overflow;
        return flags;
    }
}