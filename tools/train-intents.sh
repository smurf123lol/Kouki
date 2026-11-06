#!/usr/bin/env bash
# Пайплайн валидации, сборки датасета, обучения RuBERT и деплоя (T106).
#
# Скрипт выполняет полный цикл:
#   1. Проверяет .NET и venv (_scratch/venv-train).
#   2. Собирает dataset.jsonl через tools/Kouki.IntentDataset.
#   3. (При --check) завершает работу после валидации.
#   4. Запускает train_intent_bert.py (RuBERT-tiny2, F1 >= 0.95, экспорт ONNX).
#   5. Проверяет наличие rubert-tiny2-intents.onnx, intents.json, vocab.txt.
#   6. (При --deploy) копирует артефакты в прод, перезапускает kouki.service
#      и проверяет /api/health + /api/classify.
#
# Использование:
#   tools/train-intents.sh [--epochs 3] [--output-dir DIR] [--deploy] [--check]
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
if [ "$(basename -- "$SCRIPT_DIR")" = "tools" ]; then
    REPO_ROOT="$(dirname -- "$SCRIPT_DIR")"
else
    REPO_ROOT="$SCRIPT_DIR"
fi
WORKSPACE="$(dirname -- "$REPO_ROOT")"
if [ "$(basename -- "$WORKSPACE")" = "wt" ] &&
    [ "$(basename -- "$(dirname -- "$WORKSPACE")")" = "_scratch" ]; then
    WORKSPACE="$(dirname -- "$(dirname -- "$WORKSPACE")")"
fi

VENV_DIR="$WORKSPACE/_scratch/venv-train"
DATASET_FILE="$REPO_ROOT/datasets/intents/dataset.jsonl"
CLASSES_FILE="$REPO_ROOT/datasets/intents/classes.json"
OUTPUT_DIR="$REPO_ROOT/models/intent"
EPOCHS=3
DEPLOY=0
CHECK_ONLY=0

usage() {
    cat <<EOF
Использование: $(basename "$0") [ОПЦИИ]

Пайплайн обучения RuBERT классификатора интентов.

Опции:
  --epochs N         Число эпох обучения (по умолчанию: 3)
  --output-dir DIR   Каталог для артефактов ONNX (по умолчанию: models/intent)
  --dataset PATH     Путь к JSONL датасету (по умолчанию: datasets/intents/dataset.jsonl)
  --classes PATH     Путь к списку классов (по умолчанию: datasets/intents/classes.json)
  --venv-dir DIR     Каталог виртуального окружения (по умолчанию: _scratch/venv-train)
  --deploy           Развернуть модель в прод и перезапустить kouki.service
  --check            Только проверить датасет и выйти
  -h, --help         Показать эту справку
EOF
}

while [ "$#" -gt 0 ]; do
    case "$1" in
        --epochs)
            EPOCHS="$2"
            shift 2
            ;;
        --output-dir)
            OUTPUT_DIR="$2"
            shift 2
            ;;
        --dataset)
            DATASET_FILE="$2"
            shift 2
            ;;
        --classes)
            CLASSES_FILE="$2"
            shift 2
            ;;
        --venv-dir)
            VENV_DIR="$2"
            shift 2
            ;;
        --deploy)
            DEPLOY=1
            shift
            ;;
        --check)
            CHECK_ONLY=1
            shift
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            echo "Неизвестный параметр: $1" >&2
            usage >&2
            exit 2
            ;;
    esac
done

# 1. Проверка окружения (.NET и Python venv)
if ! command -v dotnet >/dev/null 2>&1; then
    echo "Ошибка: dotnet SDK не найден в PATH." >&2
    exit 1
fi

PYTHON_BIN="$VENV_DIR/bin/python"
if [ ! -x "$PYTHON_BIN" ] && [ "$CHECK_ONLY" -eq 0 ]; then
    echo "Окружение $VENV_DIR не найдено. Запуск setup-train-env.sh..."
    bash "$REPO_ROOT/tools/setup-train-env.sh" --venv-dir "$VENV_DIR"
fi

# 2. Сборка / валидация датасета
if [ "$CHECK_ONLY" -eq 1 ]; then
    echo "Проверка датасета интентов (--check)..."
    dotnet run --project "$REPO_ROOT/tools/Kouki.IntentDataset" -c Release -- --check --stats
    echo "Проверка датасета успешно пройдена."
    exit 0
fi

echo "Сборка датасета интентов..."
dotnet run --project "$REPO_ROOT/tools/Kouki.IntentDataset" -c Release -- --out "$DATASET_FILE" --stats

# 3. Обучение модели
echo "Запуск обучения RuBERT-tiny2 (эпох: $EPOCHS)..."
mkdir -p "$OUTPUT_DIR"
"$PYTHON_BIN" "$REPO_ROOT/tools/train_intent_bert.py" \
    --dataset "$DATASET_FILE" \
    --classes "$CLASSES_FILE" \
    --output-dir "$OUTPUT_DIR" \
    --epochs "$EPOCHS"

# 4. Проверка артефактов
for artifact in "rubert-tiny2-intents.onnx" "intents.json" "vocab.txt"; do
    if [ ! -f "$OUTPUT_DIR/$artifact" ]; then
        echo "Ошибка: ожидаемый артефакт $OUTPUT_DIR/$artifact не найден." >&2
        exit 1
    fi
done

MODEL_SIZE="$(wc -c < "$OUTPUT_DIR/rubert-tiny2-intents.onnx")"
if [ "$MODEL_SIZE" -lt 1000000 ]; then
    echo "Ошибка: файл модели $OUTPUT_DIR/rubert-tiny2-intents.onnx слишком мал ($MODEL_SIZE байт)." >&2
    exit 1
fi

echo "Обучение завершено. Артефакты сохранены в $OUTPUT_DIR:"
ls -lh "$OUTPUT_DIR/rubert-tiny2-intents.onnx" "$OUTPUT_DIR/intents.json" "$OUTPUT_DIR/vocab.txt"

# 5. Деплой (при флаге --deploy)
if [ "$DEPLOY" -eq 1 ]; then
    SUDO=""
    if [ "${EUID:-$(id -u)}" -ne 0 ]; then
        SUDO="sudo"
    fi

    DEPLOY_DIR=""
    if [ -f /etc/kouki/kouki.env ]; then
        if [ -r /etc/kouki/kouki.env ]; then
            DEPLOY_DIR="$(grep -E '^Kouki__IntentModelDirectory=' /etc/kouki/kouki.env | cut -d= -f2- || true)"
        elif [ -n "$SUDO" ]; then
            DEPLOY_DIR="$($SUDO grep -E '^Kouki__IntentModelDirectory=' /etc/kouki/kouki.env 2>/dev/null | cut -d= -f2- || true)"
        fi
    fi
    if [ -z "$DEPLOY_DIR" ]; then
        DEPLOY_DIR="/opt/kouki/models/intent"
    fi

    echo "Деплой артефактов модели в $DEPLOY_DIR..."
    if [ ! -d "$DEPLOY_DIR" ]; then
        $SUDO mkdir -p "$DEPLOY_DIR"
        $SUDO chown -R kouki:kouki "$DEPLOY_DIR" 2>/dev/null || true
        $SUDO chmod 2775 "$DEPLOY_DIR" 2>/dev/null || true
    fi

    $SUDO cp "$OUTPUT_DIR/rubert-tiny2-intents.onnx" "$DEPLOY_DIR/"
    $SUDO cp "$OUTPUT_DIR/intents.json" "$DEPLOY_DIR/"
    $SUDO cp "$OUTPUT_DIR/vocab.txt" "$DEPLOY_DIR/"
    $SUDO chmod 0644 "$DEPLOY_DIR/rubert-tiny2-intents.onnx" "$DEPLOY_DIR/intents.json" "$DEPLOY_DIR/vocab.txt"
    $SUDO chown kouki:kouki "$DEPLOY_DIR/rubert-tiny2-intents.onnx" "$DEPLOY_DIR/intents.json" "$DEPLOY_DIR/vocab.txt" 2>/dev/null || true

    echo "Перезапуск kouki.service..."
    $SUDO systemctl restart kouki.service

    echo "Ожидание готовности API..."
    HEALTHY=0
    for _ in $(seq 1 15); do
        if curl -sSf http://127.0.0.1:5300/api/health >/dev/null 2>&1; then
            HEALTHY=1
            break
        fi
        sleep 1
    done

    if [ "$HEALTHY" -ne 1 ]; then
        echo "Ошибка: сервис http://127.0.0.1:5300/api/health не отвечает после перезапуска." >&2
        exit 1
    fi

    TOKEN="${KOUKI_TOKEN:-}"
    if [ -z "$TOKEN" ] && [ -r /etc/kouki/kouki.env ]; then
        TOKEN="$(grep -E '^Kouki__Token=' /etc/kouki/kouki.env | cut -d= -f2- || true)"
    fi
    if [ -z "$TOKEN" ] && [ -n "$SUDO" ]; then
        TOKEN="$($SUDO grep -E '^Kouki__Token=' /etc/kouki/kouki.env 2>/dev/null | cut -d= -f2- || true)"
    fi
    if [ -z "$TOKEN" ] && command -v kouki-admin >/dev/null 2>&1; then
        TOKEN="$($SUDO kouki-admin api-token 2>/dev/null || true)"
    fi
    TOKEN="${TOKEN:-kouki-demo}"

    echo "Проверка классификатора через POST /api/classify..."
    CLASSIFY_RESPONSE="$(curl -sSf -H "Content-Type: application/json" -H "Authorization: Bearer $TOKEN" \
        -d '{"text":"купи молоко"}' http://127.0.0.1:5300/api/classify)"

    if ! grep -q "rubert-tiny2-onnx" <<<"$CLASSIFY_RESPONSE"; then
        echo "Ошибка: классификатор не вернул rubert-tiny2-onnx в ответе: $CLASSIFY_RESPONSE" >&2
        exit 1
    fi

    echo "Деплой успешно завершен. Модель проверена через /api/classify."
fi
