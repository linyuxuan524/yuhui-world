"""Prepare reliable F2+ face-only targets and champion distillation inputs.

Expected per captured frame under teacher_labels/<frame_id>/:
  status.json              {"parser_reliable": bool, "confidence": number}
  F2plus.png               required only when reliable; exact frozen-LUT RGB
  reliable_face_mask.png   required only when reliable; white=trusted face pixels

Low-confidence frames become exact champion-only distillation samples. No
threshold is lowered and no label outside the trusted face mask is consumed.
"""
from __future__ import annotations

import hashlib
import json
from pathlib import Path
import sys

import numpy as np
from PIL import Image
import torch

E = Path(__file__).resolve().parent
sys.path.insert(0, str(E))
from preprocess import read_board_input  # noqa: E402
from model import load_state  # noqa: E402


def read_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8"))


def save_json(path: Path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def sha(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def boundary(index: np.ndarray) -> np.ndarray:
    result = np.zeros(index.shape, np.uint8)
    result[1:] |= index[1:] != index[:-1]
    result[:-1] |= index[:-1] != index[1:]
    result[:, 1:] |= index[:, 1:] != index[:, :-1]
    result[:, :-1] |= index[:, :-1] != index[:, 1:]
    return result


def exact_palette_indices(rgb: np.ndarray, palette: np.ndarray) -> np.ndarray:
    lut = {tuple(color.tolist()): i for i, color in enumerate(palette)}
    flat = rgb.reshape(-1, 3)
    unique, inverse = np.unique(flat, axis=0, return_inverse=True)
    missing = [tuple(value.tolist()) for value in unique if tuple(value.tolist()) not in lut]
    if missing:
        raise RuntimeError(f"F2+ contains {len(missing)} colours outside frozen 64-colour LUT; first={missing[:3]}")
    unique_indices = np.asarray([lut[tuple(value.tolist())] for value in unique], np.uint8)
    return unique_indices[inverse].reshape(rgb.shape[:2])


def project_face(mask640: np.ndarray, index640: np.ndarray, minimum: int = 8) -> tuple[np.ndarray, np.ndarray]:
    mask4 = mask640.reshape(120, 4, 160, 4).transpose(0, 2, 1, 3).reshape(120, 160, 16)
    index4 = index640.reshape(120, 4, 160, 4).transpose(0, 2, 1, 3).reshape(120, 160, 16)
    count = mask4.sum(axis=2)
    reliable = count >= minimum
    target = np.zeros((120, 160), np.uint8)
    for y, x in np.argwhere(reliable):
        values = index4[y, x][mask4[y, x]]
        target[y, x] = np.bincount(values, minlength=64).argmax()
    return reliable.astype(np.uint8), target


def main() -> None:
    dataset_path = E / "data/dataset_manifest.json"
    if not dataset_path.is_file() or not read_json(dataset_path).get("ready"):
        raise SystemExit("capture dataset gate is not ready; collect/audit 200-300 RGBX frames first")
    dataset = read_json(dataset_path)
    palette_doc = read_json(E / "champion_A2/data/palette.json")
    palette = np.asarray(palette_doc["rgb"], np.uint8)
    if palette.shape != (64, 3):
        raise RuntimeError("frozen palette shape drift")
    device = "cuda" if torch.cuda.is_available() else "cpu"
    champion, checkpoint = load_state(E / "champion_A2/checkpoints/fp32_checkpoint.pt", device)
    champion.eval()
    out_dir = E / "data/adaptation_samples"
    out_dir.mkdir(parents=True, exist_ok=True)
    records = []
    for record in dataset["records"]:
        frame_id = record["frame_id"]
        original, low = read_board_input(E / record["rgbx"])
        tensor = torch.from_numpy(low.transpose(2, 0, 1).copy()).unsqueeze(0).to(device).float() / 255.0
        with torch.no_grad():
            logits, boundary_logits = champion(tensor, False)
            champion_class = logits.argmax(1)[0].cpu().numpy().astype(np.uint8)
        label_dir = E / "teacher_labels" / frame_id
        status_path = label_dir / "status.json"
        if not status_path.is_file():
            raise RuntimeError(f"missing parser status for {frame_id}: {status_path}")
        status = read_json(status_path)
        reliable = bool(status.get("parser_reliable", False))
        adapt_mask = np.zeros((120, 160), np.uint8)
        face_target = champion_class.copy()
        teacher_status = "LOW_CONFIDENCE_CHAMPION_FALLBACK"
        if reliable:
            f2_path, mask_path = label_dir / "F2plus.png", label_dir / "reliable_face_mask.png"
            if not f2_path.is_file() or not mask_path.is_file():
                raise RuntimeError(f"reliable parser record lacks F2+ or mask: {frame_id}")
            f2 = np.asarray(Image.open(f2_path).convert("RGB"))
            mask = np.asarray(Image.open(mask_path).convert("L")) >= 128
            if f2.shape != (480, 640, 3) or mask.shape != (480, 640):
                raise RuntimeError(f"wrong teacher shape for {frame_id}")
            index640 = exact_palette_indices(f2, palette)
            adapt_mask, projected = project_face(mask, index640)
            face_target[adapt_mask.astype(bool)] = projected[adapt_mask.astype(bool)]
            teacher_status = "RELIABLE_F2PLUS_FACE_ONLY"
        target_boundary = boundary(face_target)
        sample_path = out_dir / f"{frame_id}.npz"
        np.savez_compressed(sample_path, student_input=low, adapt_mask=adapt_mask,
                            face_palette_target=face_target, face_boundary_target=target_boundary)
        records.append({**record, "sample": str(sample_path.relative_to(E)).replace("\\", "/"),
                        "sample_sha256": sha(sample_path), "teacher_status": teacher_status,
                        "adapt_cells": int(adapt_mask.sum()), "parser_confidence": status.get("confidence")})
    prepared = {"status": "READY_FOR_HEAD_ONLY_FP32", "count": len(records),
                "champion_checkpoint_sha256": sha(E / "champion_A2/checkpoints/fp32_checkpoint.pt"),
                "palette_sha256": sha(E / "champion_A2/data/palette.json"),
                "split_unit": "clip_id", "records": records}
    save_json(E / "data/adaptation_manifest.json", prepared)
    state_path = E / "state.json"
    state = read_json(state_path)
    state["adaptation_data_prepared"] = True
    state["status"] = "READY_FOR_HEAD_ONLY_FP32"
    save_json(state_path, state)
    print("ADAPTATION_DATA_PREPARED", len(records))


if __name__ == "__main__":
    main()
