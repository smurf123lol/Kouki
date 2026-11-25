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
- **Тесты ядра:** на Linux/сервере и в CI — обычный `dotnet test`, `[Theory]` разрешены и исполняются
  (на 18.11.2026 после T149 — **475 тестов**; ядро без модулей, wake-телеметрии и слуха). Сквозные тесты ядро+модули —
  отдельный репозиторий `../kouki-integration-tests` (**252**), тесты модулей — в их репозиториях
  (`modules/kouki-module-*/tests`, всего 219: tasks 35, reminders 14, questions 8, journal 1,
  dashboard 20, obsidian 37, telemetry 61, un 43 (46 со сборкой sherpa)). В песочнице Windows `dotnet test` недоступен
  (testhost падает на `OpenProcess`), там вспомогательный раннер `_scratch\testrun`, запуск
  `dotnet _scratch\testrun\bin\Debug\net10.0\Kouki.Tests.Runner.dll`. Он исполняет только
  `[Fact]`, поэтому тест, который должен идти и на Windows, пиши `[Fact]` с циклом внутри.
- **После переноса сборок** (`AssemblyName`, новые проекты) чисти `_scratch\testrun\bin` и
  `obj`: иначе раннер падает `FileNotFoundException` на старой копии.
- **Добавил новый файл тестов — пересобери раннер** (`dotnet build _scratch\testrun\testrun.csproj`):
  он держит свою копию `Kouki.Tests.dll`, и без пересбора новые тесты молча не попадут в прогон.
- **Слух (T149) — модуль `un`**, в ядре его нет: ядро собирается и тестируется без `sherpa-onnx`.
  Модуль `un` без пакета собирается на 503-заглушках; рабочий слух — `dotnet test/build`
  в `modules/kouki-module-un` с `-p:KoukiEnableSherpa=true` (и на restore, и на build).
  Stage с рабочим слухом — `bash tools/stage-modules.sh --with-sherpa` (или `KOUKI_SHERPA=1`).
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

### Модули: сборка, тесты, stage

Ядро собирается и тестируется без модулей; модули — отдельные репозитории в `../modules/`:

```bash
# тесты модуля (из его репозитория)
cd ../modules/kouki-module-kuroishi
dotnet test kouki-module-kuroishi.slnx --artifacts-path ../../_scratch/art-kuroishi -m:1 -nodeReuse:false

# сквозные тесты ядро+модули (поднимают хост API/MCP с реальными модулями)
cd ../kouki-integration-tests
dotnet test Kouki.IntegrationTests.slnx --artifacts-path ../_scratch/art-integration -m:1 -nodeReuse:false

# stage: publish всех модулей в <stage>/<id>/<version> (по умолчанию _scratch/modules-stage)
bash tools/stage-modules.sh
# деплой: stage + deploy-module.sh для каждого модуля (прод-каталог /opt/kouki/modules)
bash deploy/deploy-all-modules.sh --keep-old
```

- Модули ссылаются на ядро через `../../Kouki/<lib>.csproj` (свойство `KoukiRoot`); сборка
  модуля требует чекаута ядра рядом. После мержа ядра в master `KoukiRoot` по умолчанию верен.
- Живой смоук: Api с `Kouki__ModulesPath=<stage>` и `Kouki__EnabledModules=...`; без
  `ModulesPath` ядро стартует с пустым `health.modules` (штатное состояние). Слух требует
  загруженного `un` и stage, собранного с `--with-sherpa`; иначе `/api/transcribe|speech` → 503.

### Хуки и гарды: что гоняется

- `Kouki.Tests/PluginHost/HooksTests.cs` — валидация конверта, readers, limit-кламп, TTL-кэш,
  ETag/304, keyed `IHookReader`, `ApplyServices` копит `IHookProvider` из всех модулей
  (фикстуры `HookModule` и `HookModuleB`).
- `Kouki.Tests/Api/HostHooksTests.cs` — `system.health`/`modules.info` (descriptor, тело, reader).
- `Kouki.Tests/ApiAuthTests.cs` — fail-closed `/api/*`, `/api/health` точным совпадением,
  `PublicPaths`, статика.
- `Kouki.Tests/PluginHost/CommandGuardTests.cs` — `ICommandAccessPolicy` (host/module/forbidden),
  дубли команд между модулями и внутри модуля (`duplicate_command:<name>`).
- `Kouki.Tests/PluginHost/SharedAssemblyPolicyTests.cs` — общие сборки ядра, включая
  `Kagedama.Data`/`Kotae`/`Kagedama`/`Adapters.Console`.
- Сквозные: `../kouki-integration-tests` — дашборд на хуках и `/api/command`, MCP-инструменты,
  `ApiCommandRouteTests`; харнесс дашборда исполняет `app.js` в node с поддельным DOM.
