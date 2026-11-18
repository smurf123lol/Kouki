#!/usr/bin/env bash
# deploy-all-modules.sh — собрать stage всех модулей Kouki (T142) и разложить в каталог модулей.
#
# Делает две вещи:
#   1) tools/stage-modules.sh — собирает каждый `modules/kouki-module-*` в Release и
#      раскладывает `<stage>/<id>/<version>/` (module.json + сборка модуля);
#   2) deploy/deploy-module.sh <id> <version> <stage>/<id>/<version> — копирует версию
#      в каталог модулей (KOUKI_MODULES_DIR, по умолчанию /opt/kouki/modules).
#
# Сервисы скрипт не перезапускает: хост подхватывает модули при следующем старте.
# Только Linux/сервер (Windows-обёртки — отдельно).
set -euo pipefail

usage() {
    cat <<'USAGE'
Использование: deploy-all-modules.sh [--keep-old] [--with-sherpa] [--stage <dir>] [--modules <dir>]

  --keep-old       не удалять из каталога модулей старые версии (прокидывается в deploy-module.sh)
  --with-sherpa    собрать модуль `un` с пакетом sherpa-onnx (рабочий слух; без него —
                   быстрый stage с 503-заглушкой). Эквивалент: KOUKI_SHERPA=1
  --stage <dir>    куда собирать stage (по умолчанию <workspace>/_scratch/modules-stage)
  --modules <dir>  каталог с репозиториями модулей (по умолчанию <workspace>/modules)
  -h, --help       эта справка

Каталог развёртки: KOUKI_MODULES_DIR (по умолчанию /opt/kouki/modules).
USAGE
}

die() { echo "deploy-all-modules: $*" >&2; exit 1; }

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(git -C "$SCRIPT_DIR" rev-parse --show-toplevel 2>/dev/null)" \
    || die "не удалось определить корень репозитория Kouki от $SCRIPT_DIR."
# Как и в stage-modules.sh: workspace — родитель основного checkout (worktree-aware).
GIT_COMMON_DIR="$(git -C "$REPO_ROOT" rev-parse --path-format=absolute --git-common-dir)"
WORKSPACE_ROOT="$(dirname "$(dirname "$GIT_COMMON_DIR")")"
STAGE="$WORKSPACE_ROOT/_scratch/modules-stage"
MODULES_ROOT="${KOUKI_MODULES_ROOT:-$WORKSPACE_ROOT/modules}"

KEEP_OLD=0
WITH_SHERPA="${KOUKI_SHERPA:-0}"
case "$WITH_SHERPA" in
    1|true|TRUE|yes|on) WITH_SHERPA=1 ;;
    *) WITH_SHERPA=0 ;;
esac
while [[ $# -gt 0 ]]; do
    case "$1" in
        --keep-old) KEEP_OLD=1; shift ;;
        --with-sherpa) WITH_SHERPA=1; shift ;;
        --stage) [[ $# -ge 2 ]] || die "после --stage нужен каталог."; STAGE="$2"; shift 2 ;;
        --stage=*) STAGE="${1#*=}"; shift ;;
        --modules) [[ $# -ge 2 ]] || die "после --modules нужен каталог."; MODULES_ROOT="$2"; shift 2 ;;
        --modules=*) MODULES_ROOT="${1#*=}"; shift ;;
        -h|--help) usage; exit 0 ;;
        *) die "неизвестный аргумент: $1 (см. --help)." ;;
    esac
done

[[ "$STAGE" != /* ]] && STAGE="$WORKSPACE_ROOT/$STAGE"
[[ "$MODULES_ROOT" != /* ]] && MODULES_ROOT="$WORKSPACE_ROOT/$MODULES_ROOT"

[[ -f "$REPO_ROOT/tools/stage-modules.sh" ]] || die "нет $REPO_ROOT/tools/stage-modules.sh."
[[ -f "$REPO_ROOT/deploy/deploy-module.sh" ]] || die "нет $REPO_ROOT/deploy/deploy-module.sh."
[[ -d "$MODULES_ROOT" ]] || die "каталог модулей не найден: $MODULES_ROOT."

echo "deploy-all-modules: каталог модулей: ${KOUKI_MODULES_DIR:-/opt/kouki/modules}"
stage_args=(--stage "$STAGE" --modules "$MODULES_ROOT")
if [[ "$WITH_SHERPA" -eq 1 ]]; then
    stage_args+=(--with-sherpa)
    echo "deploy-all-modules: модуль un собирается с sherpa-onnx (рабочий слух)"
else
    echo "deploy-all-modules: без sherpa — /api/transcribe и /api/speech будут отдавать 503-заглушку"
fi
bash "$REPO_ROOT/tools/stage-modules.sh" "${stage_args[@]}"

# Раскладываем ровно собранные модули: <stage>/<id>/<version>/.
count=0
shopt -s nullglob
for module_dir in "$STAGE"/*/*; do
    [[ -d "$module_dir" ]] || continue
    version="$(basename "$module_dir")"
    id="$(basename "$(dirname "$module_dir")")"
    [[ -f "$module_dir/module.json" ]] || die "в $module_dir нет module.json — stage битая."
    deploy_args=("$id" "$version" "$module_dir")
    [[ $KEEP_OLD -eq 1 ]] && deploy_args=("--keep-old" "${deploy_args[@]}")
    bash "$REPO_ROOT/deploy/deploy-module.sh" "${deploy_args[@]}"
    count=$((count + 1))
done
shopt -u nullglob

[[ $count -gt 0 ]] || die "в stage нет ни одного модуля — нечего раскладывать."

echo "deploy-all-modules: разложено модулей: $count"
echo "deploy-all-modules: сервисы не перезапускались; хост подхватит модули при следующем старте."
