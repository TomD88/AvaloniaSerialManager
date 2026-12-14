#!/usr/bin/env python3
"""Per-operation token report for this repository.

Prints:
  * real token counters of the current session (from OpenCode's SQLite DB)
  * the delta since the previous invocation (i.e. the last operation)
  * savings attributed to opencode-trim (via its `opencode-trim-stats` RPC)

token-pilot and DCP do not persist counters we can read from the shell: their
numbers come from the `token-pilot` MCP tool (`session_analytics`) and from the
`compress` tool output respectively.

Usage:  python3 .opencode/bin/token-report.py [--json]
"""

from __future__ import annotations

import json
import os
import subprocess
import sqlite3
import sys
from pathlib import Path

PROJECT_DIR = Path(__file__).resolve().parents[2]
DB_PATH = Path.home() / ".local/share/opencode/opencode.db"
STATE_DIR = Path("/tmp/opencode/token-report")
CHARS_PER_TOKEN = 4


def session_id() -> str:
    env = os.environ.get("OPENCODE_SESSION_ID")
    if env:
        return env
    with sqlite3.connect(f"file:{DB_PATH}?mode=ro", uri=True) as db:
        row = db.execute(
            "select id from session_v2 where directory = ? order by time_updated desc limit 1",
            (str(PROJECT_DIR),),
        ).fetchone()
    return row[0] if row else ""


def counters(sid: str) -> dict:
    with sqlite3.connect(f"file:{DB_PATH}?mode=ro", uri=True) as db:
        row = db.execute(
            "select tokens_input, tokens_output, tokens_reasoning, tokens_cache_read, cost "
            "from session_v2 where id = ?",
            (sid,),
        ).fetchone()
        rows = db.execute(
            "select data from session_message where session_id = ? and type = 'assistant' "
            "order by seq desc limit 8",
            (sid,),
        ).fetchall()
    total = {
        "input": row[0] or 0,
        "output": row[1] or 0,
        "reasoning": row[2] or 0,
        "cache_read": row[3] or 0,
        "cost": row[4] or 0,
    }
    turn = {}
    for (raw,) in rows:
        data = json.loads(raw)
        tokens = data.get("tokens")
        if tokens:
            turn = {
                "input": tokens.get("input", 0),
                "output": tokens.get("output", 0),
                "reasoning": tokens.get("reasoning", 0),
                "cache_read": (tokens.get("cache") or {}).get("read", 0),
            }
            break
    return {"total": total, "turn": turn}


def previous(sid: str) -> dict | None:
    path = STATE_DIR / f"{sid}.json"
    if not path.exists():
        return None
    try:
        return json.loads(path.read_text())
    except (OSError, ValueError):
        return None


def save_state(sid: str, total: dict) -> None:
    STATE_DIR.mkdir(parents=True, exist_ok=True)
    (STATE_DIR / f"{sid}.json").write_text(json.dumps(total))


def trim_stats(sid: str) -> dict | None:
    binary = Path.home() / ".opencode/bin/opencode"
    if not binary.exists():
        return None
    payload = json.dumps({"input": {"sessionID": sid}})
    try:
        result = subprocess.run(
            [
                str(binary), "api", "post",
                "/api/rpc/opencode-trim-stats/snapshot",
                "-d", payload,
            ],
            capture_output=True,
            text=True,
            timeout=20,
        )
    except (OSError, subprocess.SubprocessError):
        return None
    try:
        return json.loads(result.stdout).get("output")
    except ValueError:
        return None


def fmt(value: int | float) -> str:
    if value >= 1_000_000:
        return f"{value / 1_000_000:.2f}M"
    if value >= 1_000:
        return f"{value / 1_000:.1f}k"
    return str(int(value))


def main() -> int:
    as_json = "--json" in sys.argv
    sid = session_id()
    if not sid:
        print("no OpenCode session found for this directory", file=sys.stderr)
        return 1

    now = counters(sid)
    before = previous(sid)
    delta = None
    if before:
        delta = {key: now["total"][key] - before.get(key, 0) for key in now["total"]}

    report = {"sessionID": sid, "total": now["total"], "turn": now["turn"], "delta": delta}
    trim = trim_stats(sid)
    if trim:
        shell = trim.get("shell") or {}
        filtering = trim.get("filtering") or {}
        pruning = trim.get("pruning") or {}
        saved_chars = (
            (shell.get("savedChars") or 0)
            + (filtering.get("savedChars") or 0)
            + (pruning.get("removedChars") or 0)
        )
        context = trim.get("context") or {}
        report["trim"] = {
            "shell_chars": shell.get("savedChars") or 0,
            "shell_runs": shell.get("runs") or 0,
            "filter_chars": filtering.get("savedChars") or 0,
            "filter_runs": filtering.get("runs") or 0,
            "prune_chars": pruning.get("removedChars") or 0,
            "prune_drops": pruning.get("drops") or 0,
            "saved_tokens": round(saved_chars / CHARS_PER_TOKEN),
            "context_ratio": context.get("ratio"),
        }

    save_state(sid, now["total"])

    if as_json:
        print(json.dumps(report, indent=2))
        return 0

    turn = now["turn"]
    print("TOKENS  questa operazione / turno")
    print(
        f"  turno   in {fmt(turn.get('input', 0))}  out {fmt(turn.get('output', 0))}"
        f"  reasoning {fmt(turn.get('reasoning', 0))}  cache-read {fmt(turn.get('cache_read', 0))}"
    )
    if delta:
        print(
            "  delta   "
            f"in +{fmt(delta['input'])}  out +{fmt(delta['output'])}"
            f"  reasoning +{fmt(delta['reasoning'])}  cache-read +{fmt(delta['cache_read'])}"
        )
    else:
        print("  delta   prima misurazione, nessun confronto")
    total = now["total"]
    print(
        f"  sessione in {fmt(total['input'])}  out {fmt(total['output'])}"
        f"  reasoning {fmt(total['reasoning'])}  cache-read {fmt(total['cache_read'])}"
    )

    if "trim" in report:
        t = report["trim"]
        parts = []
        if t["shell_runs"]:
            parts.append(f"shell {t['shell_runs']}x -{fmt(t['shell_chars'])} char")
        if t["filter_runs"]:
            parts.append(f"filtri {t['filter_runs']}x -{fmt(t['filter_chars'])} char")
        if t["prune_drops"]:
            parts.append(f"prune {t['prune_drops']}x -{fmt(t['prune_chars'])} char")
        detail = ", ".join(parts) if parts else "nessuna compressione in questa sessione"
        ratio = t["context_ratio"]
        context = f"  contesto {ratio:.0%}" if isinstance(ratio, (int, float)) else ""
        print(f"  trim    ~{fmt(t['saved_tokens'])} token risparmiati ({detail}){context}")
    else:
        print("  trim    RPC non disponibile")

    print("  tp/dcp  usa token-pilot session_analytics e l'output di compress")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
