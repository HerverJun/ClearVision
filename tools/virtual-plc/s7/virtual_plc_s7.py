#!/usr/bin/env python3
"""Local Siemens S7 (ISO-on-TCP / TPKT + COTP + S7Comm) virtual PLC for ClearVision.

Compatible with S7NetPlus (S7.Net) for S7-200 / S7-200Smart / S7-300 / S7-400 / S7-1200 / S7-1500
and supports DB / V(DB1) / M / I / Q / T / C memory areas.
"""

from __future__ import annotations

import argparse
import signal
import socket
import socketserver
import struct
import threading
from dataclasses import dataclass, field


TPKT_VERSION = 0x03
COTP_PDU_CR = 0xE0
COTP_PDU_CC = 0xD0
COTP_PDU_DT = 0xF0

S7_PROTOCOL_ID = 0x32
S7_ROSCTR_JOB = 0x01
S7_ROSCTR_ACK_DATA = 0x03

S7_FUNC_READ_VAR = 0x04
S7_FUNC_WRITE_VAR = 0x05
S7_FUNC_SETUP_COMM = 0xF0

S7_AREA_I = 0x81
S7_AREA_Q = 0x82
S7_AREA_M = 0x83
S7_AREA_DB = 0x84
S7_AREA_C = 0x1C
S7_AREA_T = 0x1D

S7_TS_BIT = 0x01
S7_TS_BYTE = 0x02
S7_TS_WORD = 0x04
S7_TS_DWORD = 0x06

S7_DATA_TS_BIT = 0x03
S7_DATA_TS_OCTET = 0x04

S7_RC_OK = 0xFF
S7_RC_ADDR_OUT_OF_RANGE = 0x05


@dataclass
class VirtualS7Memory:
    """Thread-safe sparse byte memory for S7 areas (DB/V -> 0x84 DB1, M -> 0x83, I -> 0x81, Q -> 0x82)."""

    areas: dict[tuple[int, int], dict[int, int]] = field(default_factory=dict)
    lock: threading.RLock = field(default_factory=threading.RLock)

    def __post_init__(self) -> None:
        # Seed DB1.DBW0 / VW0 = 0x1234 and MW0 = 0x1234 for deterministic connection probes
        self.write_bytes(S7_AREA_DB, 1, 0, b"\x12\x34")
        self.write_bytes(S7_AREA_DB, 1, 100, b"\x56\x78")
        self.write_bytes(S7_AREA_M, 0, 0, b"\x12\x34")

    def _bucket(self, area: int, db_number: int) -> dict[int, int]:
        key = (area, db_number if area == S7_AREA_DB else 0)
        bucket = self.areas.get(key)
        if bucket is None:
            bucket = {}
            self.areas[key] = bucket
        return bucket

    def read_bytes(self, area: int, db_number: int, start_byte: int, count: int) -> bytes:
        with self.lock:
            bucket = self._bucket(area, db_number)
            return bytes(bucket.get(start_byte + offset, 0) for offset in range(count))

    def write_bytes(self, area: int, db_number: int, start_byte: int, data: bytes) -> None:
        with self.lock:
            bucket = self._bucket(area, db_number)
            for offset, value in enumerate(data):
                bucket[start_byte + offset] = value & 0xFF

    def read_bit(self, area: int, db_number: int, start_byte: int, bit_offset: int) -> bool:
        with self.lock:
            bucket = self._bucket(area, db_number)
            current = bucket.get(start_byte, 0)
            return bool((current >> bit_offset) & 0x01)

    def write_bit(self, area: int, db_number: int, start_byte: int, bit_offset: int, value: bool) -> None:
        with self.lock:
            bucket = self._bucket(area, db_number)
            current = bucket.get(start_byte, 0)
            if value:
                bucket[start_byte] = current | (1 << bit_offset)
            else:
                bucket[start_byte] = current & ~(1 << bit_offset)


def read_exact(sock: socket.socket, count: int) -> bytes:
    chunks: list[bytes] = []
    remaining = count
    while remaining > 0:
        chunk = sock.recv(remaining)
        if not chunk:
            raise ConnectionError("connection closed")
        chunks.append(chunk)
        remaining -= len(chunk)
    return b"".join(chunks)


def read_tpkt_frame(sock: socket.socket) -> bytes:
    header = read_exact(sock, 4)
    if header[0] != TPKT_VERSION:
        raise ValueError(f"Unsupported TPKT version: 0x{header[0]:02X}")
    total_len = int.from_bytes(header[2:4], "big")
    if total_len < 4:
        raise ValueError(f"Invalid TPKT length: {total_len}")
    return read_exact(sock, total_len - 4)


def wrap_tpkt(payload: bytes) -> bytes:
    total_len = 4 + len(payload)
    return bytes([TPKT_VERSION, 0x00]) + total_len.to_bytes(2, "big") + payload


def parse_cotp_params(raw_params: bytes) -> dict[int, bytes]:
    params: dict[int, bytes] = {}
    idx = 0
    while idx + 2 <= len(raw_params):
        code = raw_params[idx]
        plen = raw_params[idx + 1]
        val_start = idx + 2
        val_end = val_start + plen
        if val_end > len(raw_params):
            break
        params[code] = raw_params[val_start:val_end]
        idx = val_end
    return params


def build_cotp_cc(cr_payload: bytes) -> bytes:
    dst_ref = cr_payload[4:6] if len(cr_payload) >= 6 else b"\x00\x01"
    src_ref = b"\x00\x01"
    params = parse_cotp_params(cr_payload[7:]) if len(cr_payload) > 7 else {}

    tpdu_size = params.get(0xC0, b"\x0A")
    calling_tsap = params.get(0xC1, b"\x01\x00")
    called_tsap = params.get(0xC2, b"\x01\x02")

    cc_body = bytearray()
    cc_body.append(COTP_PDU_CC)
    cc_body += dst_ref
    cc_body += src_ref
    cc_body.append(0x00)  # Class 0
    cc_body += bytes([0xC0, len(tpdu_size)]) + tpdu_size
    cc_body += bytes([0xC1, len(calling_tsap)]) + calling_tsap
    cc_body += bytes([0xC2, len(called_tsap)]) + called_tsap

    # COTP length byte excludes the length indicator itself
    return wrap_tpkt(bytes([len(cc_body)]) + bytes(cc_body))


def build_s7_ack_data(pdu_ref: int, params: bytes, data: bytes, err_class: int = 0, err_code: int = 0) -> bytes:
    s7_header = struct.pack(
        ">BBHHHHBB",
        S7_PROTOCOL_ID,
        S7_ROSCTR_ACK_DATA,
        0x0000,
        pdu_ref,
        len(params),
        len(data),
        err_class,
        err_code,
    )
    cotp_dt = b"\x02\xF0\x80"
    return wrap_tpkt(cotp_dt + s7_header + params + data)


def handle_s7_pdu(memory: VirtualS7Memory, s7_pdu: bytes) -> bytes:
    if len(s7_pdu) < 10 or s7_pdu[0] != S7_PROTOCOL_ID or s7_pdu[1] != S7_ROSCTR_JOB:
        raise ValueError("Invalid S7Comm job PDU")

    pdu_ref = int.from_bytes(s7_pdu[4:6], "big")
    param_len = int.from_bytes(s7_pdu[6:8], "big")
    data_len = int.from_bytes(s7_pdu[8:10], "big")
    params = s7_pdu[10 : 10 + param_len]
    data = s7_pdu[10 + param_len : 10 + param_len + data_len]

    if not params:
        return build_s7_ack_data(pdu_ref, b"", b"", err_class=0x81, err_code=0x04)

    func = params[0]

    if func == S7_FUNC_SETUP_COMM and len(params) >= 8:
        max_amq_calling = int.from_bytes(params[2:4], "big") or 1
        max_amq_called = int.from_bytes(params[4:6], "big") or 1
        req_pdu_size = int.from_bytes(params[6:8], "big") or 480
        negotiated_pdu = min(max(req_pdu_size, 240), 960)
        resp_param = struct.pack(">BBHHH", S7_FUNC_SETUP_COMM, 0x00, max_amq_calling, max_amq_called, negotiated_pdu)
        print(f"S7 SetupComm: negotiated_pdu={negotiated_pdu}", flush=True)
        return build_s7_ack_data(pdu_ref, resp_param, b"")

    if func == S7_FUNC_READ_VAR and len(params) >= 2:
        item_count = params[1]
        resp_data = bytearray()
        p_off = 2
        for idx in range(item_count):
            if p_off + 12 > len(params):
                resp_data += bytes([S7_RC_ADDR_OUT_OF_RANGE, 0x00, 0x00, 0x00])
                continue
            item = params[p_off : p_off + 12]
            p_off += 12

            ts = item[3]
            count = int.from_bytes(item[4:6], "big")
            db_num = int.from_bytes(item[6:8], "big")
            area = item[8]
            bit_addr = (item[9] << 16) | (item[10] << 8) | item[11]
            start_byte = bit_addr // 8
            bit_offset = bit_addr % 8

            if start_byte + max(1, count) - 1 > 65535:
                resp_data += bytes([S7_RC_ADDR_OUT_OF_RANGE, 0x00, 0x00, 0x00])
                continue

            if ts == S7_TS_BIT:
                bit_val = memory.read_bit(area, db_num, start_byte, bit_offset)
                payload = bytes([1 if bit_val else 0])
                resp_data += bytes([S7_RC_OK, S7_DATA_TS_BIT]) + (1).to_bytes(2, "big") + payload
            else:
                unit_bytes = 1 if ts == S7_TS_BYTE else (2 if ts == S7_TS_WORD or area in (S7_AREA_T, S7_AREA_C) else (4 if ts == S7_TS_DWORD else 1))
                total_bytes = count * unit_bytes
                payload = memory.read_bytes(area, db_num, start_byte, total_bytes)
                resp_data += bytes([S7_RC_OK, S7_DATA_TS_OCTET]) + (total_bytes * 8).to_bytes(2, "big") + payload

            if idx < item_count - 1 and (len(payload) % 2 == 1):
                resp_data.append(0x00)

            print(
                f"S7 read: area=0x{area:02X}, db={db_num}, byte={start_byte}.{bit_offset}, count={count}",
                flush=True,
            )

        resp_param = bytes([S7_FUNC_READ_VAR, item_count])
        return build_s7_ack_data(pdu_ref, resp_param, bytes(resp_data))

    if func == S7_FUNC_WRITE_VAR and len(params) >= 2:
        item_count = params[1]
        resp_data = bytearray()
        p_off = 2
        d_off = 0
        for idx in range(item_count):
            if p_off + 12 > len(params) or d_off + 4 > len(data):
                resp_data.append(S7_RC_ADDR_OUT_OF_RANGE)
                continue

            item = params[p_off : p_off + 12]
            p_off += 12

            ts = item[3]
            count = int.from_bytes(item[4:6], "big")
            db_num = int.from_bytes(item[6:8], "big")
            area = item[8]
            bit_addr = (item[9] << 16) | (item[10] << 8) | item[11]
            start_byte = bit_addr // 8
            bit_offset = bit_addr % 8

            d_ts = data[d_off + 1]
            d_len = int.from_bytes(data[d_off + 2 : d_off + 4], "big")
            d_off += 4

            if d_ts == S7_DATA_TS_BIT or ts == S7_TS_BIT:
                byte_len = max(1, d_len if d_ts == S7_DATA_TS_BIT else count)
                payload = data[d_off : d_off + byte_len]
                d_off += byte_len
                if len(payload) >= 1:
                    memory.write_bit(area, db_num, start_byte, bit_offset, payload[0] != 0)
            else:
                byte_len = (d_len + 7) // 8 if d_ts == S7_DATA_TS_OCTET else d_len
                payload = data[d_off : d_off + byte_len]
                d_off += byte_len
                memory.write_bytes(area, db_num, start_byte, payload)

            if idx < item_count - 1 and (len(payload) % 2 == 1) and d_off < len(data):
                d_off += 1

            resp_data.append(S7_RC_OK)
            print(
                f"S7 write: area=0x{area:02X}, db={db_num}, byte={start_byte}.{bit_offset}, len={len(payload)}",
                flush=True,
            )

        resp_param = bytes([S7_FUNC_WRITE_VAR, item_count])
        return build_s7_ack_data(pdu_ref, resp_param, bytes(resp_data))

    return build_s7_ack_data(pdu_ref, bytes([func, 0x00]), b"", err_class=0x81, err_code=0x04)


class ThreadedTcpServer(socketserver.ThreadingTCPServer):
    allow_reuse_address = True
    daemon_threads = True


class SiemensS7Handler(socketserver.BaseRequestHandler):
    def handle(self) -> None:
        memory: VirtualS7Memory = self.server.memory  # type: ignore[attr-defined]
        self.request.settimeout(10)
        while True:
            try:
                cotp_payload = read_tpkt_frame(self.request)
                if len(cotp_payload) < 2:
                    return
                pdu_type = cotp_payload[1]
                if pdu_type == COTP_PDU_CR:
                    self.request.sendall(build_cotp_cc(cotp_payload))
                elif pdu_type == COTP_PDU_DT:
                    hdr_len = cotp_payload[0]
                    s7_start = hdr_len + 1
                    if s7_start >= len(cotp_payload):
                        return
                    response = handle_s7_pdu(memory, cotp_payload[s7_start:])
                    self.request.sendall(response)
                else:
                    return
            except (ConnectionError, OSError, socket.timeout, ValueError):
                return


def probe_server(host: str, port: int, timeout_seconds: float) -> bool:
    """Perform a full COTP CR/CC + S7 SetupCommunication + DB1.DBW0 ReadVar readiness probe."""
    with socket.create_connection((host, port), timeout=timeout_seconds) as sock:
        sock.settimeout(timeout_seconds)

        # 1. COTP CR
        cr = wrap_tpkt(bytes([
            0x11, COTP_PDU_CR, 0x00, 0x00, 0x00, 0x01, 0x00,
            0xC0, 0x01, 0x0A,
            0xC1, 0x02, 0x01, 0x00,
            0xC2, 0x02, 0x01, 0x01,
        ]))
        sock.sendall(cr)
        cc = read_tpkt_frame(sock)
        if len(cc) < 2 or cc[1] != COTP_PDU_CC:
            return False

        # 2. SetupCommunication
        setup_param = struct.pack(">BBHHH", S7_FUNC_SETUP_COMM, 0x00, 1, 1, 480)
        setup_s7 = struct.pack(">BBHHHH", S7_PROTOCOL_ID, S7_ROSCTR_JOB, 0x0000, 0x0001, len(setup_param), 0) + setup_param
        sock.sendall(wrap_tpkt(b"\x02\xF0\x80" + setup_s7))
        setup_resp = read_tpkt_frame(sock)
        if len(setup_resp) < 15 or setup_resp[3] != S7_PROTOCOL_ID or setup_resp[4] != S7_ROSCTR_ACK_DATA:
            return False

        # 3. ReadVar DB1.DBW0 (2 bytes)
        read_param = bytes([
            S7_FUNC_READ_VAR, 0x01,
            0x12, 0x0A, 0x10, S7_TS_BYTE,
            0x00, 0x02,  # 2 bytes
            0x00, 0x01,  # DB1
            S7_AREA_DB,
            0x00, 0x00, 0x00,
        ])
        read_s7 = struct.pack(">BBHHHH", S7_PROTOCOL_ID, S7_ROSCTR_JOB, 0x0000, 0x0002, len(read_param), 0) + read_param
        sock.sendall(wrap_tpkt(b"\x02\xF0\x80" + read_s7))
        read_resp = read_tpkt_frame(sock)
        if len(read_resp) < 21 or read_resp[17] != S7_RC_OK:
            return False

        return True


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Run ClearVision virtual Siemens S7 (ISO-on-TCP) PLC server.")
    parser.add_argument("--host", default="127.0.0.1", help="Listen or probe host address (default: 127.0.0.1).")
    parser.add_argument("--port", type=int, default=1102, help="S7 TCP port (default: 1102).")
    parser.add_argument("--probe", action="store_true", help="Probe a running virtual S7 server and exit 0 if ready.")
    parser.add_argument("--timeout", type=float, default=3.0, help="Probe timeout in seconds (default: 3.0).")
    return parser.parse_args()


def main() -> None:
    args = parse_args()
    if args.probe:
        try:
            ok = probe_server(args.host, args.port, args.timeout)
        except Exception:
            ok = False
        raise SystemExit(0 if ok else 1)

    stop_event = threading.Event()
    signal.signal(signal.SIGINT, lambda _signum, _frame: stop_event.set())
    signal.signal(signal.SIGTERM, lambda _signum, _frame: stop_event.set())

    server = ThreadedTcpServer((args.host, args.port), SiemensS7Handler)
    server.memory = VirtualS7Memory()  # type: ignore[attr-defined]
    thread = threading.Thread(target=server.serve_forever, name="virtual-s7-plc", daemon=True)
    thread.start()
    print(f"Virtual Siemens S7 PLC listening on {args.host}:{args.port}", flush=True)

    try:
        while not stop_event.wait(0.2):
            pass
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=2)


if __name__ == "__main__":
    main()
