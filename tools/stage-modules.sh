#!/usr/bin/env bash
# stage-modules.sh — собирает модули Kouki (T142) в каталог-развёртку плагин-хоста.
#
# Раскладка, которую читает PluginLoader (Kouki.PluginHost):
#   <STAGE>/<id>/<version>/module.json  (и сборка модуля рядом)
#
# Модули живут отдельными репозиториями `modules/kouki-module-<id>`; ссылки у них
# только на ядро (`../../Kouki`), в репозитории ядра их проектов нет. Этот скрипт
# собирает каждый модуль в Release и раскладывает артефакт в stage так, чтобы его
# можно было отдать хосту через `Kouki:ModulesPath` или `deploy-module.sh`.
#
# Общие сборки ядра (Kouki.Shimi, Kouki.Mugura, Kouki.Kagedama.Contracts,
# Kouki.PluginHost, Kouki.Yasabi, Kouki.Kagedama.Transport, а также
# System.*/Microsoft.Extensions.*/Microsoft.AspNetCore.*) в stage модуля НЕ кладутся:
# PluginLoader берёт их из основного AssemblyLoadContext (см. SharedAssemblyPolicy).
# Приватная копия даёт «Failure to infer one or more parameters» на эндпоинтах модуля.
set -euo pipefail

usage() {
    cat <<'USAGE'
Использование: stage-modules.sh [--stage <dir>] [--modules <dir>] [--keep-old] [--with-sherpa]

  --stage <dir>    каталог развёртки (по умолчанию <workspace>/_scratch/modules-stage)
  --modules <dir>  каталог с репозиториями модулей (по умолчанию <workspace>/modules)
  --keep-old       не удалять в stage другие версии тех же модулей (по умолчанию они prune-ятся)
  --with-sherpa    собрать модуль `un` с пакетом sherpa-onnx (-p:KoukiEnableSherpa=true).
                   По умолчанию stage собирается без sherpa: заглушки слуха отвечают 503.
  -h, --help       эта справка

Эквивалент --with-sherpa — переменная окружения KOUKI_SHERPA=1.

Раскладка: <stage>/<id>/<version>/{module.json,*.dll,*.deps.json,wwwroot/...}.
Каталог модулей можно также задать переменной окружения KOUKI_MODULES_ROOT.
Скрипт идемпотентен: повторный запуск пересобирает и перезаписывает версии модулей.
USAGE
}

die() { echo "stage-modules: $*" >&2; exit 1; }

log() { echo "stage-modules: $*"; }

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(git -C "$SCRIPT_DIR" rev-parse --show-toplevel 2>/dev/null)" \
    || die "не удалось определить корень репозитория Kouki от $SCRIPT_DIR."
# Корень воркспейса: каталог, где рядом с репозиторием Kouki лежат modules/ и _scratch/.
# Для worktree git-common-dir указывает в основной checkout, поэтому берём его родителя.
GIT_COMMON_DIR="$(git -C "$REPO_ROOT" rev-parse --path-format=absolute --git-common-dir)"
MAIN_CHECKOUT="$(dirname "$GIT_COMMON_DIR")"
WORKSPACE_ROOT="$(dirname "$MAIN_CHECKOUT")"
DEFAULT_MODULES_ROOT="$WORKSPACE_ROOT/modules"
MODULES_ROOT="${KOUKI_MODULES_ROOT:-$DEFAULT_MODULES_ROOT}"
DEFAULT_STAGE="$WORKSPACE_ROOT/_scratch/modules-stage"

STAGE="$DEFAULT_STAGE"
KEEP_OLD=0
# sherpa-onnx — тяжёлая нативная зависимость, нужна только модулю `un` (T149).
# По умолчанию stage быстрый и без неё; рабочий слух требует --with-sherpa / KOUKI_SHERPA=1.
WITH_SHERPA="${KOUKI_SHERPA:-0}"
case "$WITH_SHERPA" in
    1|true|TRUE|yes|on) WITH_SHERPA=1 ;;
    *) WITH_SHERPA=0 ;;
esac
while [[ $# -gt 0 ]]; do
    case "$1" in
        --stage) [[ $# -ge 2 ]] || die "после --stage нужен каталог."; STAGE="$2"; shift 2 ;;
        --stage=*) STAGE="${1#*=}"; shift ;;
        --modules) [[ $# -ge 2 ]] || die "после --modules нужен каталог."; MODULES_ROOT="$2"; shift 2 ;;
        --modules=*) MODULES_ROOT="${1#*=}"; shift ;;
        --keep-old) KEEP_OLD=1; shift ;;
        --with-sherpa) WITH_SHERPA=1; shift ;;
        -h|--help) usage; exit 0 ;;
        *) die "неизвестный аргумент: $1 (см. --help)." ;;
    esac
done

[[ "$STAGE" != /* ]] && STAGE="$WORKSPACE_ROOT/$STAGE"
[[ "$MODULES_ROOT" != /* ]] && MODULES_ROOT="$WORKSPACE_ROOT/$MODULES_ROOT"

command -v dotnet >/dev/null 2>&1 || die "не найден dotnet в PATH."
command -v python3 >/dev/null 2>&1 || die "не найден python3 в PATH (нужен для разбора module.json)."
[[ -d "$MODULES_ROOT" ]] || die "каталог модулей не найден: $MODULES_ROOT (задайте --modules/KOUKI_MODULES_ROOT)."

mkdir -p "$STAGE"

# Имена сборок, которые PluginLoader обязан брать из основного контекста.
SHARED_NAMES=(
    "Kouki.Shimi"
    "Kouki.Mugura"
    "Kouki.Kagedama.Contracts"
    "Kouki.PluginHost"
    "Kouki.Yasabi"
    "Kouki.Kagedama.Transport"
)
SHARED_PREFIXES=("System." "Microsoft.Extensions." "Microsoft.AspNetCore.")

is_shared() {
    local name="$1" shared
    for shared in "${SHARED_NAMES[@]}"; do
        [[ "$name" == "$shared" ]] && return 0
    done
    for shared in "${SHARED_PREFIXES[@]}"; do
        [[ "$name" == "$shared"* ]] && return 0
    done
    return 1
}

json_field() {
    # json_field <module.json> <поле> — печатает строковое/числовое значение поля.
    python3 - "$1" "$2" <<'PY'
import json
import sys

path, field = sys.argv[1], sys.argv[2]
with open(path, encoding="utf-8") as handle:
    manifest = json.load(handle)
value = manifest.get(field)
if value is None or value == "":
    raise SystemExit(f"stage-modules: в {path} нет поля {field!r}.")
print(value)
PY
}

count=0
skipped=()
declare -a summary=()
stage_started=$(date +%s)

for module_repo in "$MODULES_ROOT"/kouki-module-*; do
    [[ -d "$module_repo" ]] || continue
    module_manifest="$module_repo/module.json"
    if [[ ! -f "$module_manifest" ]]; then
        skipped+=("$(basename "$module_repo"): нет module.json")
        continue
    fi

    module_id="$(json_field "$module_manifest" id)" || exit 1
    module_version="$(json_field "$module_manifest" version)" || exit 1
    entry_type="$(json_field "$module_manifest" entryType 2>/dev/null || true)"
    if [[ -z "${entry_type:-}" ]]; then
        die "модуль '$module_id': в $module_manifest нет entryType — плагин-хост его не загрузит."
    fi

    # Проект модуля — ровно один src/*/*.csproj (раскладка T142: src/<Проект>/).
    shopt -s nullglob
    projects=("$module_repo"/src/*/*.csproj)
    shopt -u nullglob
    if [[ ${#projects[@]} -eq 0 ]]; then
        skipped+=("$module_id: нет src/*/*.csproj")
        continue
    fi
    if [[ ${#projects[@]} -gt 1 ]]; then
        die "модуль '$module_id': в $module_repo/src несколько csproj — не знаю, что собирать."
    fi
    project="${projects[0]}"

    target="$STAGE/$module_id/$module_version"
    tmp_publish="$STAGE/.publish-$module_id"
    publish_args=()
    if [[ "$WITH_SHERPA" -eq 1 && "$module_id" == "un" ]]; then
        publish_args+=("-p:KoukiEnableSherpa=true")
        log "собираю $module_id@$module_version ($(basename "$module_repo")): с sherpa"
    else
        log "собираю $module_id@$module_version ($(basename "$module_repo"))"
    fi
    started=$(date +%s)
    rm -rf "$tmp_publish"
    if ! dotnet publish "$project" \
        --configuration Release \
        --output "$tmp_publish" \
        -m:1 -nodeReuse:false \
        "-p:KoukiRoot=$REPO_ROOT" "${publish_args[@]}" >"$tmp_publish.log" 2>&1; then
        tail -n 40 "$tmp_publish.log" >&2 || true
        die "модуль '$module_id' не собрался (проект $project); полный лог: $tmp_publish.log"
    fi
    rm -f "$tmp_publish.log"

    if [[ ! -f "$tmp_publish/module.json" ]]; then
        cp "$module_manifest" "$tmp_publish/module.json"
    fi

    # Собираем каталог версии заново: stage — производный артефакт, старые файлы не нужны.
    rm -rf "$target"
    mkdir -p "$target"
    while IFS= read -r -d '' file; do
        rel="${file#"$tmp_publish"/}"
        base="$(basename "$rel")"
        stem="${base%.*}"
        if [[ "$rel" != */* ]]; then
            is_shared "$stem" && continue
        fi
        mkdir -p "$target/$(dirname "$rel")"
        cp -a "$file" "$target/$rel"
    done < <(find "$tmp_publish" -type f -print0)
    # Пустые каталоги (кроме wwwroot модуля, если он пуст) не тащим.
    find "$target" -mindepth 1 -type d -empty -delete 2>/dev/null || true

    # В stage держим только актуальную версию модуля (deploy-module.sh так же prune-ит).
    if [[ $KEEP_OLD -eq 0 && -d "$STAGE/$module_id" ]]; then
        while IFS= read -r -d '' other; do
            [[ "$(basename "$other")" == "$module_version" ]] || rm -rf "$other"
        done < <(find "$STAGE/$module_id" -mindepth 1 -maxdepth 1 -type d -print0)
    fi

    elapsed=$(( $(date +%s) - started ))
    summary+=("$module_id@$module_version  → $target  (${elapsed}s)")
    count=$((count + 1))
    rm -rf "$tmp_publish"
done

if [[ $count -eq 0 ]]; then
    die "в $MODULES_ROOT не найдено ни одного модуля kouki-module-* (stage не собрана)."
fi

echo
log "готово: модулей собрано $count"
for line in "${summary[@]}"; do
    echo "  $line"
done
if [[ ${#skipped[@]} -gt 0 ]]; then
    for note in "${skipped[@]}"; do
        echo "  пропущено: $note"
    done
fi
echo "stage-modules: stage: $STAGE"
echo "stage-modules: общие сборки ядра (Shimi/Mugura/Contracts/PluginHost/Yasabi/Kagedama.Transport) в stage не копировались — их берёт основной AssemblyLoadContext."
echo "stage-modules: всего $(($(date +%s) - stage_started))s"
