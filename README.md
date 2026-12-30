# LiveTraductor Desktop

Прототип локального перевода ES → RU на CPU. Целевая платформа Windows x64. [План, ограничения и критерии проверки](docs/plan.md) · [Модели и лицензии](docs/models.md) · [Измерения и примеры ошибок](docs/measurements.md).

Пока это консоль для проверки одного высказывания. Числа могут теряться при распознавании. Проверяйте их по исходному звуку. Захват устройств и окна субтитров ещё в плане.

## Сборка и запуск

PowerShell из корня репозитория. Для сборки нужен .NET 10 SDK. У готовой сборки есть собственный .NET. Нативные DLL пока требуют наличия Visual C++ x64 и OpenMP, переносимость на чистую Windows ещё проверяется.

```powershell
dotnet publish .\src\LiveTraductor.csproj -c Release -r win-x64 --self-contained true -o .\artifacts\app
.\scripts\Get-Models.ps1 -AppDir .\artifacts\app
Set-Location .\artifacts\app
.\LiveTraductor.exe --text "Buenos días. La reunión empieza a las diez." --repeat 3
```

Сеть нужна при подготовке. Скрипт загружает две модели (~1,5 ГБ), сверяет SHA-256, не заменяет имеющиеся файлы. Можно вручную перенести проверенные файлы в папку `models` рядом с EXE. Запускать можно из другого каталога. Для приватного текста запустите без аргументов и введите одну строку в консоль, чтобы фраза не попала в историю команд. Результат выводится в stdout. В stderr идут метрики без содержания разговора.

## Одна реплика из WAV

Из папки с EXE подайте короткую фразу в формате RIFF WAV PCM16, моно, 16000 Гц, не более 30 секунд. Ни микрофон, ни звук системы на этом этапе не открываются.

```powershell
.\LiveTraductor.exe --wav .\prueba.wav --transcribe
.\LiveTraductor.exe --wav .\prueba.wav --repeat 3
```

Первая команда выводит только строку ES и требует только ggml-base.bin. Вторая выдаёт ES и RU для каждого повтора. Тишина с пиком до 0,001 полной шкалы пропускается до загрузки моделей. Это простой порог для теста, VAD для реальной комнаты предстоит проверить.

- `asr_load_ms`, `mt_load_ms` — создание движков. Часть инициализации может попасть в первый проход.
- `first_segment_ms` — первый непустой сегмент после начала обработки готового массива (-1, если нет), `asr_ms` — вся расшифровка, `mt_ms` — перевод с выводом, `elapsed_ms` — проход без подготовки.
- `total_ms` — накопленное время от старта программы, включая ввод и чтение файла. `peak_mib` — пик рабочего набора процесса с начала запуска. Повторы используют уже загруженные модели.

Для тестов разработчика вернитесь в корень репозитория. Эти команды создают синтетические записи. Python нужен только для QA.

```powershell
python -m pip install espeakng-loader==0.2.4 imageio-ffmpeg==0.6.0
python .\qa\synthesize.py .\artifacts\app\prueba.wav
python .\qa\synthesize.py .\artifacts\app\saludo.wav --greeting
python .\qa\check.py .\artifacts\app\LiveTraductor.exe .\artifacts\app\prueba.wav .\artifacts\app\saludo.wav
```

Без обоих путей к WAV тесты выполняются без инференса. Ключ `--short` после имени создаваемого файла генерирует сокращённую фразу для проверки ошибки распознавания чисел. Используйте новое имя, скрипт не перезаписывает запись.

## Прогретая сессия и выбор движков

Для сравнения подготовьте дополнительные модели один раз из корня репозитория. `-Profile Tiny` скачивает только Whisper tiny и OPUS, `Opus` — base и OPUS, `All` — оба варианта и Hy. Без параметров остаются base и Hy.

```powershell
.\scripts\Get-Models.ps1 -AppDir .\artifacts\app -Profile All
Set-Location .\artifacts\app
.\LiveTraductor.exe --opus --session
```

Дождитесь `ready=1`. Вводите испанские фразы по одной на строку. Пустая строка или конец ввода завершает процесс. Для WAV используйте `--wav-session` и вводите по одному пути без кавычек, можно добавить `--transcribe`. Записи обрабатываются по очереди. Нагрузка прогрева учитывается отдельно в `asr_warm_ms`, `mt_warm_ms`. Предыдущие реплики в запрос не включаются.

| Первый аргумент | Распознавание | Перевод |
|---|---|---|
| `--hy` (обычно) | Whisper base | Hy-MT3 CPU |
| `--vulkan` | Whisper base CPU | Hy-MT3, запрос Vulkan0, при ошибке загрузки повтор на CPU |
| `--opus` | Whisper base | OPUS-MT ES → RU INT8 CPU |
| `--tiny` | Whisper tiny | OPUS-MT ES → RU INT8 CPU |

```powershell
.\LiveTraductor.exe --tiny --wav .\saludo.wav --repeat 2
.\LiveTraductor.exe --vulkan --text "Buenos días." --repeat 2
```

Для сравнения GPU с CPU повторите вторую команду с `--hy`. Вариант Vulkan экспериментальный. Проверьте драйвер, загрузку GPU и выделенную видеопамять в диспетчере задач. При `fallback=CPU` либо сбое запуска используйте `--hy`. Само сообщение `mt_requested=Vulkan0` не доказывает аппаратное ускорение.
