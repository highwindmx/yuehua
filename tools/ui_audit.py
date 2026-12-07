#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""阅画 UI 静态审计：WCAG 对比度 + 字号/圆角离散度。

只读工具，不修改任何源文件。色板直接从 Modern.axaml 的 Light/Dark
主题字典解析（逐行扫描，避免通用正则跨字典误匹配），因此改完源码后
重跑本脚本即可核验真实色值——Design.md 的所有数字都以此为口径。
编码：UTF-8 严格优先，失败回退 GBK。
"""
import re
import sys
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SRC = ROOT / "src" / "Yuehua"
MODERN = SRC / "Styles" / "Modern.axaml"
APP = SRC / "App.axaml"

BRUSH_RE = re.compile(r'<SolidColorBrush\s+x:Key="([^"]+)"\s+Color="#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})"')
THEME_RE = re.compile(r'<ResourceDictionary\s+x:Key="(Light|Dark)"')


def read_text(path: Path) -> str:
    data = path.read_bytes()
    for enc in ("utf-8-sig", "utf-8", "gbk"):
        try:
            return data.decode(enc)
        except UnicodeDecodeError:
            continue
    raise RuntimeError(f"无法解码: {path}")


def parse_palette(path: Path) -> dict[str, dict[str, str]]:
    """逐行扫描，返回 {theme: {token: '#RRGGBB'}}（去 alpha）。"""
    result: dict[str, dict[str, str]] = {}
    current = None
    for line in read_text(path).splitlines():
        tm = THEME_RE.search(line)
        if tm:
            current = tm.group(1)
            result.setdefault(current, {})
            continue
        if current is None:
            continue
        bm = BRUSH_RE.search(line)
        if bm:
            hx = bm.group(2)
            rgb = hx[2:] if len(hx) == 8 else hx  # 8 位去 alpha，6 位直接用
            result[current][bm.group(1)] = "#" + rgb.upper()
    return result


def parse_accent() -> str:
    """从 App.axaml 的 ColorPaletteResources 取强调色，取不到回退 Fluent 默认。"""
    m = re.search(r'Accent="#([0-9A-Fa-f]{6})"', read_text(APP))
    return "#" + m.group(1).upper() if m else "#0078D4"


def luminance(hexstr: str) -> float:
    h = hexstr.lstrip("#")
    if len(h) == 8:  # #AARRGGBB
        h = h[2:]
    r, g, b = (int(h[i:i + 2], 16) / 255 for i in (0, 2, 4))

    def lin(c: float) -> float:
        return c / 12.92 if c <= 0.03928 else ((c + 0.055) / 1.055) ** 2.4
    return 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b)


def contrast(fg: str, bg: str) -> float:
    l1, l2 = luminance(fg), luminance(bg)
    return (max(l1, l2) + .05) / (min(l1, l2) + .05)


def audit_contrast(palette: dict[str, dict[str, str]], accent: str) -> list[tuple[str, str, float, float]]:
    """返回 (主题, 组合描述, 对比度, 门槛) 的不达标列表。"""
    fails = []
    print("=" * 78)
    print(f"A. WCAG 对比度  |  强调色 Accent = {accent}")
    print("   普通文字 4.5:1 · 大字/图标 3:1 · 组件边界 3:1")
    print("=" * 78)
    for theme, c in palette.items():
        print(f"\n[{theme}]  Dim={c.get('YhDim')}  InputBorder={c.get('YhInputBorder')}")
        for fg in ("YhIcon", "YhDim", "YhOnAccent"):
            if fg not in c:
                continue
            label = {"YhIcon": "Icon", "YhDim": "Dim", "YhOnAccent": "OnAccent"}[fg]
            for bg in ("YhPanel", "YhSurface", "YhChrome", "YhCanvas"):
                if bg not in c:
                    continue
                bg_label = bg.replace("Yh", "")
                ratio = contrast(c[fg], c[bg])
                need = 4.5
                if fg == "YhOnAccent":  # 白字只叠强调色，叠四个背景是无意义的组合
                    print(f"  ---- {label:9s} on {bg_label:7s}: n/a（只叠强调色）")
                    continue
                flag = "OK  " if ratio >= need else ("LG-OK" if ratio >= 3 else "FAIL")
                print(f"  {flag} {label:9s} on {bg_label:7s}: {ratio:5.2f}:1")
                if ratio < need:
                    fails.append((theme, f"{label}/{bg_label}", ratio, need))

        ratio = contrast(c.get("YhOnAccent", "#FFFFFF"), accent)
        flag = "OK  " if ratio >= 4.5 else "FAIL"
        print(f"  {flag} OnAccent on Accent: {ratio:5.2f}:1")
        if ratio < 4.5:
            fails.append((theme, "OnAccent/Accent", ratio, 4.5))

        # 功能性输入边界：与装饰线分开审计，目标 ≥3:1（取 Panel/Surface 两个真实落点）
        ib = c.get("YhInputBorder")
        if ib:
            for bg in ("YhPanel", "YhSurface"):
                ratio = contrast(ib, c[bg])
                flag = "OK  " if ratio >= 3 else "FAIL"
                print(f"  {flag} InputBorder on {bg.replace('Yh',''):7s}: {ratio:5.2f}:1 (边界需 3.0)")
                if ratio < 3:
                    fails.append((theme, f"InputBorder/{bg.replace('Yh','')}", ratio, 3.0))
        else:
            print("  ---- YhInputBorder 未定义！输入边界与装饰线未分离")

        # 装饰线仅记录，不计入失败（非信息载体）
        for bg in ("YhPanel", "YhChrome"):
            ratio = contrast(c["YhBorder"], c[bg])
            print(f"  ---- Border(decor) on {bg.replace('Yh',''):7s}: {ratio:5.2f}:1 (装饰不计门槛)")
    return fails


def audit_scale() -> None:
    print("\n" + "=" * 78)
    print("B. 视觉标尺离散度（统计所有 XAML）")
    print("=" * 78)
    files = sorted(SRC.rglob("*.axaml"))
    sizes, radii, spacings = Counter(), Counter(), Counter()
    for f in files:
        t = read_text(f)
        for m in re.finditer(r'FontSize="([\d.]+)"', t):
            sizes[float(m.group(1))] += 1
        for m in re.finditer(r'CornerRadius="([\d.]+)"', t):
            radii[float(m.group(1))] += 1
        for m in re.finditer(r'Spacing="([\d.]+)"', t):
            spacings[float(m.group(1))] += 1
    for name, counter in (("FontSize", sizes), ("CornerRadius", radii), ("Spacing", spacings)):
        items = sorted(counter.items())
        total = sum(counter.values())
        print(f"\n  {name}: {len(items)} 种取值，共 {total} 处")
        print("    " + "  ".join(f"{k:g}×{v}" for k, v in items))


def main() -> int:
    palette = parse_palette(MODERN)
    missing = [t for t in ("Light", "Dark") if not palette.get(t)]
    if missing:
        print(f"错误：未能从 {MODERN} 解析主题字典: {missing}", file=sys.stderr)
        return 2
    accent = parse_accent()
    fails = audit_contrast(palette, accent)
    audit_scale()
    print("\n" + "=" * 78)
    print(f"对比度不达标（普通文字口径）：{len(fails)} 项")
    for theme, combo, ratio, need in fails:
        print(f"  - [{theme}] {combo}: {ratio:.2f} < {need}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
