#!/usr/bin/env python3
"""Self-contained smoke test client for the ClearVision virtual TCP peer."""

from __future__ import annotations

import argparse
from contextlib import contextmanager
from pathlib import Path
import socket
import sys
import threading
from typing import Iterator

CURRENT_DIR = Path(__file__).resolve().parent
if str(CURRENT_DIR) not in sys.path:
    sys.path.insert(0, str(CURRENT_DIR))

from virtual_tcp_peer import (  # noqa: E402
    PeerConfig,
    create_tcp_peer_server,
    unescape_control_sequences,
)


def recv_until_delimiter(sock: socket.socket, delimiter: bytes) -> bytes:
    buffer = bytearray()
    while True:
        idx = buffer.find(delimiter)
        if idx != -1:
            return bytes(buffer[:idx])
        chunk = sock.recv(4096)
        if not chunk:
            raise RuntimeError(f"Connection closed before receiving delimiter {delimiter!r}.")
        buffer.extend(chunk)


def run_text_roundtrips(host: str, port: int, delimiter: str, timeout: float) -> None:
    delimiter_bytes = delimiter.encode("utf-8")
    cases = [
        ("PING", "PONG"),
        ("TRIG", "START"),
        ("RESULT,OK,4", "ACK:RESULT,OK,4"),
    ]

    with socket.create_connection((host, port), timeout=timeout) as sock:
        sock.settimeout(timeout)
        for request, expected in cases:
            sock.sendall(f"{request}{delimiter}".encode("utf-8"))
            actual = recv_until_delimiter(sock, delimiter_bytes).decode("utf-8")
            if actual != expected:
                raise RuntimeError(f"Request {request!r}: expected {expected!r}, got {actual!r}.")


@contextmanager
def running_in_process_peer(config: PeerConfig) -> Iterator[tuple[str, int]]:
    stop_event = threading.Event()
    server = create_tcp_peer_server("127.0.0.1", 0, config=config, stop_event=stop_event, quiet=True)
    thread = threading.Thread(
        target=server.serve_forever,
        kwargs={"poll_interval": 0.05},
        name="virtual-tcp-peer-test",
        daemon=True,
    )
    thread.start()
    try:
        host, port = server.server_address[:2]
        yield host, int(port)
    finally:
        stop_event.set()
        server.shutdown()
        server.server_close()
        thread.join(timeout=2)


def run_in_process_extra_checks(delimiter: str, timeout: float) -> None:
    # Verify --static-reply override for non-PING/TRIG commands.
    with running_in_process_peer(PeerConfig(mode="text", delimiter=delimiter, static_reply="ACK")) as (host, port):
        delimiter_bytes = delimiter.encode("utf-8")
        with socket.create_connection((host, port), timeout=timeout) as sock:
            sock.settimeout(timeout)
            sock.sendall(f"RESULT,NG,1{delimiter}".encode("utf-8"))
            actual = recv_until_delimiter(sock, delimiter_bytes).decode("utf-8")
            if actual != "ACK":
                raise RuntimeError(f"Static reply check: expected 'ACK', got {actual!r}.")

    # Verify --no-reply suppresses replies (SendOnly testing).
    with running_in_process_peer(PeerConfig(mode="text", delimiter=delimiter, no_reply=True)) as (host, port):
        with socket.create_connection((host, port), timeout=timeout) as sock:
            sock.settimeout(0.15)
            sock.sendall(f"PING{delimiter}".encode("utf-8"))
            try:
                data = sock.recv(64)
            except socket.timeout:
                data = b""
            if data:
                raise RuntimeError(f"No-reply check expected silence, got {data!r}.")

    # Verify hex mode raw byte echo.
    with running_in_process_peer(PeerConfig(mode="hex")) as (host, port):
        payload = bytes.fromhex("AA 55 01 02")
        with socket.create_connection((host, port), timeout=timeout) as sock:
            sock.settimeout(timeout)
            sock.sendall(payload)
            reply = sock.recv(len(payload))
            if reply != payload:
                raise RuntimeError(f"Hex echo check: expected {payload.hex()}, got {reply.hex()}.")


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Smoke test the ClearVision virtual TCP peer.")
    parser.add_argument("--host", default="127.0.0.1", help="Target host when using --connect.")
    parser.add_argument("--port", type=int, default=19000, help="Target port when using --connect.")
    parser.add_argument("--delimiter", default=r"\r\n", help=r"Frame delimiter (default: \r\n).")
    parser.add_argument("--timeout", type=float, default=5.0, help="Socket timeout in seconds.")
    parser.add_argument(
        "--connect",
        action="store_true",
        help="Connect to an already running TCP peer instead of starting an in-process instance.",
    )
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    delimiter = unescape_control_sequences(args.delimiter)
    try:
        if args.connect:
            run_text_roundtrips(args.host, args.port, delimiter, args.timeout)
            print(f"Virtual TCP peer smoke test passed ({args.host}:{args.port}).")
        else:
            with running_in_process_peer(PeerConfig(mode="text", delimiter=delimiter)) as (host, port):
                run_text_roundtrips(host, port, delimiter, args.timeout)
            run_in_process_extra_checks(delimiter, args.timeout)
            print("Virtual TCP peer self-test passed (PING, TRIG, RESULT,OK,4 + static/no-reply/hex).")
        return 0
    except Exception as exc:
        print(f"Virtual TCP peer test failed: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
