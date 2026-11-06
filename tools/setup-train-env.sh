#!/usr/bin/env bash
# Создание или обновление venv для обучения RuBERT на сервере (T106).
#
# Скрипт разворачивает изолированное виртуальное окружение с легковесным
# CPU-билдом PyTorch (без CUDA/ROCm bloatware) и библиотеками transformers,
# onnx, onnxruntime, scikit-learn, numpy через пакетный менеджер uv.
#
# Использование:
#   tools/setup-train-env.sh [--venv-dir DIR] [--uv-bin PATH] [--help]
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
UV_BIN="${UV_BIN:-uv}"

usage() {
    cat <<EOF
Использование: $(basename "$0") [ОПЦИИ]

Создание или обновление venv для обучения RuBERT на сервере.

Опции:
  --venv-dir DIR   Путь к каталогу виртуального окружения (по умолчанию: _scratch/venv-train)
  --uv-bin PATH    Путь к бинарнику uv
  -h, --help       Показать эту справку
EOF
}

while [ "$#" -gt 0 ]; do
    case "$1" in
        --venv-dir)
            VENV_DIR="$2"
            shift 2
            ;;
        --uv-bin)
            UV_BIN="$2"
            shift 2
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

if ! command -v "$UV_BIN" >/dev/null 2>&1; then
    if [ -x "$WORKSPACE/_scratch/uv/uv" ]; then
        UV_BIN="$WORKSPACE/_scratch/uv/uv"
    elif [ -x "$HOME/.local/bin/uv" ]; then
        UV_BIN="$HOME/.local/bin/uv"
    elif [ -x "$HOME/.cargo/bin/uv" ]; then
        UV_BIN="$HOME/.cargo/bin/uv"
    else
        echo "Ошибка: uv не найден. Установите uv или укажите UV_BIN." >&2
        exit 1
    fi
fi

if [ ! -d "$VENV_DIR" ]; then
    echo "Создание виртуального окружения в $VENV_DIR..."
    "$UV_BIN" venv "$VENV_DIR" --python python3
fi

echo "Установка зависимостей в $VENV_DIR..."
"$UV_BIN" pip install --python "$VENV_DIR" \
    --index-url https://download.pytorch.org/whl/cpu \
    torch
"$UV_BIN" pip install --python "$VENV_DIR" \
    transformers \
    onnx \
    onnxruntime \
    scikit-learn \
    numpy

echo "Окружение готово: $VENV_DIR"
