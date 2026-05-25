#!/usr/bin/env bash
set -euo pipefail

ROOT="$(git rev-parse --show-toplevel 2>/dev/null || pwd)"
cd "$ROOT"

mkdir -p .agent-audit

REPORT=".agent-audit/final-report-$(date +%Y%m%d-%H%M%S).md"

{
  echo "# Reporte final automático del agente"
  echo
  echo "## Fecha"
  date
  echo
  echo "## Raíz del proyecto"
  pwd
  echo
  echo "## Rama"
  git branch --show-current || true
  echo
  echo "## Commit actual"
  git rev-parse HEAD || true
  echo
  echo "## Estado Git"
  echo '```'
  git status --short || true
  echo '```'
  echo
  echo "## Archivos modificados / creados / eliminados"
  echo '```'
  git diff --name-status || true
  git ls-files --others --exclude-standard || true
  echo '```'
  echo
  echo "## Estadística de cambios"
  echo '```'
  git diff --stat || true
  echo '```'
} > "$REPORT"

echo "Reporte creado en: $REPORT"
