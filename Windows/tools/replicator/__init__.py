"""Reference-frame cleanup and visual beat segmentation for the replicator pipeline."""

from __future__ import annotations

from .amv_dynamics import (
    analyze_audio_beats,
    analyze_reference_dynamics,
    audit_standalone_quality,
    audit_temporal_fidelity,
    compute_impact_shake,
    eval_piecewise_smooth,
    extract_duotone_silhouette_layers,
    extract_temporal_signals,
    render_motion_audit_chart,
    render_shutter_blur,
)
from .segmentation import (
    classify_beat,
    detect_persistent_ui_regions,
    purify_reference_frames,
    segment_video_beats,
)
from .studio_engine import (
    analyze_reference_skeleton,
    audit_video_pair,
    build_from_spec,
    render_optical_flare_rgba,
    render_shutter_bars_rgba,
    separate_asset_plate,
)

__version__ = "0.8.0"

__all__ = [
    "analyze_audio_beats",
    "analyze_reference_dynamics",
    "analyze_reference_skeleton",
    "audit_standalone_quality",
    "audit_temporal_fidelity",
    "audit_video_pair",
    "build_from_spec",
    "classify_beat",
    "compute_impact_shake",
    "detect_persistent_ui_regions",
    "eval_piecewise_smooth",
    "extract_duotone_silhouette_layers",
    "extract_temporal_signals",
    "purify_reference_frames",
    "render_motion_audit_chart",
    "render_optical_flare_rgba",
    "render_shutter_bars_rgba",
    "render_shutter_blur",
    "segment_video_beats",
    "separate_asset_plate",
    "__version__",
]
