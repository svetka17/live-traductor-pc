# Модели и зависимости

## Установка без скрипта

В GUI выберите источник, языки и профиль, затем «Модели → Да». Сеть используется только для отсутствующих файлов после явного согласия. Известные размеры ограничивают загрузку, SHA-256 проверяется до переноса из временного .part. Существующие файлы не перезаписываются. Если модель повреждена, перенесите её из папки вручную.

Если PowerShell блокирует `Get-Models.ps1`, скачайте файлы через браузер. Все ссылки ниже ведут на закреплённые версии данных на Hugging Face. Запускать скрипт, менять политику Windows или входить в аккаунт не требуется.

### Декодеры KV Cache

Дополнение к четырём прежним файлам OPUS. Сохраните файл нужного языка рядом с `decoder_model_quantized.onnx`, оставив оба декодера. Для возврата к базовой схеме снимите флажок. При включении KV проверяются точные размеры и SHA-256 пяти файлов OPUS. При несовпадении приложение прекращает запуск этого режима, существующие файлы не перезаписываются.

| Дополнительный файл | SHA-256 |
|---|---|
| [`models/opus/decoder_with_past_model_quantized.onnx`](https://huggingface.co/Xenova/opus-mt-es-ru/resolve/268ccd60bde3cabde17068d482ca6930512f1a85/onnx/decoder_with_past_model_quantized.onnx) | `e45661b741c29deffac10e90913b2ce2810b11669c9124b3a79410eeab5f3f02` |
| [`models/opus-en/decoder_with_past_model_quantized.onnx`](https://huggingface.co/Xenova/opus-mt-en-ru/resolve/e050376e960175e8ddc5cff85025dc8436cddd68/onnx/decoder_with_past_model_quantized.onnx) | `7946cca821e951629360b4bd12e7965318f777c06c4f0d5443c82197b3b8f169` |

Оба репозитория Xenova публичны, gated=false по API. У исходных моделей Helsinki-NLP ES и EN указана Apache-2.0. У ONNX-конверсий отдельного значения license в метаданных нет. Эти графы в ZIP не распространяются. Проверены метаданные LFS, наличие записей и config.json, фактическое получение и запуск дополнительных весов ещё требуют локального теста. Размеры with_past в байтах составляют 55 760 002 для ES и 55 289 410 для EN. Ревизии совпадают со словарями, source.spm, энкодерами и обычными декодерами.

Проверенные по метаданным альтернативы `onnx/decoder_model_merged_quantized.onnx` в тех же ревизиях не используются. ES занимает 59 402 168 байт с SHA-256 `70fed4fafbc55053da784680b37745224210da4678fbaf69d92c1f6dec3f4e00`, EN занимает 58 931 576 байт с SHA-256 `7efefcd793a5663bc204224a92a123524f3dfe2ffad59e5f73d6734d1b11ad04`. Отдельный граф позволяет сохранить существующий первый проход и обойтись без управления ветвями и пустыми входами merged. Недостаток — одновременное хранение двух сессий декодера.

### Base + OPUS для EN → RU

1. Откройте папку с `LiveTraductor.exe`. Проверьте, есть ли в ней `models/ggml-base.bin`. Если Base + Hy уже работает, эту модель можно использовать повторно. Если файла нет, скачайте его из [таблицы общих файлов](#общие-файлы).
2. Внутри `models` создайте папку `opus-en`. Скачайте **четыре** файла из таблицы ниже (всего около 114 МБ). Если браузер открыл текст, используйте «Сохранить ссылку как…». Сохраните исходные имена без добавления `.txt` или `(1)`. В адресах двух файлов есть `onnx/`, но локально все четыре лежат непосредственно в `models/opus-en`.
3. [Сверьте SHA-256](#проверка-файлов) каждого файла, включая Whisper. Затем в приложении выберите «Английский» → «Русский», «Base + OPUS» и нажмите «Старт». Для Tiny + OPUS вместо Base нужен `models/ggml-tiny.bin`. Четыре файла перевода остаются теми же.

| Сохранить рядом с EXE по указанному пути | SHA-256 |
|---|---|
| [`models/opus-en/source.spm`](https://huggingface.co/Xenova/opus-mt-en-ru/resolve/e050376e960175e8ddc5cff85025dc8436cddd68/source.spm) | `16bebef1389a0b8ab452772c4e35b9e605e5713f8ac7baa71ca701394eaa086d` |
| [`models/opus-en/vocab.json`](https://huggingface.co/Xenova/opus-mt-en-ru/resolve/e050376e960175e8ddc5cff85025dc8436cddd68/vocab.json) | `5cf0d95d930d8d3e783c9e2f46a72f08b43a18060dab4ddefbcb66a733efedcb` |
| [`models/opus-en/encoder_model_quantized.onnx`](https://huggingface.co/Xenova/opus-mt-en-ru/resolve/e050376e960175e8ddc5cff85025dc8436cddd68/onnx/encoder_model_quantized.onnx) | `97f28d8295d231b7da721ded06fa8c034787df2122cd8f85b904abdc4d15bd53` |
| [`models/opus-en/decoder_model_quantized.onnx`](https://huggingface.co/Xenova/opus-mt-en-ru/resolve/e050376e960175e8ddc5cff85025dc8436cddd68/onnx/decoder_model_quantized.onnx) | `7e4e602c31130176b086cd4bf31d6d08d44a6a367617e910870e0ea3e5408574` |

### Проверка файлов

В Проводнике откройте папку с EXE, введите `cmd` в адресную строку и нажмите Enter. Для каждого файла выполните команду со своим путём из таблицы. Пример проверки набора Base + OPUS для EN → RU встроенной утилитой Windows.

```cmd
certutil -hashfile "models\ggml-base.bin" SHA256
certutil -hashfile "models\opus-en\source.spm" SHA256
certutil -hashfile "models\opus-en\vocab.json" SHA256
certutil -hashfile "models\opus-en\encoder_model_quantized.onnx" SHA256
certutil -hashfile "models\opus-en\decoder_model_quantized.onnx" SHA256
```

Сравните все 64 символа каждой суммы, регистр букв не важен. При несовпадении не используйте файл. Сохраните его отдельно и повторите загрузку по ссылке. Окно «Модели» проверяет только размер. Если загрузка ограничена правилами организации, обратитесь к администратору.

### Профили

Пути отсчитываются от папки с EXE. Нужна одна строка таблицы. Для полностью автономной установки можно перенести готовую проверенную папку `models` с другого компьютера.

| Профиль | Распознавание в `models/` | Перевод |
|---|---|---|
| `OpusEn` | `ggml-base.bin` | все 4 файла `models/opus-en/` |
| `TinyEn` | `ggml-tiny.bin` | все 4 файла `models/opus-en/` |
| `Opus` | `ggml-base.bin` | все 4 файла `models/opus/` |
| `Tiny` | `ggml-tiny.bin` | все 4 файла `models/opus/` |
| `Hy` | `ggml-base.bin` | `models/Hy-MT3-1.8B-Q4_K_M.gguf` |
| `BaseAsr` | `ggml-base.bin` | без перевода |
| `TinyAsr` | `ggml-tiny.bin` | без перевода |
| `EnglishBase` | `ggml-base.en.bin` | все 4 файла `models/opus-en/` |
| `EnglishTiny` | `ggml-tiny.en.bin` | все 4 файла `models/opus-en/` |
| `EnglishBaseAsr` | `ggml-base.en.bin` | без перевода |
| `EnglishTinyAsr` | `ggml-tiny.en.bin` | без перевода |
| `Small` | `ggml-small-q5_1.bin` | 4 файла `models/opus/` |
| `SmallEn` | `ggml-small-q5_1.bin` | 4 файла `models/opus-en/` |
| `EnglishSmall` | `ggml-small.en-q5_1.bin` | 4 файла `models/opus-en/` |
| `SmallHy` | `ggml-small-q5_1.bin` | `models/Hy-MT3-1.8B-Q4_K_M.gguf` |
| `EnglishSmallHy` | `ggml-small.en-q5_1.bin` | тот же Hy, только из EN |
| `SmallAsr` | `ggml-small-q5_1.bin` | без перевода |
| `EnglishSmallAsr` | `ggml-small.en-q5_1.bin` | без перевода |
| `All` | шесть файлов Whisper | Hy и обе папки OPUS, всего 15 файлов вместе с Whisper |

### Общие файлы

[Ссылки и SHA-256 для Small и Small.en](#контекст-и-кандидаты-для-лекций).

| Сохранить рядом с EXE по указанному пути | SHA-256 |
|---|---|
| [`models/Hy-MT3-1.8B-Q4_K_M.gguf`](https://huggingface.co/tencent/Hy-MT3-1.8B-GGUF/resolve/02969629feae5b30a9c084179517a5de188f8862/Hy-MT3-1.8B-Q4_K_M.gguf) | `bae6e591103654ff43ef0de7d1492f6e6df1f955505f6bb2cc52e86fc399a942` |
| [`models/ggml-base.bin`](https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base.bin) | `60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe` |
| [`models/ggml-tiny.bin`](https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-tiny.bin) | `be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21` |
| [`models/ggml-base.en.bin`](https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base.en.bin) | `a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002` |
| [`models/ggml-tiny.en.bin`](https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-tiny.en.bin) | `921e4cf8686fdd993dcd081a5da5b6c365bfde1162e72b08d75ac75289920b1f` |

### Перевод ES → RU

Имена совпадают с английским набором. У испанского набора своя папка `models/opus` и другие контрольные суммы.

| Сохранить рядом с EXE по указанному пути | SHA-256 |
|---|---|
| [`models/opus/source.spm`](https://huggingface.co/Xenova/opus-mt-es-ru/resolve/268ccd60bde3cabde17068d482ca6930512f1a85/source.spm) | `b309d8a58c506172b66c39fdd552a89792f3fb256f09e0e9a3dbfc0faefa636f` |
| [`models/opus/vocab.json`](https://huggingface.co/Xenova/opus-mt-es-ru/resolve/268ccd60bde3cabde17068d482ca6930512f1a85/vocab.json) | `d81cea81bca9898107f3eb07dfaed23252d4f922dec7552af7039a821a756db1` |
| [`models/opus/encoder_model_quantized.onnx`](https://huggingface.co/Xenova/opus-mt-es-ru/resolve/268ccd60bde3cabde17068d482ca6930512f1a85/onnx/encoder_model_quantized.onnx) | `04702c95f2380c074b9458735fffe44b095ef1a7632f0e13a7f7c7440d995241` |
| [`models/opus/decoder_model_quantized.onnx`](https://huggingface.co/Xenova/opus-mt-es-ru/resolve/268ccd60bde3cabde17068d482ca6930512f1a85/onnx/decoder_model_quantized.onnx) | `648cc96da4127a7ad9623e0d7f6da5c103a4438c64c697cb4fe9ff76148f7819` |

## Лицензии и зависимости

Имена, ссылки на конкретные ревизии и SHA-256 также закреплены в [загрузчике](../scripts/Get-Models.ps1).

| Компонент | Назначение | Условия |
|---|---|---|
| [Hy-MT3 1.8B](https://huggingface.co/tencent/Hy-MT3-1.8B-GGUF), Hy-MT3-1.8B-Q4_K_M.gguf, 1 348 432 160 байт | Локальный перевод. Проверяется ES → RU, отдельный запрос без истории, жадное декодирование | [Apache-2.0](https://huggingface.co/tencent/Hy-MT3-1.8B-GGUF/blob/main/LICENSE.txt) |
| [Whisper base](https://huggingface.co/ggerganov/whisper.cpp), ggml-base.bin, 147 951 465 байт | Многоязычное распознавание, язык задан вручную | [MIT, включая веса](https://github.com/openai/whisper#license) |
| [LLamaSharp](https://github.com/SciSharp/LLamaSharp) и Backend.Cpu 1.1.2, [llama.cpp](https://github.com/ggml-org/llama.cpp) | CPU, GGUF | MIT |
| [Whisper.net](https://github.com/sandrohanea/whisper.net) и Runtime 1.9.6, [whisper.cpp](https://github.com/ggml-org/whisper.cpp) | CPU, GGML | MIT |
| [.NET](https://github.com/dotnet/runtime), транзитивные пакеты NuGet первой сборки | Проверены nuspec и файл LICENSE Whisper.net | MIT, учесть ThirdPartyNotices |

Веса в Git и сборку не входят. При перепоставке сохранять копии лицензий и уведомления авторов, для Apache также применимые NOTICE и сведения об изменениях. Перед внешним распространением ZIP собрать тексты лицензий всех бинарных компонентов и проверить право поставки нативных зависимостей. Лицензию собственного кода выбирает владелец.

В импортируемых DLL Windows x64 обнаружены MSVCP140, VCRUNTIME140, VCRUNTIME140_1 и VCOMP140. Нужна проверка на чистой Windows и решение по локальному размещению разрешённых компонентов либо статической сборке. Ускорение NVIDIA пока выключено, VRAM не измерялась.

## Дополнительные профили

- Whisper base.en (147 964 211 байт) и tiny.en (77 704 715 байт) предназначены для английского. [MIT для кода и весов Whisper](https://github.com/openai/whisper#license). Веса загружаются отдельно без регистрации.
- [Whisper.net.Runtime.Vulkan 1.9.6](https://www.nuget.org/packages/Whisper.net.Runtime.Vulkan/1.9.6) для Windows x64, MIT. Отдельный процесс изолирует выбор нативной библиотеки от CPU. [NVIDIA указывает GTX 1070 в списке Pascal с Vulkan](https://developer.nvidia.com/vulkan-driver). Требуется совместимый драйвер. В таблице импортов DLL Vulkan проверены зависимости от vulkan-1.dll, VCOMP140, MSVCP140 и VCRUNTIME140/140_1. Поддержка API не гарантирует успешную загрузку этой библиотеки, использование конкретного устройства или выигрыш в скорости.

- Многоязычный [Whisper tiny](https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-tiny.bin) — 77 691 713 байт, MIT.
- [Helsinki-NLP OPUS-MT ES → RU](https://huggingface.co/Helsinki-NLP/opus-mt-es-ru) — Apache-2.0 согласно карточке исходной модели. Для локального эксперимента взяты [конвертированные ONNX-графы Xenova](https://huggingface.co/Xenova/opus-mt-es-ru/tree/268ccd60bde3cabde17068d482ca6930512f1a85) с INT8, словарём и source.spm, суммарно 114 702 555 байт. У конверсии отдельно не указана лицензия. Веса не распространяются. Все четыре файла получены без аккаунта, для ручной установки разместить в models/opus без вложенной папки onnx. В отличие от стандартного поиска по нескольким гипотезам здесь по умолчанию используется жадный декодер без кэша. Контролировать сокращения фраз и названия продуктов.
- Microsoft.ML.Tokenizers 2.0.0, Microsoft.ML.OnnxRuntime 1.23.2 и Managed, LLamaSharp.Backend.Vulkan 1.1.2, NAudio.Wasapi и Core 2.3.0 — MIT по nuspec и файлам лицензий NuGet. Проверять также third-party notices нативных библиотек.
- [GTX 1070](https://developer.nvidia.com/cuda/gpus/legacy) относится к Pascal, compute capability 6.1. [CUDA 13 исключила компиляцию под архитектуры до 7.5](https://developer.nvidia.com/blog/navigating-gpu-architecture-support-a-guide-for-nvidia-cuda-developers/). Для эксперимента выбран [Vulkan в llama.cpp](https://github.com/ggml-org/llama.cpp/blob/master/docs/build.md), без установки CUDA Toolkit. Совместимость с конкретным драйвером и скорость не подтверждены. На машине с несколькими GPU индекс 0 может принадлежать другой карте. ASR работает на CPU.

Уведомления для локальной сборки включают NAudio (© Mark Heath 2026), LLamaSharp (MIT, SciSharp STACK 2026), нативные пакеты LLamaSharp (Copyright 2023 The llama.cpp Authors. All rights reserved.), ggml и .NET Reactive. Соответствующие тексты лежат в docs/licenses в исходниках и notices в тестовом архиве. Сборщик также копирует доступные лицензии и сторонние уведомления из восстановленных пакетов, включая .NET Runtime и ONNX Runtime. Средства генерации QA не входят в ZIP.

Проверка таблиц импорта PE x64 (`objdump -p`) показала зависимости Whisper и llama.cpp CPU от MSVCP140, VCRUNTIME140, VCRUNTIME140_1 и VCOMP140, а ONNX Runtime дополнительно от MSVCP140_1. В комплект не добавлялись сторонние копии системных DLL. Поставка без установки Visual C++ на чистой Windows остаётся открытым условием. Успех на образе windows-2025 с библиотеками разработчика его не закрывает.

## OPUS EN → RU

[Оригинальная модель Helsinki-NLP](https://huggingface.co/Helsinki-NLP/opus-mt-en-ru/tree/38dc7d959c73074ee92f9e31a44ae8f942563679) помечена Apache-2.0. Для локального запуска используется [ONNX-конверсия Xenova](https://huggingface.co/Xenova/opus-mt-en-ru/tree/e050376e960175e8ddc5cff85025dc8436cddd68), отдельная лицензия в её метаданных не указана. Оба репозитория открыты без регистрации. Веса в сборку не включены. Все четыре файла анонимно получены и проверены по SHA-256. Папка `models/opus-en` содержит source.spm, vocab.json, encoder_model_quantized.onnx, decoder_model_quantized.onnx, всего 113 718 897 байт. Английский словарь имеет 62 518 элементов, старт декодера 62 517. Испанские файлы остаются в `models/opus`. Для ручного переноса не смешивать наборы.

## Контекст и кандидаты для лекций

[Официальная карточка Hy-MT3](https://huggingface.co/tencent/Hy-MT3-1.8B#hy-mt3-translation-task-instruction-examples-chinese-english-comparison) содержит примеры Terminology и Structured Data 2. В эксперименте использован второй формат с отдельными полями фона и текущего текста. Предыдущий перевод хранится для проверки буквального повтора и не передаётся в запрос. Если модель возвращает известные метки или прошлый перевод целиком, выполняется одна попытка без фона. Перефразированные повторы возможны. При включённом контексте Hy корректируется только написание известных названий во входе перевода, без изменения текста Whisper. История отмечает отсутствие известных названий в переводе, включая SQL Server, OpenText Content Server, SAP, Python, Oracle, WebReports, Terraform, Cloudflare, Word2Vec, C# и .NET. Такое предупреждение возможно при корректной транслитерации.

[Метаданные Whisper GGML](https://huggingface.co/api/models/ggerganov/whisper.cpp/revision/5359861c739e955e79d9a303bcbc70fb988958b1?blobs=true) указывают MIT, открытый доступ и следующие LFS SHA-256. Это экспериментальные профили для явной установки через окно «Модели». Файлы не включены в комплект, значения из метаданных не проверялись на скачанных весах. Сравнивать при одинаковой подаче WAV с Base на CPU и Vulkan, отдельно измерять WER, отрицания, имена, память и задержку.

| Файл | Байт | SHA-256 из метаданных |
|---|---:|---|
| [`models/ggml-small-q5_1.bin`](https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-small-q5_1.bin) | 190085487 | `ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb` |
| [`models/ggml-small.en-q5_1.bin`](https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-small.en-q5_1.bin) | 190098681 | `bfdff4894dcb76bbf647d56263ea2a96645423f1669176f4844a1bf8e478ad30` |
