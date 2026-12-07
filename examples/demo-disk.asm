; Асинхронное чтение с диска: команда уходит диску, процессор считает дальше,
; по готовности приходит прерывание IRQ1 и обработчик ставит флаг.
.entry start

start:
    LDI  R1, handler
    OUT  0x09, R1          ; адрес обработчика IRQ1 (диск)
    LDI  R1, 1
    OUT  0x18, R1          ; диск: прерывание по завершению
    LDI  R1, 1
    OUT  0x11, R1          ; номер сектора (сектор 1 — это сама программа)
    LDI  R1, 4096
    OUT  0x12, R1          ; куда в памяти
    LDI  R1, 1
    OUT  0x10, R1          ; команда «читать»
    EI
    LDI  R2, 0             ; сколько итераций успели посчитать, пока диск работал
    LDI  R3, 1
    LDI  R6, done
work:
    ADD  R2, R2, R3
    LOAD R7, [R6]
    CMP  R7, R3
    JL   work
    DI
    HALT

handler:
    PUSH R0
    PUSH R1
    LDI  R0, done
    LDI  R1, 1
    STORE R1, [R0]
    POP  R1
    POP  R0
    IRET

done:
    .word 0