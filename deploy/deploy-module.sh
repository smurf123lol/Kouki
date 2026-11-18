#!/usr/bin/env bash
# deploy-module.sh — копирует собранную версию плагина в каталог модулей Kouki.
#
# Раскладка, которую читает PluginLoader:
#   <MODULES_DIR>/<id>/<version>/module.json  (и сборка модуля рядом)
#
# Скрипт ничего не перезапускает: хост увидит модуль при следующем старте
# (или по своей команде перечитывания, если она появится). Чужие сервисы
# не трогаем — это чужая зона ответственности.
set -euo pipefail

usage() {
    cat <<'USAGE'
Использование: deploy-module.sh [--keep-old] <id> <version> <source-dir>

  --keep-old    не удалять другие версии этого модуля (по умолчанию они prune-ятся)
  <id>          идентификатор модуля (шаблон ^[a-z][a-z0-9-]*$)
  <version>     версия модуля, например 1.0.0
  <source-dir>  каталог с module.json и сборкой модуля (обычно out/ модуля)

Каталог модулей берётся из KOUKI_MODULES_DIR (по умолчанию /opt/kouki/modules).
Сервисы после раскладки не перезапускаются.
USAGE
}

die() { echo "deploy-module: $*" >&2; exit 1; }

KEEP_OLD=0
while [[ $# -gt 0 ]]; do
    case "$1" in
        --keep-old) KEEP_OLD=1; shift ;;
        -h|--help) usage; exit 0 ;;
        --) shift; break ;;
        -*) echo "deploy-module: неизвестный флаг: $1" >&2; usage >&2; exit 2 ;;
        *) break ;;
    esac
done

if [[ $# -ne 3 ]]; then
    usage >&2
    exit 2
fi

MODULE_ID="$1"
MODULE_VERSION="$2"
SOURCE_DIR="$3"
MODULES_DIR="${KOUKI_MODULES_DIR:-/opt/kouki/modules}"

[[ "$MODULE_ID" =~ ^[a-z][a-z0-9-]*$ ]] \
    || die "недопустимый id модуля '$MODULE_ID': ожидается ^[a-z][a-z0-9-]*$."
[[ "$MODULE_VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+([-.+][0-9A-Za-z.-]+)?$ ]] \
    || die "недопустимая версия '$MODULE_VERSION': ожидается SemVer-подобная строка, например 1.0.0."
[[ -d "$SOURCE_DIR" ]] || die "каталог исходника не найден: $SOURCE_DIR"
[[ -f "$SOURCE_DIR/module.json" ]] || die "в $SOURCE_DIR нет module.json: это не артефакт модуля."

TARGET="$MODULES_DIR/$MODULE_ID/$MODULE_VERSION"
mkdir -p "$TARGET"
if command -v rsync >/dev/null 2>&1; then
    rsync -a --delete "$SOURCE_DIR"/ "$TARGET"/
else
    find "$TARGET" -mindepth 1 -maxdepth 1 -exec rm -rf {} +
    cp -a "$SOURCE_DIR"/. "$TARGET"/
fi

if [[ $KEEP_OLD -eq 0 ]]; then
    while IFS= read -r -d '' old_version; do
        if [[ "$(basename "$old_version")" != "$MODULE_VERSION" ]]; then
            rm -rf "$old_version"
        fi
    done < <(find "$MODULES_DIR/$MODULE_ID" -mindepth 1 -maxdepth 1 -type d -print0)
fi

echo "deploy-module: $MODULE_ID@$MODULE_VERSION → $TARGET"
echo "deploy-module: хост подхватит модуль при перезапуске (сервисы не перезапускаются)."
