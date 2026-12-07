using Risc32.Demo;
using System.Text;

namespace RISC32.Demo.Tests;

[TestClass]
public class AssemblerTests
{
    private readonly Assembler32 _assembler = new();

    [TestMethod]
    public void TwoPassAssembler_ResolvesEntryForwardAndBackwardLabels()
    {
        ProgramImage image = _assembler.Assemble("""
            data:  .word 0xFFFFFFFF
            .entry start
            start: LDI R2, data
                   CALL worker
                   HALT
            worker: JMP start
            """, "labels.asm");

        Assert.AreEqual((uint)1, image.EntryPoint);
        Assert.AreEqual((uint)0, image.Symbols["DATA"]);
        Assert.AreEqual(0, Instruction32.Decode(image.Words[1]).Immediate);
        Assert.AreEqual(1, Instruction32.Decode(image.Words[2]).Immediate);
        Assert.AreEqual(-4, Instruction32.Decode(image.Words[4]).Immediate);
        Assert.AreEqual("labels.asm", image.SourceMap[2].SourceName);
    }

    [TestMethod]
    public void NumbersAndMemorySyntax_SupportAllDocumentedForms()
    {
        ProgramImage image = _assembler.Assemble("""
            LDI R1, 0b1010
            STORE R1, [R2 + 0x10]
            LOAD R3, [r2 - 2]
            .word -1
            .word 4294967295
            """);

        Assert.AreEqual(10, Instruction32.Decode(image.Words[0]).Immediate);
        Assert.AreEqual(16, Instruction32.Decode(image.Words[1]).Immediate);
        Assert.AreEqual(-2, Instruction32.Decode(image.Words[2]).Immediate);
        Assert.AreEqual(uint.MaxValue, image.Words[3]);
        Assert.AreEqual(uint.MaxValue, image.Words[4]);
    }

    [TestMethod]
    [DataRow("same: NOP\nsame: HALT", "повторно")]
    [DataRow("JMP nowhere", "Неизвестная метка")]
    [DataRow("LDI R16, 1", "регистр")]
    [DataRow("LDI R0, 999999", "20 бит")]
    [DataRow("WHAT R0", "Неизвестная команда")]
    [DataRow("LOAD R0, R1", "адрес вида")]
    public void InvalidSource_ReportsLineAndSourceText(string source, string expected)
    {
        CpuException exception = Assert.ThrowsExactly<CpuException>(() => _assembler.Assemble(source, "bad.asm"));
        Assert.AreEqual(CpuError.Assembly, exception.Kind);
        StringAssert.Contains(exception.ToString(), "bad.asm:");
        StringAssert.Contains(exception.Message, expected);
        Assert.IsFalse(string.IsNullOrWhiteSpace(exception.SourceText));
    }

    [TestMethod]
    public void EntryMustPointInsideImage()
    {
        CpuException exception = Assert.ThrowsExactly<CpuException>(() =>
            _assembler.Assemble(".entry 10\nHALT", "entry.asm"));
        StringAssert.Contains(exception.Message, "не указывает");
    }

    [TestMethod]
    public void EquDirective_DefinesConstantWithoutTakingProgramSpace()
    {
        ProgramImage image = _assembler.Assemble("""
            .equ BUFFER_SIZE, 100
            .equ BUFFER_START, 20
            LDI R1, BUFFER_SIZE
            .word BUFFER_START
            HALT
            """);

        Assert.AreEqual(3, image.Words.Count);
        Assert.AreEqual((uint)100, image.Symbols["BUFFER_SIZE"]);
        Assert.AreEqual((uint)20, image.Symbols["BUFFER_START"]);
        Assert.AreEqual(100, Instruction32.Decode(image.Words[0]).Immediate);
        Assert.AreEqual((uint)20, image.Words[1]);
    }

    [TestMethod]
    public void Expressions_ResolveSymbolsWithAdditionAndSubtraction()
    {
        ProgramImage image = _assembler.Assemble("""
            .equ BASE, 100
            LDI R1, BASE + 4
            LDI R2, BASE - 4
            .word BASE + 10
            .word BASE - 10
            """);

        Assert.AreEqual(104, Instruction32.Decode(image.Words[0]).Immediate);
        Assert.AreEqual(96, Instruction32.Decode(image.Words[1]).Immediate);
        Assert.AreEqual(110u, image.Words[2]);
        Assert.AreEqual(90u, image.Words[3]);
    }

    [TestMethod]
    public void Expressions_ResolveLabelsWithAdditionAndSubtraction()
    {
        ProgramImage image = _assembler.Assemble("""
            .word target + 1
            .word target - 1
            NOP
            target: HALT
            """);

        Assert.AreEqual(4u, image.Words[0]);
        Assert.AreEqual(2u, image.Words[1]);
    }

    [TestMethod]
    public void OrgDirective_ReservesAddressSpaceAndPlacesLabelsCorrectly()
    {
        ProgramImage image = _assembler.Assemble("""
            .equ CODE_START, 8
            start: .org CODE_START
            HALT
            """);

        Assert.AreEqual(9, image.Words.Count);
        Assert.AreEqual((uint)8, image.EntryPoint);
        Assert.AreEqual((uint)8, image.Symbols["start"]);
        Assert.IsTrue(image.SourceMap.ContainsKey(8));
        Assert.IsFalse(image.SourceMap.ContainsKey(0));
        Assert.AreEqual((uint)0, image.Words[0]);
        Assert.AreEqual((uint)0, image.Words[7]);
        var cpu = new Cpu32();
        cpu.Load(image);

        Assert.AreEqual((uint)8, cpu.State.Pc);
        Assert.AreEqual(image.Words[8], cpu.Memory.Read(8));
    }

    [TestMethod]
    public void OrgDirective_ForwardJumpUsesActualAddress()
    {
        ProgramImage image = _assembler.Assemble("""
            JMP target
            .org 10
            target: HALT
            """);

        Assert.AreEqual(11, image.Words.Count);
        Assert.AreEqual((uint)0, image.EntryPoint);
        Assert.AreEqual((uint)10, image.Symbols["target"]);
        Assert.AreEqual(9, Instruction32.Decode(image.Words[0]).Immediate);
    }

    [TestMethod]
    public void OrgDirective_CannotMoveBackwards()
    {
        CpuException exception = Assert.ThrowsExactly<CpuException>(() =>
            _assembler.Assemble("""
                NOP
                .org 0
                HALT
                """, "backward-org.asm"));

        Assert.AreEqual(CpuError.Assembly, exception.Kind);
        StringAssert.Contains(exception.Message, "назад");
        StringAssert.Contains(exception.ToString(), "backward-org.asm:");
    }

    [TestMethod]
    public void OrgDirective_CannotExceedMemoryAddressRange()
    {
        CpuException exception = Assert.ThrowsExactly<CpuException>(() =>
            _assembler.Assemble(".org 65536\nHALT", "large-org.asm"));

        Assert.AreEqual(CpuError.Assembly, exception.Kind);
        StringAssert.Contains(exception.Message, "0..65535");
    }

    [TestMethod]
    public void EntryCannotPointIntoOrgReservedSpace()
    {
        CpuException exception = Assert.ThrowsExactly<CpuException>(() =>
            _assembler.Assemble("""
                .entry 3
                .org 5
                HALT
                """));

        Assert.AreEqual(CpuError.Assembly, exception.Kind);
        StringAssert.Contains(exception.Message, "не указывает");
    }

    [TestMethod]
    public void StringDirective_PacksUtf8BytesAndAddsNullTerminator()
    {
        ProgramImage image = _assembler.Assemble("""
            text: .string "Hi"
            HALT
            """);

        Assert.AreEqual(2, image.Words.Count);
        Assert.AreEqual((uint)0x00006948, image.Words[0]);
        Assert.AreEqual((uint)0, image.Symbols["text"]);
        Assert.IsTrue(image.SourceMap.ContainsKey(0));
        Assert.IsTrue(image.SourceMap.ContainsKey(1));
    }

    [TestMethod]
    public void StringDirective_SupportsUtf8AndMultipleWords()
    {
        ProgramImage image = _assembler.Assemble("""
            text: .string "Привет"
            HALT
            """);

        byte[] expected = Encoding.UTF8.GetBytes("Привет\0");
        int expectedWordCount = (expected.Length + 3) / 4;

        Assert.AreEqual(expectedWordCount + 1, image.Words.Count);
        Assert.AreEqual((uint)0, image.Symbols["text"]);

        for (int i = 0; i < expectedWordCount; i++)
        {
            uint expectedWord = 0;

            for (int j = 0; j < 4; j++)
            {
                int byteIndex = i * 4 + j;
                if (byteIndex < expected.Length)
                    expectedWord |= (uint)expected[byteIndex] << (j * 8);
            }

            Assert.AreEqual(expectedWord, image.Words[i]);
            Assert.IsTrue(image.SourceMap.ContainsKey((uint)i));
        }
    }

    [TestMethod]
    public void StringDirective_PreservesCommasAndSemicolonsInsideString()
    {
        ProgramImage image = _assembler.Assemble("""
            .string "A,B;C"
            HALT
            """);

        byte[] expected = Encoding.UTF8.GetBytes("A,B;C\0");
        Assert.AreEqual((expected.Length + 3) / 4 + 1, image.Words.Count);
    }

    [TestMethod]
    public void StringDirective_SupportsEscapeSequences()
    {
        ProgramImage image = _assembler.Assemble("""
            .string "A\nB\t\"C\"\\"
            HALT
            """);

        byte[] expected = Encoding.UTF8.GetBytes("A\nB\t\"C\"\\\0");
        int expectedWordCount = (expected.Length + 3) / 4;

        Assert.AreEqual(expectedWordCount + 1, image.Words.Count);
    }

    [TestMethod]
    public void StringDirective_AdvancesAddressesForFollowingLabels()
    {
        ProgramImage image = _assembler.Assemble("""
            text: .string "Hello"
            next: HALT
            JMP next
            """);

        Assert.AreEqual((uint)0, image.Symbols["text"]);
        Assert.AreEqual((uint)2, image.Symbols["next"]);
        Assert.AreEqual(4, image.Words.Count);
        Assert.AreEqual(-2, Instruction32.Decode(image.Words[3]).Immediate);
    }

    [TestMethod]
    public void StringDirective_EmptyStringOccupiesOneWord()
    {
        ProgramImage image = _assembler.Assemble("""
            .string ""
            HALT
            """);

        Assert.AreEqual(2, image.Words.Count);
        Assert.AreEqual((uint)0, image.Words[0]);
    }

    [TestMethod]
    public void StringDirective_RejectsInvalidStringLiteral()
    {
        string[] invalidSources =
        [
            ".string Hello",
            ".string \"Hello",
            ".string \"Hello\" extra",
            ".string \"Hello\\q\""
        ];

        foreach (string source in invalidSources)
        {
            CpuException exception = Assert.ThrowsExactly<CpuException>(
                () => _assembler.Assemble(source, "bad-string.asm"));

            Assert.AreEqual(CpuError.Assembly, exception.Kind);
            StringAssert.Contains(exception.ToString(), "bad-string.asm:");
        }
    }

    [TestMethod]
    public void StringDirective_LoadedProgramContainsExpectedBytes()
    {
        ProgramImage image = _assembler.Assemble("""
            message: .string "Hi"
            HALT
            """);

        var cpu = new Cpu32();
        cpu.Load(image);

        uint word = cpu.Memory.Read(image.Symbols["message"]);

        Assert.AreEqual((uint)0x00006948, word);
        Assert.AreEqual((byte)'H', (byte)(word & 0xFF));
        Assert.AreEqual((byte)'i', (byte)((word >> 8) & 0xFF));
        Assert.AreEqual((byte)0, (byte)((word >> 16) & 0xFF));
    }

    [TestMethod]
    public void IncludeDirective_IncludesWordsAndSymbols()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            string mainPath = Path.Combine(directory, "main.asm");
            File.WriteAllText(Path.Combine(directory, "data.asm"), """
                value: .word 123
                """);

            ProgramImage image = _assembler.Assemble("""
                .include "data.asm"
                HALT
                """, mainPath);

            Assert.AreEqual(123u, image.Words[0]);
            Assert.AreEqual(2, image.Words.Count);
            Assert.AreEqual(0u, image.Symbols["value"]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void IncludeDirective_SupportsNestedRelativePaths()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "parts"));

        try
        {
            string mainPath = Path.Combine(directory, "main.asm");
            File.WriteAllText(
                Path.Combine(directory, "parts", "first.asm"),
                ".include \"second.asm\"");

            File.WriteAllText(
                Path.Combine(directory, "parts", "second.asm"),
                "nested_value: .word 456");

            ProgramImage image = _assembler.Assemble("""
                .include "parts/first.asm"
                HALT
                """, mainPath);

            Assert.AreEqual(456u, image.Words[0]);
            Assert.AreEqual(0u, image.Symbols["nested_value"]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void IncludeDirective_RejectsCircularIncludes()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            string mainPath = Path.Combine(directory, "main.asm");
            File.WriteAllText(Path.Combine(directory, "a.asm"), ".include \"b.asm\"");
            File.WriteAllText(Path.Combine(directory, "b.asm"), ".include \"a.asm\"");

            var exception = Assert.ThrowsExactly<CpuException>(() =>
                _assembler.Assemble("""
                    .include "a.asm"
                    HALT
                    """, mainPath));

            Assert.AreEqual(CpuError.Assembly, exception.Kind);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void Expressions_ResolveMemoryOffsetsWithAdditionAndSubtraction()
    {
        ProgramImage image = _assembler.Assemble("""
            .equ BASE, 12
            LOAD R1, [R2 + BASE + 4]
            STORE R1, [R2 + BASE - 4]
            """);

        Assert.AreEqual(16, Instruction32.Decode(image.Words[0]).Immediate);
        Assert.AreEqual(8, Instruction32.Decode(image.Words[1]).Immediate);
    }

    [TestMethod]
    public void Expressions_ResolveJumpTargetsWithAdditionAndSubtraction()
    {
        ProgramImage image = _assembler.Assemble("""
            JMP target + 1
            JMP target - 1
            NOP
            target: HALT
            """);

        Assert.AreEqual(3, Instruction32.Decode(image.Words[0]).Immediate);
        Assert.AreEqual(0, Instruction32.Decode(image.Words[1]).Immediate);
    }

}
