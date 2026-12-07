; Таймер: прерывание каждые 40 тактов. Обработчик считает срабатывания в памяти,
; а основная программа тем временем считает сумму и ждёт пятого срабатывания.
.entry start

start:
    LDI  R1, handler
    OUT  0x08, R1         ; адрес обработчика IRQ0 (таймер)
    LDI  R1, 40
    OUT  0x01, R1         ; период таймера: 40 тактов
    LDI  R1, 1
    OUT  0x00, R1         ; запуск таймера
    EI                    ; разрешить прерывания
    LDI  R2, 0            ; сумма
    LDI  R3, 1            ; текущее число
    LDI  R4, 1            ; единица
    LDI  R5, 5            ; сколько срабатываний ждём
    LDI  R6, counter
work:
    ADD  R2, R2, R3       ; полезная работа
    ADD  R3, R3, R4
    LOAD R7, [R6]         ; сколько раз сработал таймер
    CMP  R7, R5
    JL   work
    DI
    HALT

handler:
    PUSH R0               ; обработчик сам сохраняет регистры, которые трогает
    PUSH R1
    LDI  R0, counter
    LOAD R1, [R0]
    INC  R1, R1
    STORE R1, [R0]
    POP  R1
    POP  R0
    IRET

counter:
    .word 0