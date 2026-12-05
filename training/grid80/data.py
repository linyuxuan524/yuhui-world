import json
import random
from pathlib import Path

import numpy as np
import torch
from PIL import Image, ImageOps
from torch.utils.data import Dataset

from io_utils import sha256


def tensor_image(image):
    return torch.from_numpy(np.asarray(image, dtype=np.float32).copy().transpose(2, 0, 1) / 255)


def open_rgb(path):
    with Image.open(path) as image:
        return ImageOps.exif_transpose(image).convert("RGB")


def read_manifest(root, verify=True):
    root = Path(root)
    manifest = json.loads((root / "dataset_manifest.json").read_text(encoding="utf-8"))
    ids = set()
    for row in manifest["pairs"]:
        if row["id"] in ids or row["split"] not in ("train", "validation"):
            raise ValueError("Invalid dataset split or duplicate ID")
        ids.add(row["id"])
        for field in ("content", "target"):
            path = (root / row[field]).resolve()
            if not path.is_relative_to(root.resolve()) or not path.is_file():
                raise FileNotFoundError(path)
            if verify and sha256(path) != row[field + "_sha256"]:
                raise ValueError(f"Checksum mismatch: {path.name}")
    for split in ("train", "validation"):
        if not any(p["split"] == split for p in manifest["pairs"]):
            raise ValueError(f"Empty {split} split")
    train_hashes = {r["content_sha256"] for r in manifest["pairs"] if r["split"] == "train"}
    val_hashes = {r["content_sha256"] for r in manifest["pairs"] if r["split"] == "validation"}
    if train_hashes & val_hashes:
        raise ValueError("Duplicate content across training and validation")
    for row in manifest.get("preview_only", []):
        if verify and sha256(root / row["path"]) != row["sha256"]:
            raise ValueError("Preview image checksum mismatch")
    for row in manifest.get("assets", []):
        if verify and sha256(root / row["path"]) != row["sha256"]:
            raise ValueError(f"Model asset checksum mismatch: {row['path']}")
    return manifest


class PairDataset(Dataset):
    def __init__(self, root, rows, augment=False):
        self.rows = list(rows)
        self.augment = augment
        self.images = [(open_rgb(Path(root) / r["content"]), open_rgb(Path(root) / r["target"])) for r in rows]

    def __len__(self):
        return len(self.rows)

    def __getitem__(self, index):
        content, target = self.images[index]
        if self.augment:
            # Shared fractional crop: never crop an input independently of its paired target.
            side = random.uniform(0.8, 1.0)
            left, top = random.uniform(0, 1 - side), random.uniform(0, 1 - side)
            def crop(image):
                w, h = image.size
                return image.crop((round(left * w), round(top * h), round((left + side) * w), round((top + side) * h)))
            content, target = crop(content), crop(target)
            if random.random() < 0.5:
                content, target = ImageOps.mirror(content), ImageOps.mirror(target)
        content = content.resize((160, 160), Image.Resampling.BILINEAR)
        target = target.resize((160, 160), Image.Resampling.NEAREST)
        return tensor_image(content), tensor_image(target)


def input_tensor(path):
    return tensor_image(open_rgb(path).resize((160, 160), Image.Resampling.BILINEAR)).unsqueeze(0)
