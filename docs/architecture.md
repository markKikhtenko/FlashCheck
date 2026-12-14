# Архитектура FlashCheck

FlashCheck разделён на переносимое диагностическое ядро, Windows-адаптеры и WPF-интерфейс.

```text
FlashCheck.App
  ├─ ViewModels / Services / Controls
  ├─ FlashCheck.Windows
  │    ├─ Discovery / Identification / SMART
  │    ├─ raw и файловый I/O
  │    └─ форматирование / UAC
  └─ FlashCheck.Core
       ├─ DiagnosticEngine
       ├─ стратегии проверки
       ├─ SafetyRules / HealthAssessor
       └─ история / отчёты / эмуляторы
```

## Диагностический сеанс

1. Windows-слой формирует неизменяемый снимок `DeviceInfo`.
2. `SafetyRules` блокирует неподходящие или системные устройства.
3. Непосредственно перед записью `IDeviceAccess` повторно проверяет идентичность устройства.
4. `DiagnosticEngine` выбирает стратегию по `DiagnosticMode`.
5. Стратегия пишет прогресс, карту, скорости и журнал в потокобезопасный `RunContext`.
6. Интерфейс читает неизменяемые `RunSnapshot`, а итог сохраняется в SQLite.
7. `HealthAssessor` формирует вердикт `PASS`, `WARNING`, `FAIL`, `FAKE` или `INCONCLUSIVE`.

## Тестирование

Тесты используют `EmulatedBlockDevice` и fault injection. Это позволяет воспроизводить поддельную ёмкость, порчу данных, I/O-ошибки, защиту от записи, отключение устройства и ограничение свободного места без доступа к физическому диску.
