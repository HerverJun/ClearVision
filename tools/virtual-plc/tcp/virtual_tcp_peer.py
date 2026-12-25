#!/usr/bin/env python3
"""Local virtual TCP peer for ClearVision laboratory development and smoke testing."""

from __future__ import annotations

import argparse
from dataclasses import dataclass
from datetime import datetime
import signal
import socket
import socketserver
import threading


def unescape_control_sequences(text: str) -> str:
    """Decode common escaped control sequences (\\r, \\n, \\t, \\\\)."""
    if not text or "\\" not in text:
        return text

    result: list[str] = []
    idx = 0
    length = len(text)
    mapping = {"r": "\r", "n": "\n", "t": "\t", "\\": "\\"}
    while idx < length:
        ch = text[idx]
        if ch == "\\" and idx + 1 < length and text[idx + 1] in mapping:
            result.append(mapping[text[idx + 1]])
            idx += 2
            continue
        result.append(ch)
        idx += 1
    return "".join(result)


def format_timestamp() -> str:
    return datetime.now().strftime("%Y-%m-%d %H:%M:%S.%f")[:-3]


def parse_hex_bytes(hex_text: str) -> bytes:
    cleaned = "".join(hex_text.split())
    if not cleaned:
        return b""
    return bytes.fromhex(cleaned)


@dataclass(frozen=True)
class PeerConfig:
    mode: str = "text"
    delimiter: str = "\r\n"
    ack_prefix: str = "ACK:"
    static_reply: str | None = None
    no_reply: bool = False
    encoding: str = "utf-8"

    @property
    def delimiter_bytes(self) -> bytes:
        return self.delimiter.encode(self.encoding)


def build_text_reply(message: str, config: PeerConfig) -> str | None:
    if config.no_reply:
        return None

    normalized = message.strip().upper()
    if normalized == "PING":
        body = "PONG"
    elif normalized in ("TRIG", "TRIGGER"):
        body = "START"
    elif config.static_reply is not None:
        body = config.static_reply
    else:
        body = f"{config.ack_prefix}{message}"
    return f"{body}{config.delimiter}"


def build_hex_reply(payload: bytes, config: PeerConfig) -> bytes | None:
    if config.no_reply:
        return None
    if config.static_reply is not None:
        return parse_hex_bytes(config.static_reply)
    return payload


def extract_text_frames(buffer: bytearray, delimiter_bytes: bytes) -> list[bytes]:
    """Split buffered bytes into complete frames.

    When using the default CRLF delimiter, bare LF is also accepted so simple
    line clients (e.g. nc) interoperate smoothly without hanging.
    """
    frames: list[bytes] = []
    accept_bare_lf = delimiter_bytes == b"\r\n"

    while buffer:
        pos = buffer.find(delimiter_bytes)
        sep_len = len(delimiter_bytes)
        if accept_bare_lf:
            lf_pos = buffer.find(b"\n")
            if lf_pos != -1 and (pos == -1 or lf_pos < pos):
                pos = lf_pos
                sep_len = 1

        if pos == -1:
            break

        frame = bytes(buffer[:pos])
        if accept_bare_lf and sep_len == 1 and frame.endswith(b"\r"):
            frame = frame[:-1]
        del buffer[: pos + sep_len]
        frames.append(frame)

    return frames


class ThreadedTcpPeerServer(socketserver.ThreadingTCPServer):
    allow_reuse_address = True
    daemon_threads = True

    def __init__(
        self,
        server_address: tuple[str, int],
        config: PeerConfig,
        stop_event: threading.Event | None = None,
        quiet: bool = False,
    ) -> None:
        self.config = config
        self.stop_event = stop_event or threading.Event()
        self.quiet = quiet
        super().__init__(server_address, VirtualTcpPeerHandler)

    def log(self, message: str) -> None:
        if not self.quiet:
            print(f"[{format_timestamp()}] [TCP-PEER] {message}", flush=True)


class VirtualTcpPeerHandler(socketserver.BaseRequestHandler):
    def handle(self) -> None:
        server: ThreadedTcpPeerServer = self.server  # type: ignore[assignment]
        config = server.config
        peer = f"{self.client_address[0]}:{self.client_address[1]}"
        server.log(f"Client connected: {peer}")
        self.request.settimeout(0.5)

        try:
            if config.mode == "hex":
                self._handle_hex(server, config, peer)
            else:
                self._handle_text(server, config, peer)
        except (ConnectionError, OSError):
            pass
        finally:
            server.log(f"Client disconnected: {peer}")

    def _handle_text(self, server: ThreadedTcpPeerServer, config: PeerConfig, peer: str) -> None:
        buffer = bytearray()
        delimiter_bytes = config.delimiter_bytes

        while not server.stop_event.is_set():
            try:
                chunk = self.request.recv(4096)
            except socket.timeout:
                continue

            if not chunk:
                if buffer:
                    self._process_text_frame(server, config, peer, bytes(buffer))
                return

            buffer.extend(chunk)
            for raw_frame in extract_text_frames(buffer, delimiter_bytes):
                self._process_text_frame(server, config, peer, raw_frame)

    def _process_text_frame(
        self,
        server: ThreadedTcpPeerServer,
        config: PeerConfig,
        peer: str,
        raw_frame: bytes,
    ) -> None:
        message = raw_frame.decode(config.encoding, errors="replace")
        if message == "":
            return

        server.log(f"RX ({peer}): {message!r}")
        reply = build_text_reply(message, config)
        if reply is None:
            server.log(f"TX ({peer}): <suppressed by --no-reply>")
            return

        self.request.sendall(reply.encode(config.encoding))
        server.log(f"TX ({peer}): {reply!r}")

    def _handle_hex(self, server: ThreadedTcpPeerServer, config: PeerConfig, peer: str) -> None:
        while not server.stop_event.is_set():
            try:
                chunk = self.request.recv(4096)
            except socket.timeout:
                continue

            if not chunk:
                return

            rx_hex = chunk.hex(" ").upper()
            server.log(f"RX-HEX ({peer}): {rx_hex}")
            reply = build_hex_reply(chunk, config)
            if reply is None:
                server.log(f"TX-HEX ({peer}): <suppressed by --no-reply>")
                continue

            self.request.sendall(reply)
            server.log(f"TX-HEX ({peer}): {reply.hex(' ').upper()}")


def create_tcp_peer_server(
    host: str = "127.0.0.1",
    port: int = 19000,
    config: PeerConfig | None = None,
    stop_event: threading.Event | None = None,
    quiet: bool = False,
) -> ThreadedTcpPeerServer:
    return ThreadedTcpPeerServer(
        (host, port),
        config=config or PeerConfig(),
        stop_event=stop_event,
        quiet=quiet,
    )


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Run a ClearVision virtual TCP peer server.")
    parser.add_argument("--host", default="127.0.0.1", help="Listen address (default: 127.0.0.1).")
    parser.add_argument("--port", type=int, default=19000, help="Listen port (default: 19000).")
    parser.add_argument(
        "--mode",
        choices=("text", "hex"),
        default="text",
        help="Frame mode: text or hex (default: text).",
    )
    parser.add_argument(
        "--delimiter",
        default=r"\r\n",
        help=r"Frame delimiter in text mode, supports \r, \n, \t, \\ escapes (default: \r\n).",
    )
    parser.add_argument(
        "--ack-prefix",
        default="ACK:",
        help="Prefix for default text replies (default: ACK:).",
    )
    parser.add_argument(
        "--static-reply",
        default=None,
        help="Override default reply with a fixed text payload (or hex bytes in hex mode).",
    )
    parser.add_argument(
        "--no-reply",
        action="store_true",
        help="Log received frames without sending any reply (for SendOnly testing).",
    )
    parser.add_argument(
        "--encoding",
        default="utf-8",
        help="Text encoding used in text mode (default: utf-8).",
    )
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    delimiter = unescape_control_sequences(args.delimiter)
    if args.mode == "text" and not delimiter:
        raise SystemExit("Delimiter must not be empty in text mode.")

    if args.mode == "hex" and args.static_reply is not None:
        try:
            parse_hex_bytes(args.static_reply)
        except ValueError as exc:
            raise SystemExit(f"Invalid hex --static-reply: {exc}") from exc

    config = PeerConfig(
        mode=args.mode,
        delimiter=delimiter,
        ack_prefix=args.ack_prefix,
        static_reply=args.static_reply,
        no_reply=args.no_reply,
        encoding=args.encoding,
    )

    stop_event = threading.Event()
    signal.signal(signal.SIGINT, lambda _signum, _frame: stop_event.set())
    signal.signal(signal.SIGTERM, lambda _signum, _frame: stop_event.set())

    server = create_tcp_peer_server(args.host, args.port, config=config, stop_event=stop_event)
    server_thread = threading.Thread(
        target=server.serve_forever,
        kwargs={"poll_interval": 0.2},
        name="virtual-tcp-peer",
        daemon=True,
    )
    server_thread.start()

    bound_host, bound_port = server.server_address[:2]
    server.log(
        f"Listening on {bound_host}:{bound_port} "
        f"(mode={config.mode}, delimiter={config.delimiter!r}, no_reply={config.no_reply})"
    )

    try:
        while not stop_event.wait(0.2):
            pass
    finally:
        stop_event.set()
        server.shutdown()
        server.server_close()
        server_thread.join(timeout=2)
        server.log("Stopped.")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
