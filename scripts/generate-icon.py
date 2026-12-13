from __future__ import annotations

import argparse
import io
import math
import struct
from collections.abc import Sequence
from dataclasses import dataclass
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw, ImageFilter

ICON_SIZES: tuple[int, ...] = (16, 24, 32, 48, 64, 128, 256)
SUPERSAMPLE_FACTOR = 4
GRADIENT_GRID_SIZE = 64
ICO_HEADER_SIZE = 6
ICO_ENTRY_SIZE = 16
ICO_TYPE_ICON = 1
ICO_BITS_PER_PIXEL = 32
PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"

Rgba = tuple[int, int, int, int]
Point = tuple[float, float]

NAVY_TOP: Rgba = (11, 17, 32, 255)
NAVY_BOTTOM: Rgba = (19, 28, 49, 255)
RIM_STEEL: Rgba = (30, 58, 95, 255)
RIM_CYAN: Rgba = (56, 189, 248, 255)
EMERALD: Rgba = (16, 185, 129, 255)
TEAL_MID: Rgba = (20, 184, 166, 255)
CYAN_ACCENT: Rgba = (56, 189, 248, 255)
CHECK_EMERALD: Rgba = (52, 211, 153, 255)
CHECK_HIGHLIGHT: Rgba = (248, 250, 252, 255)
SPARK_ICE: Rgba = (224, 242, 254, 255)
SHIELD_FILL_TOP: Rgba = (16, 185, 129, 54)
SHIELD_FILL_BOTTOM: Rgba = (14, 116, 144, 22)

SHIELD_CENTER_X = 0.468
SHIELD_HALF_WIDTH = 0.248
SHIELD_TOP_Y = 0.165
SHIELD_SHOULDER_Y = 0.252
SHIELD_WAIST_Y = 0.505
SHIELD_BOTTOM_Y = 0.848
SPARK_CENTER: Point = (0.788, 0.208)


@dataclass(frozen=True)
class RenderProfile:
    badge_inset: float
    rim_width: float
    shield_stroke: float
    check_stroke: float
    spark_radius: float
    spark_fullness: float
    glow_opacity: float


@dataclass(frozen=True)
class IconFrame:
    size: int
    png_bytes: bytes


def profile_for_size(size: int) -> RenderProfile:
    if size <= 16:
        return RenderProfile(0.028, 0.048, 0.088, 0.104, 0.145, 0.08, 0.20)
    if size <= 24:
        return RenderProfile(0.034, 0.038, 0.072, 0.088, 0.136, 0.05, 0.25)
    if size <= 32:
        return RenderProfile(0.036, 0.030, 0.062, 0.078, 0.128, 0.02, 0.30)
    return RenderProfile(0.040, 0.022, 0.052, 0.068, 0.122, -0.04, 0.35)


def lerp_rgba(start: Rgba, end: Rgba, factor: float) -> Rgba:
    clamped = max(0.0, min(1.0, factor))
    return (
        round(start[0] + (end[0] - start[0]) * clamped),
        round(start[1] + (end[1] - start[1]) * clamped),
        round(start[2] + (end[2] - start[2]) * clamped),
        round(start[3] + (end[3] - start[3]) * clamped),
    )


def sample_quadratic_bezier(control_points: tuple[Point, Point, Point], steps: int) -> list[Point]:
    p0, p1, p2 = control_points
    points: list[Point] = []
    for index in range(steps):
        t = index / steps
        inv = 1.0 - t
        x = (inv * inv * p0[0]) + (2.0 * inv * t * p1[0]) + (t * t * p2[0])
        y = (inv * inv * p0[1]) + (2.0 * inv * t * p1[1]) + (t * t * p2[1])
        points.append((x, y))
    return points


def sample_cubic_bezier(control_points: tuple[Point, Point, Point, Point], steps: int) -> list[Point]:
    p0, p1, p2, p3 = control_points
    points: list[Point] = []
    for index in range(steps):
        t = index / steps
        inv = 1.0 - t
        x = (
            (inv**3 * p0[0])
            + (3.0 * inv * inv * t * p1[0])
            + (3.0 * inv * t * t * p2[0])
            + (t**3 * p3[0])
        )
        y = (
            (inv**3 * p0[1])
            + (3.0 * inv * inv * t * p1[1])
            + (3.0 * inv * t * t * p2[1])
            + (t**3 * p3[1])
        )
        points.append((x, y))
    return points


def build_vertical_gradient(canvas: int, top: Rgba, bottom: Rgba) -> Image.Image:
    buffer = bytearray()
    last_index = GRADIENT_GRID_SIZE - 1
    for y in range(GRADIENT_GRID_SIZE):
        buffer.extend(lerp_rgba(top, bottom, y / last_index))
    strip = Image.frombytes("RGBA", (1, GRADIENT_GRID_SIZE), bytes(buffer))
    return strip.resize((canvas, canvas), Image.Resampling.BILINEAR)


def build_diagonal_gradient(canvas: int, stops: Sequence[tuple[float, Rgba]]) -> Image.Image:
    buffer = bytearray()
    last_index = GRADIENT_GRID_SIZE - 1
    for y in range(GRADIENT_GRID_SIZE):
        ny = y / last_index
        for x in range(GRADIENT_GRID_SIZE):
            nx = x / last_index
            factor = (nx + (1.0 - ny)) * 0.5
            buffer.extend(sample_color_stops(stops, factor))
    grid = Image.frombytes("RGBA", (GRADIENT_GRID_SIZE, GRADIENT_GRID_SIZE), bytes(buffer))
    return grid.resize((canvas, canvas), Image.Resampling.BILINEAR)


def sample_color_stops(stops: Sequence[tuple[float, Rgba]], factor: float) -> Rgba:
    if factor <= stops[0][0]:
        return stops[0][1]
    for (pos_a, color_a), (pos_b, color_b) in zip(stops, stops[1:]):
        if factor <= pos_b:
            local = (factor - pos_a) / (pos_b - pos_a)
            return lerp_rgba(color_a, color_b, local)
    return stops[-1][1]


def build_radial_glow(canvas: int, center: Point, radius: float, color: Rgba) -> Image.Image:
    buffer = bytearray()
    last_index = GRADIENT_GRID_SIZE - 1
    for y in range(GRADIENT_GRID_SIZE):
        ny = y / last_index
        for x in range(GRADIENT_GRID_SIZE):
            nx = x / last_index
            distance = math.hypot(nx - center[0], ny - center[1])
            falloff = max(0.0, 1.0 - (distance / radius)) ** 2.2
            buffer.extend((color[0], color[1], color[2], round(color[3] * falloff)))
    grid = Image.frombytes("RGBA", (GRADIENT_GRID_SIZE, GRADIENT_GRID_SIZE), bytes(buffer))
    return grid.resize((canvas, canvas), Image.Resampling.BICUBIC)


def scale_points(points: Sequence[Point], canvas: int) -> list[Point]:
    return [(x * canvas, y * canvas) for x, y in points]


def build_shield_contour(canvas: int) -> list[Point]:
    cx = SHIELD_CENTER_X
    hw = SHIELD_HALF_WIDTH
    top_peak: Point = (cx, SHIELD_TOP_Y)
    right_shoulder: Point = (cx + hw, SHIELD_SHOULDER_Y)
    left_shoulder: Point = (cx - hw, SHIELD_SHOULDER_Y)
    bottom_tip: Point = (cx, SHIELD_BOTTOM_Y)
    crest_mid_y = SHIELD_TOP_Y + (SHIELD_SHOULDER_Y - SHIELD_TOP_Y) * 0.44

    normalized = [
        *sample_quadratic_bezier((top_peak, (cx + hw * 0.56, crest_mid_y), right_shoulder), 20),
        *sample_cubic_bezier(
            (right_shoulder, (cx + hw, SHIELD_WAIST_Y + 0.055), (cx + hw * 0.66, SHIELD_BOTTOM_Y - 0.105), bottom_tip),
            32,
        ),
        *sample_cubic_bezier(
            (bottom_tip, (cx - hw * 0.66, SHIELD_BOTTOM_Y - 0.105), (cx - hw, SHIELD_WAIST_Y + 0.055), left_shoulder),
            32,
        ),
        *sample_quadratic_bezier((left_shoulder, (cx - hw * 0.56, crest_mid_y), top_peak), 20),
    ]
    return scale_points(normalized, canvas)


def build_spark_polygon(canvas: int, profile: RenderProfile) -> list[Point]:
    sx, sy = SPARK_CENTER
    radius = profile.spark_radius
    pull = radius * profile.spark_fullness
    top: Point = (sx, sy - radius)
    right: Point = (sx + radius, sy)
    bottom: Point = (sx, sy + radius)
    left: Point = (sx - radius, sy)

    normalized = [
        *sample_quadratic_bezier((top, (sx + pull, sy - pull), right), 16),
        *sample_quadratic_bezier((right, (sx + pull, sy + pull), bottom), 16),
        *sample_quadratic_bezier((bottom, (sx - pull, sy + pull), left), 16),
        *sample_quadratic_bezier((left, (sx - pull, sy - pull), top), 16),
    ]
    return scale_points(normalized, canvas)


def _render_stroke_mask(
    canvas: int,
    segments: Sequence[tuple[Point, Point]],
    joints: Sequence[Point],
    width_px: float,
) -> Image.Image:
    mask = Image.new("L", (canvas, canvas), 0)
    draw = ImageDraw.Draw(mask)
    radius = width_px * 0.5
    line_width = max(1, round(width_px))

    for start, end in segments:
        draw.line((start, end), fill=255, width=line_width)
    for x, y in joints:
        draw.ellipse((x - radius, y - radius, x + radius, y + radius), fill=255)
    return mask


def draw_closed_stroke_mask(canvas: int, points: Sequence[Point], width_px: float) -> Image.Image:
    segments = [(points[i], points[(i + 1) % len(points)]) for i in range(len(points))]
    return _render_stroke_mask(canvas, segments, points, width_px)


def draw_open_stroke_mask(canvas: int, points: Sequence[Point], width_px: float) -> Image.Image:
    segments = list(zip(points, points[1:]))
    return _render_stroke_mask(canvas, segments, points, width_px)


def build_rounded_rect_mask(canvas: int, inset: float, corner_radius: float) -> Image.Image:
    mask = Image.new("L", (canvas, canvas), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        (inset, inset, canvas - inset, canvas - inset),
        radius=corner_radius,
        fill=255,
    )
    return mask


def apply_mask_to_rgba(source: Image.Image, mask: Image.Image) -> Image.Image:
    output = source.copy()
    combined_alpha = ImageChops.multiply(output.getchannel("A"), mask)
    output.putalpha(combined_alpha)
    return output


def scale_alpha(image: Image.Image, opacity: float) -> Image.Image:
    output = image.copy()
    scaled_alpha = output.getchannel("A").point(lambda a: round(a * opacity))
    output.putalpha(scaled_alpha)
    return output


def render_badge_base(canvas: int, profile: RenderProfile) -> tuple[Image.Image, Image.Image]:
    inset = profile.badge_inset * canvas
    corner_radius = (canvas - 2.0 * inset) * 0.225
    badge_mask = build_rounded_rect_mask(canvas, inset, corner_radius)

    background = build_vertical_gradient(canvas, NAVY_TOP, NAVY_BOTTOM)
    emerald_aura = build_radial_glow(canvas, (SHIELD_CENTER_X, 0.50), 0.48, (16, 185, 129, 36))
    cyan_aura = build_radial_glow(canvas, SPARK_CENTER, 0.36, (56, 189, 248, 44))
    background = Image.alpha_composite(background, emerald_aura)
    background = Image.alpha_composite(background, cyan_aura)
    return apply_mask_to_rgba(background, badge_mask), badge_mask


def render_badge_rim(canvas: int, badge_mask: Image.Image, profile: RenderProfile) -> Image.Image:
    outer_inset = profile.badge_inset * canvas
    rim_px = profile.rim_width * canvas
    outer_radius = (canvas - 2.0 * outer_inset) * 0.225
    inner_mask = build_rounded_rect_mask(canvas, outer_inset + rim_px, max(1.0, outer_radius - rim_px))

    rim_mask = ImageChops.subtract(badge_mask, inner_mask)
    rim_gradient = build_diagonal_gradient(
        canvas,
        ((0.0, RIM_STEEL), (0.58, RIM_STEEL), (0.86, (44, 132, 188, 255)), (1.0, RIM_CYAN)),
    )
    return apply_mask_to_rgba(rim_gradient, rim_mask)


def render_shield_layer(canvas: int, profile: RenderProfile) -> Image.Image:
    contour = build_shield_contour(canvas)

    fill_mask = Image.new("L", (canvas, canvas), 0)
    ImageDraw.Draw(fill_mask).polygon(contour, fill=255)
    fill_gradient = build_vertical_gradient(canvas, SHIELD_FILL_TOP, SHIELD_FILL_BOTTOM)
    layer = apply_mask_to_rgba(fill_gradient, fill_mask)

    stroke_mask = draw_closed_stroke_mask(canvas, contour, profile.shield_stroke * canvas)
    stroke_gradient = build_diagonal_gradient(
        canvas,
        ((0.0, EMERALD), (0.52, TEAL_MID), (1.0, CYAN_ACCENT)),
    )
    stroke = apply_mask_to_rgba(stroke_gradient, stroke_mask)

    glow_radius = max(1.0, canvas * 0.022)
    glow = scale_alpha(stroke.filter(ImageFilter.GaussianBlur(radius=glow_radius)), profile.glow_opacity)
    layer = Image.alpha_composite(layer, glow)
    return Image.alpha_composite(layer, stroke)


def render_checkmark_layer(canvas: int, profile: RenderProfile) -> Image.Image:
    cx = SHIELD_CENTER_X
    points = scale_points(
        ((cx - 0.128, 0.495), (cx - 0.032, 0.596), (cx + 0.118, 0.398)),
        canvas,
    )
    mask = draw_open_stroke_mask(canvas, points, profile.check_stroke * canvas)
    gradient = build_diagonal_gradient(
        canvas,
        ((0.12, CHECK_EMERALD), (0.55, (110, 231, 183, 255)), (0.90, CHECK_HIGHLIGHT)),
    )
    return apply_mask_to_rgba(gradient, mask)


def render_spark_layer(canvas: int, profile: RenderProfile) -> Image.Image:
    polygon = build_spark_polygon(canvas, profile)
    spark_mask = Image.new("L", (canvas, canvas), 0)
    ImageDraw.Draw(spark_mask).polygon(polygon, fill=255)

    halo = build_radial_glow(canvas, SPARK_CENTER, profile.spark_radius * 1.9, (56, 189, 248, 115))
    spark_fill = build_radial_glow(canvas, SPARK_CENTER, profile.spark_radius * 1.35, SPARK_ICE)
    spark_base = Image.new("RGBA", (canvas, canvas), CYAN_ACCENT)
    spark_colored = Image.alpha_composite(spark_base, spark_fill)
    spark_star = apply_mask_to_rgba(spark_colored, spark_mask)
    return Image.alpha_composite(halo, spark_star)


def render_icon_image(size: int) -> Image.Image:
    profile = profile_for_size(size)
    canvas = size * SUPERSAMPLE_FACTOR

    composite, badge_mask = render_badge_base(canvas, profile)
    composite = Image.alpha_composite(composite, render_shield_layer(canvas, profile))
    composite = Image.alpha_composite(composite, render_checkmark_layer(canvas, profile))
    composite = Image.alpha_composite(composite, render_spark_layer(canvas, profile))
    composite = Image.alpha_composite(composite, render_badge_rim(canvas, badge_mask, profile))
    composite = apply_mask_to_rgba(composite, badge_mask)

    downscaled = composite.resize((size, size), Image.Resampling.LANCZOS)
    # Lanczos ringing lobes can leave 1-2/255 alpha outside rounded corners; gate against non-ringing box coverage.
    coverage_gate = badge_mask.resize((size, size), Image.Resampling.BOX).point(lambda v: 255 if v > 0 else 0)
    return apply_mask_to_rgba(downscaled, coverage_gate)


def encode_rgba_png(image: Image.Image) -> bytes:
    rgba_image = image if image.mode == "RGBA" else image.convert("RGBA")
    buffer = io.BytesIO()
    # Avoid optimize=True so Pillow always emits 32-bit RGBA (color type 6) even for 16x16 frames.
    rgba_image.save(buffer, format="PNG", compress_level=9)
    png_bytes = buffer.getvalue()
    if not png_bytes.startswith(PNG_SIGNATURE):
        raise ValueError("Encoded frame is missing the PNG signature.")
    return png_bytes


def encode_ico_entry(frame: IconFrame, offset: int) -> bytes:
    if not 1 <= frame.size <= 256:
        raise ValueError(f"Unsupported ICO frame dimension: {frame.size}")
    # Windows ICO header encodes 256px dimensions as byte value 0.
    dim_byte = 0 if frame.size == 256 else frame.size
    return struct.pack(
        "<BBBBHHII",
        dim_byte,
        dim_byte,
        0,
        0,
        1,
        ICO_BITS_PER_PIXEL,
        len(frame.png_bytes),
        offset,
    )


def pack_ico_binary(frames: Sequence[IconFrame]) -> bytes:
    if not frames:
        raise ValueError("At least one icon frame is required.")

    header = struct.pack("<HHH", 0, ICO_TYPE_ICON, len(frames))
    directory = bytearray()
    payload = bytearray()
    offset = ICO_HEADER_SIZE + (ICO_ENTRY_SIZE * len(frames))

    for frame in frames:
        directory.extend(encode_ico_entry(frame, offset))
        payload.extend(frame.png_bytes)
        offset += len(frame.png_bytes)

    return header + bytes(directory) + bytes(payload)


def default_output_path() -> Path:
    repo_root = Path(__file__).resolve().parent.parent
    return repo_root / "src" / "Cclean.Portable" / "Assets" / "cclean.ico"


def build_icon_frames(sizes: Sequence[int] = ICON_SIZES) -> list[IconFrame]:
    return [IconFrame(size, encode_rgba_png(render_icon_image(size))) for size in sizes]


def write_ico_file(output_path: Path, frames: Sequence[IconFrame]) -> None:
    ico_bytes = pack_ico_binary(frames)
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_bytes(ico_bytes)


def parse_args(argv: Sequence[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Generate the multi-DPI C-Clean Portable Windows .ico asset.")
    parser.add_argument(
        "--out",
        type=Path,
        default=default_output_path(),
        help="Destination path for the generated .ico file.",
    )
    return parser.parse_args(argv)


def main(argv: Sequence[str] | None = None) -> int:
    args = parse_args(argv)
    output_path: Path = args.out.resolve()
    frames = build_icon_frames()
    write_ico_file(output_path, frames)
    total_bytes = output_path.stat().st_size

    print(f"Generated {output_path} ({total_bytes:,} bytes, {len(frames)} PNG frames):")
    for frame in frames:
        print(f"  {frame.size:>3}x{frame.size:<3}  {len(frame.png_bytes):>6,} bytes")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
