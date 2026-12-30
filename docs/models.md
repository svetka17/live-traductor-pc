# Модели и зависимости

Имена и ссылки на конкретные ревизии с SHA-256 находятся в [скрипте загрузки](../scripts/Get-Models.ps1). Обе модели получены по HTTPS анонимно, хеши совпали с LFS. Для ручной проверки выполните `Get-FileHash .\models\* -Algorithm SHA256` из каталога приложения.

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

- Многоязычный [Whisper tiny](https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-tiny.bin) — 77 691 713 байт, MIT.
- [Helsinki-NLP OPUS-MT ES → RU](https://huggingface.co/Helsinki-NLP/opus-mt-es-ru) — Apache-2.0 согласно карточке исходной модели. Для локального эксперимента взяты [конвертированные ONNX-графы Xenova](https://huggingface.co/Xenova/opus-mt-es-ru/tree/268ccd60bde3cabde17068d482ca6930512f1a85) с INT8, словарём и source.spm, суммарно 114 702 555 байт. У конверсии отдельно не указана лицензия. Веса не распространяются. Все четыре файла получены без аккаунта, для ручной установки разместить в models/opus без вложенной папки onnx. В отличие от стандартного поиска по нескольким гипотезам здесь используется жадный декодер без кэша. Контролировать сокращения фраз и названия продуктов.
- Microsoft.ML.Tokenizers 2.0.0, Microsoft.ML.OnnxRuntime 1.23.2 и Managed, LLamaSharp.Backend.Vulkan 1.1.2, NAudio.Wasapi и Core 2.3.0 — MIT по nuspec и файлам лицензий NuGet. Проверять также third-party notices нативных библиотек.
- [GTX 1070](https://developer.nvidia.com/cuda/gpus/legacy) относится к Pascal, compute capability 6.1. [CUDA 13 исключила компиляцию под архитектуры до 7.5](https://developer.nvidia.com/blog/navigating-gpu-architecture-support-a-guide-for-nvidia-cuda-developers/). Для эксперимента выбран [Vulkan в llama.cpp](https://github.com/ggml-org/llama.cpp/blob/master/docs/build.md), без установки CUDA Toolkit. Совместимость с конкретным драйвером и скорость не подтверждены. На машине с несколькими GPU индекс 0 может принадлежать другой карте. ASR работает на CPU.

Уведомления для локальной сборки включают NAudio (© Mark Heath 2026), LLamaSharp (MIT, SciSharp STACK 2026), нативные пакеты LLamaSharp (Copyright 2023 The llama.cpp Authors. All rights reserved.), ggml и .NET Reactive. Соответствующие тексты лежат в docs/licenses в исходниках и notices в тестовом архиве. Сборщик также копирует доступные лицензии и сторонние уведомления из восстановленных пакетов, включая .NET Runtime и ONNX Runtime. Средства генерации QA не входят в ZIP.

Проверка таблиц импорта PE x64 (`objdump -p`) показала зависимости Whisper и llama.cpp CPU от MSVCP140, VCRUNTIME140, VCRUNTIME140_1 и VCOMP140, а ONNX Runtime дополнительно от MSVCP140_1. В комплект не добавлялись сторонние копии системных DLL. Поставка без установки Visual C++ на чистой Windows остаётся открытым условием. Успех на образе windows-2025 с библиотеками разработчика его не закрывает.

## OPUS EN → RU

[Оригинальная модель Helsinki-NLP](https://huggingface.co/Helsinki-NLP/opus-mt-en-ru/tree/38dc7d959c73074ee92f9e31a44ae8f942563679) помечена Apache-2.0. Для локального запуска используется [ONNX-конверсия Xenova](https://huggingface.co/Xenova/opus-mt-en-ru/tree/e050376e960175e8ddc5cff85025dc8436cddd68), отдельная лицензия в её метаданных не указана. Оба репозитория открыты без регистрации. Веса в сборку не включены. Все четыре файла анонимно получены и проверены по SHA-256. Папка `models/opus-en` содержит source.spm, vocab.json, encoder_model_quantized.onnx, decoder_model_quantized.onnx, всего 113 718 897 байт. Английский словарь имеет 62 518 элементов, старт декодера 62 517. Испанские файлы остаются в `models/opus`. Для ручного переноса не смешивать наборы.
