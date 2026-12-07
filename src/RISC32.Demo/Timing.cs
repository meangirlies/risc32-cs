namespace Risc32.Demo;

/// <summary>Стоимость команд в тактах. Единственная таблица на весь процессор.</summary>
public static class Timing
{
    public const int InterruptEntryCost = 4;

    public static int Cost(Opcode op) => op switch
    {
        Opcode.Mul => 3,
        Opcode.Div or Opcode.Mod => 8,
        Opcode.Load or Opcode.Store or Opcode.Push or Opcode.Pop or Opcode.In or Opcode.Out => 2,
        Opcode.Call or Opcode.Callr or Opcode.Ret or Opcode.Iret => 3,
        _ => 1,
    };
}