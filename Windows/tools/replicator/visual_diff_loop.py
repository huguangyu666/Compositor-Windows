"""Closed-loop visual refinement guarded by a strict score ratchet."""

from copy import deepcopy

import numpy as np

from Windows.tools.replicator.diff_diagnostics import diagnose_beat_frames, save_diff_heatmap
from Windows.tools.replicator.diff_refiners import (
    refine_puppet_round,
    refine_rigid_round,
    refine_webscene_round,
)

__all__ = ["refine_beat_closed_loop", "diagnose_beat_frames", "save_diff_heatmap"]

_EPS = 1e-4


def _route(fit: dict) -> str:
    route = str(fit.get("route") or "").lower()
    if route in {"rigid", "puppet", "deformable", "webscene", "graphic"}:
        return {"deformable": "puppet", "graphic": "webscene"}.get(route, route)
    if "sceneSpec" in fit:
        return "webscene"
    if "meshPayload" in fit or "pinTracks" in fit:
        return "puppet"
    return "rigid"


def _refine_round(cand_fit: dict, resolved_assets: dict, targets: list[np.ndarray],
                  ui_mask: np.ndarray | None, fps: float, target_score: float) -> None:
    route = _route(cand_fit)
    if route == "rigid":
        refine_rigid_round(cand_fit, resolved_assets, targets, ui_mask, target_score)
    elif route == "puppet":
        refine_puppet_round(cand_fit, resolved_assets, targets, ui_mask, target_score)
    else:
        refine_webscene_round(cand_fit, targets, ui_mask, fps, target_score)


def refine_beat_closed_loop(beat: dict, resolved_assets: dict, fit_result: dict,
                            ui_mask: np.ndarray | None = None, fps: float = 24.0,
                            max_rounds: int = 3, target_score: float = 0.90) -> dict:
    """Refine a beat while accepting only strictly improving candidates."""
    targets = beat.get("frames") or [beat.get("midFrame")]
    if not targets or targets[0] is None:
        raise ValueError("beat has no target frames")

    best_fit = fit_result
    best_diag = diagnose_beat_frames(best_fit["renderedFrames"], targets, ui_mask)
    initial_score = best_score = float(best_diag["meanScore"])
    history = [{"round": 0, "score": initial_score, "accepted": True}]
    accepted = rejected = rounds_run = 0

    for round_index in range(1, max_rounds + 1):
        if best_score >= target_score:
            break
        cand_fit = deepcopy(best_fit)
        _refine_round(cand_fit, resolved_assets, targets, ui_mask, fps, target_score)
        cand_diag = diagnose_beat_frames(cand_fit["renderedFrames"], targets, ui_mask)
        cand_score = float(cand_diag["meanScore"])
        rounds_run = round_index
        if cand_score > best_score + _EPS:
            best_fit, best_diag, best_score = cand_fit, cand_diag, cand_score
            accepted += 1
            history.append({"round": round_index, "score": cand_score, "accepted": True})
        else:
            rejected += 1
            history.append({"round": round_index, "score": cand_score, "accepted": False})
            break

    return {
        "fitResult": best_fit,
        "initialScore": initial_score,
        "finalScore": best_score,
        "improved": best_score > initial_score + _EPS,
        "rounds": rounds_run,
        "ratchetAccepted": accepted,
        "ratchetRejected": rejected,
        "history": history,
        "diagnosis": best_diag,
    }
