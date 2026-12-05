"""V5 sees high-resolution features before committing to a hard color grid."""
import torch
from torch import nn
from torch.nn import functional as F


class DSConv(nn.Module):
    def __init__(self, cin, cout, stride=1, activate=True):
        super().__init__()
        self.dw = nn.Conv2d(cin, cin, 3, stride=stride, padding=1, groups=cin, bias=True)
        self.pw = nn.Conv2d(cin, cout, 1, bias=True)
        self.act = nn.ReLU6(inplace=True) if activate else nn.Identity()

    def forward(self, x):
        return self.act(self.pw(self.dw(x)))


class ResidualBlock(nn.Module):
    def __init__(self, channels):
        super().__init__()
        self.body = nn.Sequential(DSConv(channels, channels), DSConv(channels, channels, activate=False))
        self.act = nn.ReLU6(inplace=True)

    def forward(self, x):
        return self.act(x + self.body(x))


class DetailGridNet(nn.Module):
    def __init__(self, grid_size=80):
        super().__init__()
        if grid_size not in (40, 80):
            raise ValueError("grid_size must be 40 or 80")
        self.grid_size = grid_size
        self.block_size = 160 // grid_size
        self.stem = nn.Sequential(nn.Conv2d(3, 16, 3, padding=1), nn.ReLU6(), ResidualBlock(16))
        self.enc80 = nn.Sequential(DSConv(16, 24, stride=2), ResidualBlock(24))
        self.enc40 = nn.Sequential(DSConv(24, 40, stride=2), ResidualBlock(40))
        self.enc20 = nn.Sequential(DSConv(40, 64, stride=2), ResidualBlock(64), ResidualBlock(64))
        self.up40 = DSConv(64, 40)
        self.up80 = DSConv(40, 24)
        self.refine = nn.Sequential(ResidualBlock(24), DSConv(24, 24, stride=2 if grid_size == 40 else 1))
        self.head = nn.Conv2d(24, 3, 3, padding=1)
        nn.init.zeros_(self.head.weight)
        nn.init.zeros_(self.head.bias)

    def forward_low(self, x):
        f80 = self.enc80(self.stem(x))
        f40 = self.enc40(f80)
        f20 = self.enc20(f40)
        d40 = f40 + self.up40(F.interpolate(f20, scale_factor=2, mode="nearest"))
        d80 = f80 + self.up80(F.interpolate(d40, scale_factor=2, mode="nearest"))
        residual = self.head(self.refine(d80))
        # The averaged RGB is a skip connection only; learned features saw the full image.
        base = F.avg_pool2d(x, self.block_size, self.block_size)
        return (base + residual).clamp(0, 1)

    def forward(self, x):
        return F.interpolate(self.forward_low(x), scale_factor=self.block_size, mode="nearest")


class FixedCellAverage(nn.Module):
    def __init__(self, block_size=4):
        super().__init__()
        self.conv = nn.Conv2d(3, 3, block_size, stride=block_size, groups=3, bias=False)
        nn.init.constant_(self.conv.weight, 1 / block_size ** 2)
        self.conv.weight.requires_grad_(False)

    def forward(self, x):
        return self.conv(x)


class V4Net(nn.Module):
    """Exact V4 Stage 2 architecture, for reference inference only."""
    def __init__(self):
        super().__init__()
        self.pixelizer = FixedCellAverage(4)
        self.stem = nn.Sequential(nn.Conv2d(3, 32, 3, padding=1), nn.ReLU6(inplace=True))
        self.local = nn.Sequential(ResidualBlock(32), ResidualBlock(32))
        self.input_head = nn.Conv2d(3, 3, 1, bias=True)
        self.local_head = nn.Conv2d(32, 3, 1, bias=False)
        self.down1, self.down2 = DSConv(32, 48, 2), DSConv(48, 64, 2)
        self.context = nn.Sequential(*[ResidualBlock(64) for _ in range(4)])
        self.up1 = nn.Sequential(nn.Upsample(scale_factor=2, mode="nearest"), DSConv(64, 48))
        self.up2 = nn.Sequential(nn.Upsample(scale_factor=2, mode="nearest"), DSConv(48, 32))
        self.detail_head = nn.Conv2d(32, 3, 3, padding=1, bias=False)

    def forward(self, x):
        grid = self.pixelizer(x)
        local = self.local(self.stem(grid))
        skip = self.down1(local)
        context = self.up1(self.context(self.down2(skip))) + skip
        context = self.up2(context) + local
        low = torch.sigmoid(self.input_head(grid) + self.local_head(local) + self.detail_head(context))
        return F.interpolate(low, scale_factor=4, mode="nearest")
