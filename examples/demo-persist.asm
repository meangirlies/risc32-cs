; Счётчик запусков хранится в секторе 20 диска и переживает перезапуск.
.equ SECTOR, 20
.equ BUFFER, 4096
.equ MAGIC, 0x1234
.entry start

start:
    LDI  R10, 0
    LDI  R13, 4              ; статус «диск занят»
    LDI  R7, 1
    LDI  R1, SECTOR
    OUT  0x11, R1
    LDI  R1, BUFFER
    OUT  0x12, R1
    OUT  0x10, R7            ; читаем сектор 20
    CALL wait_disk
    LDI  R6, BUFFER
    LOAD R2, [R6]            ; метка «сектор уже наш»
    LDI  R3, MAGIC
    CMP  R2, R3
    JZ   known
    STORE R3, [R6]           ; первый запуск: ставим метку и обнуляем счётчик
    LDI  R4, 0
    STORE R4, [R6 + 1]
known:
    LOAD R4, [R6 + 1]
    INC  R4, R4              ; ещё один запуск
    STORE R4, [R6 + 1]
    LDI  R1, SECTOR
    OUT  0x11, R1
    LDI  R1, BUFFER
    OUT  0x12, R1
    LDI  R1, 2
    OUT  0x10, R1            ; записываем сектор 20 обратно
    CALL wait_disk
    HALT                     ; R4 = номер запуска

wait_disk:
    IN   R9, 0x13
    CMP  R9, R13
    JZ   wait_disk
    RET