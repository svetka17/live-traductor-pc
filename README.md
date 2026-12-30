# LiveTraductor Desktop

Прототип локального перевода ES → RU на CPU. Целевая платформа Windows x64. [План, ограничения и критерии проверки](docs/plan.md) · [Модели и лицензии](docs/models.md).

## Сборка и запуск

PowerShell из корня репозитория. Для сборки нужен .NET 10 SDK. У готовой сборки есть собственный .NET. Нативные DLL пока требуют наличия Visual C++ x64 и OpenMP, переносимость на чистую Windows ещё проверяется.

```powershell
dotnet publish .\src\LiveTraductor.csproj -c Release -r win-x64 --self-contained true -o .\artifacts\app
.\scripts\Get-Models.ps1 -AppDir .\artifacts\app
Set-Location .\artifacts\app
.\LiveTraductor.exe --text "Buenos días. La reunión empieza a las diez." --repeat 3
```

Сеть нужна при подготовке. Скрипт загружает две модели (~1,5 ГБ), сверяет SHA-256, не заменяет имеющиеся файлы. Можно вручную перенести проверенные файлы в папку `models` рядом с EXE. Запускать можно из другого каталога. Для приватного текста запустите без аргументов и введите одну строку в консоль, чтобы фраза не попала в историю команд. Результат выводится в stdout. В stderr идут метрики без содержания разговора.
