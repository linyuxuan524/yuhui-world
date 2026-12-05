import torch
from torch import nn
from torch.nn import functional as F
from torchvision.models import mobilenet_v3_small


def luma(x):
    return .299 * x[:, :1] + .587 * x[:, 1:2] + .114 * x[:, 2:3]


def saturation(x):
    hi, lo = x.amax(1, keepdim=True), x.amin(1, keepdim=True)
    return (hi - lo) / hi.clamp_min(.05)


def color_channels(x):
    y = luma(x)
    return torch.cat([y, .564 * (x[:, 2:3] - y) + .5, .713 * (x[:, :1] - y) + .5], 1)


def color_loss(a, b):
    a, b = color_channels(a), color_channels(b)
    stats = F.l1_loss(a.mean((2, 3)), b.mean((2, 3))) + F.l1_loss(a.std((2, 3)), b.std((2, 3)))
    # Soft marginal histograms constrain the palette without requiring exact pixel alignment.
    centers = torch.linspace(0, 1, 12, device=a.device).view(1, 1, 12, 1, 1)
    def histogram(x):
        x = F.avg_pool2d(x, 2).unsqueeze(2)
        mass = (1 - (x - centers).abs() * 11).clamp_min(0)
        h = mass.mean((-1, -2))
        return h / h.sum(2, keepdim=True).clamp_min(1e-6)
    return stats + F.l1_loss(histogram(a), histogram(b))


def edge_map(x):
    y = F.avg_pool2d(luma(x), 2)
    y = F.pad(y, (1, 1, 1, 1), mode="replicate")
    gx = (y[:, :, 1:-1, 2:] - y[:, :, 1:-1, :-2]) * .5
    gy = (y[:, :, 2:, 1:-1] - y[:, :, :-2, 1:-1]) * .5
    return torch.sqrt(gx.square() + gy.square() + 1e-8)


def edge_loss(a, b):
    ea, eb = edge_map(a), edge_map(b)
    # Two-pixel tolerance at native output scale for modest contour displacement.
    return (F.relu(ea - F.max_pool2d(eb, 3, 1, 1)).mean()
            + F.relu(eb - F.max_pool2d(ea, 3, 1, 1)).mean())


def flat_loss(a, b):
    ax, bx = a[:, :, :, 1:] - a[:, :, :, :-1], b[:, :, :, 1:] - b[:, :, :, :-1]
    ay, by = a[:, :, 1:] - a[:, :, :-1], b[:, :, 1:] - b[:, :, :-1]
    return (ax.abs() * (bx.abs().mean(1, keepdim=True) < .02)).mean() + (ay.abs() * (by.abs().mean(1, keepdim=True) < .02)).mean()


class Objectives(nn.Module):
    weights = dict(coarse=4., pixel=.8, palette=1., saturation=.5, edge=1.5, perceptual=.15, flat=.1)

    def __init__(self, feature_weights):
        super().__init__()
        feature = mobilenet_v3_small(weights=None)
        feature.load_state_dict(torch.load(feature_weights, map_location="cpu", weights_only=True), strict=True)
        self.features = feature.features[:10].eval().requires_grad_(False)
        self.register_buffer("mean", torch.tensor([.485, .456, .406]).view(1, 3, 1, 1))
        self.register_buffer("std", torch.tensor([.229, .224, .225]).view(1, 3, 1, 1))

    def perceptual(self, a, b):
        fa, fb = (a - self.mean) / self.std, (b - self.mean) / self.std
        found = []
        for index, layer in enumerate(self.features):
            fa = layer(fa)
            with torch.no_grad():
                fb = layer(fb)
            if index in (3, 6, 9):
                found.append(F.l1_loss(F.avg_pool2d(fa, 2), F.avg_pool2d(fb, 2)))
        return sum(found) / len(found)

    def forward(self, output, target):
        bright = target.amax(1, keepdim=True).detach()
        terms = {
            "coarse": sum(F.l1_loss(F.avg_pool2d(output, k), F.avg_pool2d(target, k)) for k in (4, 8)) / 2,
            "pixel": F.l1_loss(output, target),
            "palette": color_loss(output, target),
            "saturation": ((saturation(output) - saturation(target)).abs() * bright).mean(),
            "edge": edge_loss(output, target),
            "perceptual": self.perceptual(output, target),
            "flat": flat_loss(output, target),
        }
        total = sum(self.weights[k] * value for k, value in terms.items())
        return total, terms
