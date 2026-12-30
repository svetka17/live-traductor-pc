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
