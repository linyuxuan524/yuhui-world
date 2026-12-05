"""Exact PaletteBoundaryStudent v2 A2 architecture used by champion_A2."""
from __future__ import annotations

import torch
from torch import nn
import torch.nn.functional as F


def fake_weight(weight: torch.Tensor) -> torch.Tensor:
    scale = weight.detach().abs().amax((1, 2, 3), keepdim=True).clamp_min(1e-8) / 127.0
    exact = torch.round(weight / scale).clamp(-127, 127) * scale
    return weight + (exact - weight).detach()


def fake_activation(value: torch.Tensor, quantized: bool, *, signed: bool, bound: float) -> torch.Tensor:
    value = value.clamp(-bound if signed else 0.0, bound)
    if not quantized:
        return value
    qmax = 32767.0 if signed else 65535.0
    scale = bound / qmax
    exact = torch.round(value / scale).clamp(-qmax if signed else 0.0, qmax) * scale
    return value + (exact - value).detach()


class QConv(nn.Module):
    def __init__(self, ci: int, co: int, kernel: int, stride: int = 1, groups: int = 1):
        super().__init__()
        self.weight = nn.Parameter(torch.empty(co, ci // groups, kernel, kernel))
        self.bias = nn.Parameter(torch.zeros(co))
        self.kernel, self.stride, self.groups = kernel, stride, groups
        nn.init.kaiming_normal_(self.weight, nonlinearity="relu")

    def forward(self, value: torch.Tensor, quantized: bool) -> torch.Tensor:
        weight = fake_weight(self.weight) if quantized else self.weight
        pad = self.kernel // 2
        if pad:
            value = F.pad(value, (pad, pad, pad, pad), mode="reflect")
        return F.conv2d(value, weight, self.bias, stride=self.stride, groups=self.groups)


class SepBlock(nn.Module):
    def __init__(self, channels: int):
        super().__init__()
        self.dw = QConv(channels, channels, 3, groups=channels)
        self.pw = QConv(channels, channels, 1)

    def forward(self, value: torch.Tensor, quantized: bool) -> torch.Tensor:
        residual = value
        value = fake_activation(self.dw(value, quantized), quantized, signed=False, bound=8.0)
        value = fake_activation(self.pw(value, quantized), quantized, signed=True, bound=8.0)
        return fake_activation(residual + value, quantized, signed=False, bound=8.0)


class PaletteBoundaryStudent(nn.Module):
    def __init__(self, classes: int = 64):
        super().__init__()
        self.variant = "A2"
        self.stem = QConv(3, 24, 3)
        self.full1 = SepBlock(24)
        self.full2 = SepBlock(24)
        self.down = QConv(24, 32, 3, stride=2)
        self.context1 = SepBlock(32)
        self.context2 = SepBlock(32)
        self.context_up = QConv(32, 24, 1)
        self.full3 = SepBlock(24)
        self.palette_head = QConv(24, classes, 1)
        self.boundary_stem = QConv(3, 12, 3)
        self.boundary1 = SepBlock(12)
        self.boundary2 = SepBlock(12)
        self.boundary_fuse = QConv(36, 16, 1)
        self.boundary_head = QConv(16, 1, 1)

    def forward(self, value: torch.Tensor, quantized: bool = False):
        value = fake_activation(value, quantized, signed=False, bound=1.0)
        spatial = fake_activation(self.stem(value, quantized), quantized, signed=False, bound=8.0)
        spatial = self.full2(self.full1(spatial, quantized), quantized)
        context = fake_activation(self.down(spatial, quantized), quantized, signed=False, bound=8.0)
        context = self.context2(self.context1(context, quantized), quantized)
        context = F.interpolate(context, size=spatial.shape[-2:], mode="nearest")
        context = fake_activation(self.context_up(context, quantized), quantized, signed=False, bound=8.0)
        features = self.full3(fake_activation(spatial + context, quantized, signed=False, bound=8.0), quantized)
        logits = fake_activation(self.palette_head(features, quantized), quantized, signed=True, bound=16.0)
        boundary = fake_activation(self.boundary_stem(value, quantized), quantized, signed=False, bound=8.0)
        boundary = self.boundary2(self.boundary1(boundary, quantized), quantized)
        boundary = torch.cat((boundary, features.detach()), dim=1)
        boundary = fake_activation(self.boundary_fuse(boundary, quantized), quantized, signed=False, bound=8.0)
        boundary_logits = fake_activation(self.boundary_head(boundary, quantized), quantized, signed=True, bound=16.0)
        return logits, boundary_logits


def load_state(path, device="cpu") -> tuple[PaletteBoundaryStudent, dict]:
    checkpoint = torch.load(path, map_location=device, weights_only=False)
    model = PaletteBoundaryStudent().to(device)
    model.load_state_dict(checkpoint["model"])
    return model, checkpoint
