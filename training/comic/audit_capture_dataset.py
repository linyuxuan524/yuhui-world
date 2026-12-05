"""Build and validate a clip-isolated RGBX dataset manifest; never fabricates frames."""
from __future__ import annotations

import hashlib
import json
from pathlib import Path
import sys

import numpy as np

E = Path(__file__).resolve().parent
sys.path.insert(0, str(E))
from preprocess import read_rgbx  # noqa: E402


def sha(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def read_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8"))


def save_json(path: Path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def main() -> None:
    cfg = read_json(E / "config.json")
    root = E / "data/captured"
    errors, warnings, records, clips = [], [], [], []
    clip_splits = {}
    for clip_path in sorted(root.glob("*/*/clip.json")) if root.exists() else []:
        clip = read_json(clip_path)
        clip_id, split = clip.get("clip_id"), clip.get("split")
        if split not in ("train", "validation", "test"):
            errors.append(f"invalid split in {clip_path}")
            continue
        if clip_id in clip_splits and clip_splits[clip_id] != split:
            errors.append(f"clip leakage: {clip_id} in {clip_splits[clip_id]} and {split}")
        clip_splits[clip_id] = split
        if clip.get("status") != "COMPLETE":
            errors.append(f"incomplete clip: {clip_id}")
        if clip.get("phone_or_display_recording"):
            errors.append(f"display/phone recording forbidden: {clip_id}")
        metadata = clip.get("metadata", {})
        clip_record = {"clip_id": clip_id, "split": split, "metadata": metadata,
                       "frame_count": len(clip.get("frames", [])),
                       "clip_manifest": str(clip_path.relative_to(E)).replace("\\", "/")}
        clips.append(clip_record)
        for frame in clip.get("frames", []):
            path = E / frame["rgbx"]
            if not path.is_file():
                errors.append(f"missing frame: {path}")
                continue
            if path.stat().st_size != 640 * 480 * 4:
                errors.append(f"wrong RGBX size: {path}")
                continue
            actual = sha(path)
            if actual != frame.get("sha256"):
                errors.append(f"hash drift: {path}")
            rgbx = read_rgbx(path)
            if not (rgbx[:, :, 3] == 0).all():
                warnings.append(f"X channel non-zero: {path}")
            records.append({
                "frame_id": frame["frame_id"], "clip_id": clip_id, "split": split,
                "rgbx": frame["rgbx"], "sha256": actual, "source_kind": "raw_RGBX_640x480",
                "has_face": bool(metadata.get("has_face")), "face_metadata": metadata if metadata.get("has_face") else None,
            })
    ids = [row["frame_id"] for row in records]
    if len(ids) != len(set(ids)):
        errors.append("duplicate frame_id detected")
    cap = cfg["capture"]
    total = len(records)
    face = sum(row["has_face"] for row in records)
    split_clips = {s: len({row["clip_id"] for row in records if row["split"] == s}) for s in ("train", "validation", "test")}
    coverage = {
        key: sorted({row["face_metadata"][key] for row in records if row["has_face"]})
        for key in ("angle", "exposure", "distance", "occlusion")
    }
    subjects = sorted({row["face_metadata"]["subject_id"] for row in records if row["has_face"]})
    train_validation_subjects = {row["face_metadata"]["subject_id"] for row in records
                                 if row["has_face"] and row["split"] in ("train", "validation")}
    test_subjects = {row["face_metadata"]["subject_id"] for row in records
                     if row["has_face"] and row["split"] == "test"}
    count_ready = cap["total_frames_min"] <= total <= cap["total_frames_max"]
    face_ready = cap["face_frames_min"] <= face <= cap["face_frames_max"]
    clip_ready = all(split_clips[s] >= cap["minimum_clips"][s] for s in split_clips)
    coverage_ready = (
        set(cap["required_face_angles"]) <= set(coverage["angle"])
        and set(cap["required_exposures"]) <= set(coverage["exposure"])
        and set(cap["required_distances"]) <= set(coverage["distance"])
        and set(cap["required_occlusions"]) <= set(coverage["occlusion"])
    )
    subjects_ready = len(subjects) >= cap["minimum_face_subject_ids"]
    test_subjects_disjoint = not (train_validation_subjects & test_subjects)
    ready = (not errors and count_ready and face_ready and clip_ready and coverage_ready and subjects_ready
             and (test_subjects_disjoint or not cap["test_face_subjects_disjoint"]))
    manifest = {
        "status": "READY_FOR_OFFLINE_F2PLUS_LABELING" if ready else "WAITING_FOR_CAPTURE_DATA",
        "ready": ready, "raw_RGBX_only": True, "phone_or_display_recordings_used": False,
        "split_unit": "clip_id", "clip_leakage": False if not any("clip leakage" in x for x in errors) else True,
        "total_frames": total, "face_frames": face, "clip_counts": split_clips,
        "face_coverage": {**coverage, "subject_ids": subjects},
        "test_face_subjects_disjoint": test_subjects_disjoint, "temporally_adjacent_video_available": False,
        "temporal_note": "JTAG RGBX snapshots are clip-grouped but not adjacent 30-fps video.",
        "clips": clips, "records": records,
    }
    save_json(E / "data/dataset_manifest.json", manifest)
    audit = {"ready": ready, "errors": errors, "warnings": warnings,
             "gates": {"total_200_300": count_ready, "faces_50_100": face_ready,
                       "minimum_split_clips": clip_ready, "face_condition_coverage": coverage_ready,
                       "minimum_different_people": subjects_ready,
                       "test_people_disjoint": test_subjects_disjoint},
             "observed": {"total": total, "faces": face, "clip_counts": split_clips,
                          "coverage": {**coverage, "subject_ids": subjects}}}
    save_json(E / "reports/capture_audit.json", audit)
    state_path = E / "state.json"
    state = read_json(state_path)
    state["captured_real_RGBX_frames"] = total
    state["captured_face_frames"] = face
    state["capture_dataset_gate_passed"] = ready
    state["status"] = "READY_FOR_OFFLINE_F2PLUS_LABELING" if ready else "WAITING_FOR_RGBX_CAPTURE_DATA"
    save_json(state_path, state)
    print(json.dumps(audit, ensure_ascii=False, indent=2))
    if errors:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
