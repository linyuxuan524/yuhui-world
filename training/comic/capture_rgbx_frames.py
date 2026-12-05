"""Capture real pre-network 640x480 RGBX frames from the existing production app.

This tool does not program FPGA/Flash, change the model, touch sensor registers,
or use a phone/display recording. Frames sampled by one invocation share one
clip_id and one split. JTAG readback makes them temporally sampled frames, not
an adjacent-30-fps video; the manifest records that limitation explicitly.
"""
from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import json
from pathlib import Path
import re
import sys
import time

import numpy as np
from PIL import Image

E = Path(__file__).resolve().parent
R = E.parents[1]
sys.path.insert(0, str(R / "tools"))
from stage9_board import Session  # noqa: E402
from preprocess import read_rgbx, rgbx_to_rgb  # noqa: E402


def sha(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def save_json(path: Path, value) -> None:
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def one_index(mask: int) -> int:
    if not mask or mask & (mask - 1):
        raise RuntimeError(f"expected one owned buffer bit, got 0x{mask:x}")
    return mask.bit_length() - 1


def main() -> None:
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--board-connected", action="store_true")
    p.add_argument("--split", choices=("train", "validation", "test"), required=True)
    p.add_argument("--clip-id", required=True)
    p.add_argument("--frames", type=int, default=20)
    p.add_argument("--interval", type=float, default=0.35, help="live-camera seconds between readbacks")
    p.add_argument("--subject-id", default="none", help="pseudonymous person ID; never a real name")
    p.add_argument("--has-face", action="store_true")
    p.add_argument("--angle", choices=("none", "front", "three_quarter", "side"), default="none")
    p.add_argument("--exposure", choices=("low", "normal", "high"), default="normal")
    p.add_argument("--distance", choices=("none", "near", "mid", "far"), default="none")
    p.add_argument("--occlusion", choices=("none", "partial"), default="none")
    p.add_argument("--tags", nargs="*", default=[])
    a = p.parse_args()
    if not a.board_connected:
        p.error("explicit connected-board confirmation is required")
    if not re.fullmatch(r"[a-z0-9][a-z0-9_-]{2,63}", a.clip_id):
        p.error("clip-id must be 3..64 lowercase letters/digits/_/-")
    if not re.fullmatch(r"[a-z0-9][a-z0-9_-]{1,31}|none", a.subject_id):
        p.error("subject-id must be pseudonymous lowercase text")
    if not 1 <= a.frames <= 60 or not 0.1 <= a.interval <= 10:
        p.error("frames must be 1..60 and interval 0.1..10 seconds")
    if a.has_face and (a.angle == "none" or a.distance == "none" or a.subject_id == "none"):
        p.error("face clips require --subject-id, --angle and --distance")
    if not a.has_face and (a.angle != "none" or a.distance != "none" or a.subject_id != "none"):
        p.error("non-face clips must keep face metadata at none")

    clip_dir = E / "data/captured" / a.split / a.clip_id
    if clip_dir.exists():
        raise SystemExit(f"refusing to overwrite existing clip: {clip_dir}")
    frames_dir = clip_dir / "frames"
    frames_dir.mkdir(parents=True)
    clip = {
        "clip_id": a.clip_id, "split": a.split, "created": dt.datetime.now().astimezone().isoformat(),
        "source": "real_board_pre_network_RGBX_640x480", "phone_or_display_recording": False,
        "temporally_adjacent_30fps": False,
        "temporal_note": "JTAG readback samples live frames with gaps; do not use as adjacent-video evidence.",
        "metadata": {"subject_id": a.subject_id, "has_face": a.has_face, "angle": a.angle,
                     "exposure": a.exposure, "distance": a.distance, "occlusion": a.occlusion,
                     "tags": a.tags},
        "frames": [], "status": "STARTED", "flash_written": False, "sensor_writes": False,
        "model_changed": False,
    }
    save_json(clip_dir / "clip.json", clip)
    board = None
    recovery = None
    cache_stub_used = False
    success = False

    def valid(registers):
        if registers[0] != 0x4C313505 or registers[13:15] != [0, 0] or registers[15] & 0x800:
            raise RuntimeError(f"invalid production state: {registers}")

    def restore_live():
        nonlocal cache_stub_used
        if board is None or recovery is None:
            return
        board.halt()
        if cache_stub_used:
            board.rpc(f"reg pc 0x{recovery['pc']:08x}")
            cache_stub_used = False
        board.rpc(f"mww 0xf8110004 {recovery['control']}")
        board.rpc("resume")

    def drain(control):
        board.rpc(f"mww 0xf8110004 {control & ~1}")
        previous = None
        stable = 0
        deadline = time.monotonic() + 4
        while time.monotonic() < deadline:
            time.sleep(0.08)
            registers = board.rd(0xF8110000, 24)
            valid(registers)
            key = tuple(registers[8:11] + [registers[15], registers[16], registers[17]])
            stable = stable + 1 if key == previous else 0
            previous = key
            result_mask = (registers[15] >> 8) & 7
            if stable >= 2 and registers[9] == registers[10] and result_mask and not result_mask & (result_mask - 1):
                return registers
        raise TimeoutError("frame ownership did not drain")

    def dump(address: int, destination: Path) -> None:
        size = 640 * 480 * 4
        with destination.open("xb") as f:
            for offset in range(0, size, 65536):
                count = min(65536, size - offset)
                part = destination.with_suffix(f".{offset:08x}.part")
                board.rpc(f"dump_image {{{part.as_posix()}}} 0x{address + offset:08x} {count}")
                data = part.read_bytes()
                part.unlink()
                if len(data) != count:
                    raise RuntimeError(f"short JTAG read at {offset}: {len(data)} != {count}")
                f.write(data)

    try:
        board = Session(clip_dir)
        board.sock.settimeout(10)
        if board.rpc("fpga_spinal.cpu0 curstate") != "running":
            raise RuntimeError("production CPU is not running; cold-load/recover it first")
        board.halt()
        pc_text = board.rpc("reg pc")
        match = re.search(r"0x([0-9a-fA-F]+)", pc_text)
        if not match:
            raise RuntimeError(f"cannot parse PC: {pc_text}")
        registers = board.rd(0xF8110000, 24)
        valid(registers)
        if not registers[1] & 9 == 9 or registers[10] <= 0:
            raise RuntimeError("verified live production application is not active")
        recovery = {"pc": int(match[1], 16), "control": registers[1] | 4}
        board.rpc(f"mww 0xf8110004 {recovery['control']}")
        board.rpc("resume")

        for frame_number in range(a.frames):
            time.sleep(a.interval)
            board.halt()
            registers = drain(recovery["control"])
            owned = (registers[15] & 15) & ~((registers[15] >> 4) & 15)
            slot = one_index(owned)
            source_id = registers[17]
            if board.rd(0xF9000F80, 3) != [0x500F, 0x100F, 0x100073]:
                raise RuntimeError("cache fence stub mismatch")
            cache_stub_used = True
            board.rpc("resume 0xf9000f80")
            board.rpc("wait_halt 10000")
            stem = f"frame_{frame_number:06d}"
            rgbx_path = frames_dir / f"{stem}.rgbx"
            dump(0x01000000 + slot * 0x200000, rgbx_path)
            rgbx = read_rgbx(rgbx_path)
            rgb = rgbx_to_rgb(rgbx)
            Image.fromarray(rgb).save(frames_dir / f"{stem}.png")
            record = {
                "frame_id": f"{a.clip_id}_{frame_number:06d}", "frame_number": frame_number,
                "source_id": source_id, "captured": dt.datetime.now().astimezone().isoformat(),
                "rgbx": str(rgbx_path.relative_to(E)).replace("\\", "/"),
                "preview": str((frames_dir / f"{stem}.png").relative_to(E)).replace("\\", "/"),
                "bytes": rgbx_path.stat().st_size, "sha256": sha(rgbx_path),
                "x_channel_all_zero": bool((rgbx[:, :, 3] == 0).all()),
            }
            clip["frames"].append(record)
            save_json(clip_dir / "clip.json", clip)
            board.rpc(f"reg pc 0x{recovery['pc']:08x}")
            cache_stub_used = False
            board.rpc(f"mww 0xf8110004 {recovery['control']}")
            board.rpc("resume")
            print(f"CAPTURED {frame_number + 1}/{a.frames} source_id={source_id}", flush=True)
        clip["status"] = "COMPLETE"
        success = True
    except Exception as exc:
        clip["status"] = "FAILED"
        clip["error"] = repr(exc)
    finally:
        if board is not None:
            if not success:
                try:
                    restore_live()
                except Exception as restore_exc:
                    clip["restore_error"] = repr(restore_exc)
                    clip["manual_recovery_required"] = True
            board.close()
        save_json(clip_dir / "clip.json", clip)
    print(json.dumps({"directory": str(clip_dir), "status": clip["status"], "frames": len(clip["frames"])}, ensure_ascii=False))
    if not success:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
