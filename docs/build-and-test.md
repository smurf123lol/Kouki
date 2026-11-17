# Сборка и тесты

Источник: AGENTS.md до T135 (раздел «Сборка и тесты», строки 134–158). Ниже добавлены
офлайн-окружение, `--artifacts-path` и приёмочные прогоны на сервере.

## Сборка и тесты

```powershell
dotnet restore Kouki.slnx -m:1 -nodeReuse:false
dotnet build   Kouki.slnx --no-restore -m:1 -nodeReuse:false     # 0 ошибок — норма
```

- **Офлайн-окружение:** `dotnet restore` без флагов может падать молча («Ошибок: 0», код 1) —
  это многонодовый MSBuild, которому запрещены named pipes. Всегда `-m:1 -nodeReuse:false`.
- **Тесты:** на Linux/сервере и в CI — обычный `dotnet test`, `[Theory]` разрешены и исполняются
  (на 17.11.2026 — **684 теста** на ветке T133). В песочнице Windows `dotnet test` недоступен
  (testhost падает на `OpenProcess`), там вспомогательный раннер `_scratch\testrun`, запуск
  `dotnet _scratch\testrun\bin\Debug\net10.0\Kouki.Tests.Runner.dll`. Он исполняет только
  `[Fact]`, поэтому тест, который должен идти и на Windows, пиши `[Fact]` с циклом внутри.
- **После переноса сборок** (`AssemblyName`, новые проекты) чисти `_scratch\testrun\bin` и
  `obj`: иначе раннер падает `FileNotFoundException` на старой копии.
- **Добавил новый файл тестов — пересобери раннер** (`dotnet build _scratch\testrun\testrun.csproj`):
  он держит свою копию `Kouki.Tests.dll`, и без пересбора новые тесты молча не попадут в прогон.
- **Распознавание речи** включается флагом и требует его и на restore, и на build:
  `dotnet restore Kouki.Kagedama.Api\Kouki.Kagedama.Api.csproj -p:KoukiEnableSherpa=true -m:1 -nodeReuse:false`,
  затем `dotnet build … --no-restore -p:KoukiEnableSherpa=true -m:1 -nodeReuse:false`.
  Готовая команда — `tools\run-server.ps1` (собирает с флагом и поднимает сервер).
- **Модели** (`models\asr`, `models\tts`) не коммитятся, качаются
  `scripts\fetch-asr-model.ps1` и `scripts\fetch-tts-model.ps1`.


### Артефакты и сервер

- В основном дереве/на сервере прогоны идут с `--artifacts-path`, иначе MSB3374
  по чужому каталогу `obj/`:

```bash
dotnet build Kouki.slnx --artifacts-path ../_scratch/artifacts-t135 -m:1 -nodeReuse:false
dotnet test Kouki.Tests/Kouki.Tests.csproj --artifacts-path ../_scratch/test-artifacts-t135
```

- `--no-build` вместе с `--artifacts-path` может взять устаревший бинарь из каталога
  артефактов — для приёмки так не запускать: сначала пересборка, затем тест.
