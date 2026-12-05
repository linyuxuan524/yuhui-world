"""Frozen board-equivalent RGBX640x480 -> RGB160x120 preprocessing."""
from __future__ import annotations

from pathlib import Path
import numpy as np


WIDTH = 640
HEIGHT = 480
CHANNELS = 4


def read_rgbx(path: Path) -> np.ndarray:
    raw = np.fromfile(path, dtype=np.uint8)
    expected = WIDTH * HEIGHT * CHANNELS
    if raw.size != expected:
        raise ValueError(f"{path}: expected {expected} bytes, got {raw.size}")
    return raw.reshape(HEIGHT, WIDTH, CHANNELS)


def rgbx_to_rgb(rgbx: np.ndarray) -> np.ndarray:
    if rgbx.shape != (HEIGHT, WIDTH, CHANNELS) or rgbx.dtype != np.uint8:
        raise ValueError(f"expected uint8 {(HEIGHT, WIDTH, CHANNELS)}, got {rgbx.dtype} {rgbx.shape}")
    return rgbx[:, :, :3].copy()


def board_input_rgb(rgb: np.ndarray) -> np.ndarray:
    """Round the mean of source offsets (1,1), (1,2), (2,1), (2,2)."""
    if rgb.shape != (HEIGHT, WIDTH, 3) or rgb.dtype != np.uint8:
        raise ValueError(f"expected uint8 {(HEIGHT, WIDTH, 3)}, got {rgb.dtype} {rgb.shape}")
    values = (
        rgb[1::4, 1::4].astype(np.uint16)
        + rgb[1::4, 2::4].astype(np.uint16)
        + rgb[2::4, 1::4].astype(np.uint16)
        + rgb[2::4, 2::4].astype(np.uint16)
    )
    return ((values + 2) // 4).astype(np.uint8)


def read_board_input(path: Path) -> tuple[np.ndarray, np.ndarray]:
    rgb = rgbx_to_rgb(read_rgbx(path))
    return rgb, board_input_rgb(rgb)
