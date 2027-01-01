#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

HOST="127.0.0.1"
MODBUS_PORT=1502
MODBUS_UNIT_ID=1
MC_PORT=5002
FINS_PORT=9600
S7_PORT=1102
TCP_PORT=19000
SKIP_MODBUS=0

while [[ $# -gt 0 ]]; do
  case "$1" in
    --host) HOST="$2"; shift 2 ;;
    --modbus-port) MODBUS_PORT="$2"; shift 2 ;;
    --unit-id) MODBUS_UNIT_ID="$2"; shift 2 ;;
    --mc-port) MC_PORT="$2"; shift 2 ;;
    --fins-port) FINS_PORT="$2"; shift 2 ;;
    --s7-port) S7_PORT="$2"; shift 2 ;;
    --tcp-port) TCP_PORT="$2"; shift 2 ;;
    --skip-modbus) SKIP_MODBUS=1; shift ;;
    -h|--help)
      cat <<EOF
Usage: $(basename "$0") [options]
  --host <ip>          Bind host (default: 127.0.0.1)
  --modbus-port <port> Modbus TCP port (default: 1502)
  --unit-id <id>       Modbus unit/slave id (default: 1)
  --mc-port <port>     Mitsubishi MC 3E port (default: 5002)
  --fins-port <port>   Omron FINS/TCP port (default: 9600)
  --s7-port <port>     Siemens S7 ISO-on-TCP port (default: 1102)
  --tcp-port <port>    Virtual TCP peer port (default: 19000)
  --skip-modbus        Skip starting virtual Modbus TCP PLC
EOF
      exit 0
      ;;
    *)
      echo "[ERROR] Unknown argument: $1" >&2
      exit 2
      ;;
  esac
done

PYTHON_BIN="$(command -v python3 || command -v python || true)"
if [[ -z "$PYTHON_BIN" ]]; then
  echo "[ERROR] python3 not found in PATH." >&2
  exit 1
fi

PIDS=()
CLEANED_UP=0

cleanup() {
  if [[ "$CLEANED_UP" -eq 1 ]]; then
    return
  fi
  CLEANED_UP=1
  if [[ ${#PIDS[@]} -gt 0 ]]; then
    echo ""
    echo "[LAB] Stopping virtual PLC & TCP peer processes..."
    for pid in "${PIDS[@]}"; do
      if kill -0 "$pid" 2>/dev/null; then
        kill -TERM "$pid" 2>/dev/null || true
      fi
    done
    local deadline=$((SECONDS + 3))
    for pid in "${PIDS[@]}"; do
      while kill -0 "$pid" 2>/dev/null && [[ $SECONDS -lt $deadline ]]; do
        sleep 0.1
      done
      if kill -0 "$pid" 2>/dev/null; then
        kill -KILL "$pid" 2>/dev/null || true
      fi
      wait "$pid" 2>/dev/null || true
    done
    echo "[LAB] All virtual services stopped."
  fi
}

on_signal() {
  cleanup
  exit 0
}

trap on_signal INT TERM
trap cleanup EXIT

MODBUS_STATUS="SKIPPED"
MODBUS_PYTHON=""
if [[ "$SKIP_MODBUS" -eq 0 ]]; then
  VENV_PY="$ROOT_DIR/tools/virtual-plc/modbus/.venv/bin/python"
  if [[ -x "$VENV_PY" ]] && "$VENV_PY" -c "import pymodbus" 2>/dev/null; then
    MODBUS_PYTHON="$VENV_PY"
  elif "$PYTHON_BIN" -c "import pymodbus" 2>/dev/null; then
    MODBUS_PYTHON="$PYTHON_BIN"
  fi

  if [[ -n "$MODBUS_PYTHON" ]]; then
    "$MODBUS_PYTHON" "$ROOT_DIR/tools/virtual-plc/modbus/virtual_plc_modbus.py" \
      --host "$HOST" \
      --port "$MODBUS_PORT" \
      --unit-id "$MODBUS_UNIT_ID" &
    PIDS+=("$!")
    MODBUS_STATUS="RUNNING"
  else
    echo "[WARN] pymodbus 未安装，跳过 Modbus TCP (${HOST}:${MODBUS_PORT})。"
    echo "       如需启用：python3 -m pip install -r tools/virtual-plc/modbus/requirements.txt"
    MODBUS_STATUS="SKIPPED (missing pymodbus)"
  fi
else
  MODBUS_STATUS="SKIPPED (--skip-modbus)"
fi

"$PYTHON_BIN" "$ROOT_DIR/tools/virtual-plc/mc-fins/virtual_plc_mc_fins.py" \
  --host "$HOST" \
  --mc-port "$MC_PORT" \
  --fins-port "$FINS_PORT" &
MC_FINS_PID="$!"
PIDS+=("$MC_FINS_PID")

"$PYTHON_BIN" "$ROOT_DIR/tools/virtual-plc/s7/virtual_plc_s7.py" \
  --host "$HOST" \
  --port "$S7_PORT" &
S7_PID="$!"
PIDS+=("$S7_PID")

"$PYTHON_BIN" "$ROOT_DIR/tools/virtual-plc/tcp/virtual_tcp_peer.py" \
  --host "$HOST" \
  --port "$TCP_PORT" &
TCP_PID="$!"
PIDS+=("$TCP_PID")

sleep 0.4

if ! kill -0 "$MC_FINS_PID" 2>/dev/null; then
  echo "[ERROR] Virtual MC/FINS PLC failed to start (check if ports ${MC_PORT}/${FINS_PORT} are in use)." >&2
  exit 1
fi
if ! kill -0 "$S7_PID" 2>/dev/null; then
  echo "[ERROR] Virtual S7 PLC failed to start (check if port ${S7_PORT} is in use)." >&2
  exit 1
fi
if ! kill -0 "$TCP_PID" 2>/dev/null; then
  echo "[ERROR] Virtual TCP Peer failed to start (check if port ${TCP_PORT} is in use)." >&2
  exit 1
fi

cat <<EOF

================================================================================
 ClearVision Virtual PLC & TCP Lab (Ctrl+C to stop all services)
================================================================================
 Profile     Protocol         Endpoint                 Status
 ----------- ---------------- ------------------------ -------------------------
 lab-modbus  Modbus TCP       ${HOST}:${MODBUS_PORT} (Unit=${MODBUS_UNIT_ID})  ${MODBUS_STATUS}
 lab-mc      Mitsubishi MC    ${HOST}:${MC_PORT}           RUNNING
 lab-fins    Omron FINS/TCP   ${HOST}:${FINS_PORT}           RUNNING
 lab-s7      Siemens S7       ${HOST}:${S7_PORT}           RUNNING
 lab-tcp     TCP Peer (CRLF)  ${HOST}:${TCP_PORT}          RUNNING
--------------------------------------------------------------------------------
 Quick Point / Command Map:
   lab-modbus : HR0(Cmd), HR1(Status), HR10(Result, init=1234), HR2/3/4, Coil1/2
   lab-mc     : D0=0x1234 (probe), D100(Result), D101(DefectCount)
   lab-fins   : DM0=0x1234 (probe), DM100(Result), DM101(DefectCount), Node 1/2
   lab-s7     : DB1.DBW0=0x1234 (probe), VW100=0x5678, MW0=0x1234, V/DB/M/I/Q
   lab-tcp    : PING->PONG | TRIG/TRIGGER->START | RESULT,...->ACK:<msg>
================================================================================

EOF

wait || true
