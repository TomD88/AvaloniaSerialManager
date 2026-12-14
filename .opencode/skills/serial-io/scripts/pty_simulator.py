#!/usr/bin/env python3
"""Create a Linux pseudo-terminal and stream serial-looking data into it.

The first line printed on stdout is the slave device path (e.g. /dev/pts/3).
Open that path from the app or from System.IO.Ports. Diagnostics and optional
echo of data written by the app go to stderr.

Examples:
    python3 pty_simulator.py --pattern json
    python3 pty_simulator.py --pattern nmea --interval-ms 1000
    python3 pty_simulator.py --text "temp=21.5;hum=48" --interval-ms 500 --echo
"""

from __future__ import annotations

import argparse
import math
import os
import pty
import random
import select
import sys
import time
import tty


def nmea(body: str) -> bytes:
    checksum = 0
    for char in body:
        checksum ^= ord(char)
    return f"${body}*{checksum:02X}\r\n".encode("ascii")


def build_payload(pattern: str, counter: int, custom_text: str | None) -> bytes:
    if custom_text is not None:
        return (custom_text + "\r\n").encode("utf-8")

    temperature = 21.5 + math.sin(counter / 6.0) * 0.8
    humidity = 48 + int(math.cos(counter / 9.0) * 3)

    if pattern == "json":
        return (
            f'{{"device":"sensor-01","temp":{temperature:.1f},'
            f'"hum":{humidity},"seq":{counter}}}\r\n'
        ).encode("ascii")

    if pattern == "csv":
        return f"temp={temperature:.2f},hum={humidity}\r\n".encode("ascii")

    if pattern == "nmea":
        return nmea(
            f"GPGGA,1235{counter % 60:02d},4807.038,N,01131.000,E,1,08,0.9,"
            f"545.4,M,46.9,M,,"
        )

    if pattern == "at":
        return b"AT\r\nOK\r\n" if counter % 2 == 0 else b"AT+GMR\r\nOK\r\n"

    if pattern == "binary":
        return bytes([0xAA, 0x55, 0x00, 0xFF]) + os.urandom(12)

    raise SystemExit(f"unknown pattern: {pattern}")


def drain(master: int, deadline: float, echo: bool, loopback: bool = False) -> bool:
    """Read data sent by the app until the deadline. Returns False on device loss."""
    while True:
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            return True

        readable, _, _ = select.select([master], [], [], remaining)
        if not readable:
            return True

        try:
            chunk = os.read(master, 4096)
        except BlockingIOError:
            return True
        except OSError as exc:
            print(f"pty closed: {exc}", file=sys.stderr)
            return False

        if not chunk:
            continue

        if echo:
            print(f"app -> pty: {chunk!r}", file=sys.stderr)

        if loopback:
            try:
                os.write(master, chunk)
            except OSError as exc:
                print(f"loopback failed: {exc}", file=sys.stderr)
                return False


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--pattern",
        choices=["json", "csv", "nmea", "at", "binary", "none"],
        default="json",
        help="simulated device output; 'none' stays silent (default: json)",
    )
    parser.add_argument(
        "--text",
        help="send this exact line instead of a built-in pattern",
    )
    parser.add_argument(
        "--interval-ms",
        type=int,
        default=250,
        help="delay between messages in milliseconds (default: 250)",
    )
    parser.add_argument(
        "--duration",
        type=float,
        default=0,
        help="stop after N seconds (default: run until Ctrl+C)",
    )
    parser.add_argument(
        "--echo",
        action="store_true",
        help="print bytes written by the app to stderr",
    )
    parser.add_argument(
        "--loopback",
        action="store_true",
        help="send bytes written by the app back to the app (simulated reply)",
    )
    args = parser.parse_args()

    interval = max(args.interval_ms, 10) / 1000.0
    master, slave = pty.openpty()
    # Raw mode keeps bytes verbatim: no CR/LF translation, no echo, no line editing.
    tty.setraw(slave)
    path = os.ttyname(slave)

    # The path must be the only stdout line so callers can capture it.
    print(path, flush=True)
    mode = "silent" if args.pattern == "none" and args.text is None else (args.text or args.pattern)
    print(
        f"streaming {mode} every {args.interval_ms} ms"
        f"{', loopback on' if args.loopback else ''}; Ctrl+C to stop",
        file=sys.stderr,
    )

    os.set_blocking(master, False)
    start = time.monotonic()
    counter = 0

    try:
        while True:
            if args.duration > 0 and time.monotonic() - start >= args.duration:
                break

            if args.text is not None or args.pattern != "none":
                payload = build_payload(args.pattern, counter, args.text)
                try:
                    os.write(master, payload)
                except BlockingIOError:
                    # Nobody is reading yet: drop the sample and keep going.
                    pass
                except OSError as exc:
                    print(f"write failed: {exc}", file=sys.stderr)
                    break

            if not drain(master, time.monotonic() + interval, args.echo, args.loopback):
                break

            counter += 1
    except KeyboardInterrupt:
        print("stopped", file=sys.stderr)
    finally:
        os.close(master)
        os.close(slave)

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
