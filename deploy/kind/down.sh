#!/usr/bin/env bash
# ADR-0036: apaga o cluster local do deploy/kind/up.sh, com os volumes dos bancos.
set -euo pipefail
kind delete cluster --name budgetplus
