"""Tests for tools/bug_bundle.py's handling of a RecordedStripInk action (`$type` StripInk).

A pen stroke on a strip carries only the strip id and the stroke bytes (base64 in the action log), so the history view
tags it INK, shows the payload size instead of the bytes, and finds it for a call sign through the strip id.
"""

from __future__ import annotations

import base64
import importlib.util
import sys
from pathlib import Path
from typing import Any

TOOL_PATH = Path(__file__).resolve().parents[1] / "bug_bundle.py"


def _load_module() -> Any:
    spec = importlib.util.spec_from_file_location("bug_bundle", TOOL_PATH)
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules["bug_bundle"] = module
    spec.loader.exec_module(module)
    return module


bug_bundle = _load_module()


def _ink(strip_id: str, stroke: bytes = b"\x01\x02\x03") -> dict[str, Any]:
    return {"$type": "StripInk", "ElapsedSeconds": 12.0, "StripId": strip_id, "Stroke": base64.b64encode(stroke).decode()}


def test_strip_ink_is_tagged_ink() -> None:
    assert bug_bundle._action_tag("StripInk", _ink("STRIP_AAL100")) == "INK"


def test_strip_ink_detail_shows_the_strip_and_payload_size_not_the_bytes() -> None:
    assert bug_bundle._format_action_detail(_ink("STRIP_AAL100_ab12", b"12345")) == "StripInk STRIP_AAL100_ab12 (5 stroke bytes)"


def test_strip_ink_with_an_unreadable_payload_says_so() -> None:
    action = {"$type": "StripInk", "StripId": "STRIP_AAL100", "Stroke": "not base64!"}
    assert bug_bundle._format_action_detail(action) == "StripInk STRIP_AAL100 (unreadable stroke payload)"


def test_strip_ink_is_found_for_the_call_sign_its_strip_id_carries() -> None:
    actions = [_ink("STRIP_AAL100_ab12"), _ink("ARRIVAL_AAL100"), _ink("STRIP_UAL200"), _ink("HSTRIP_abc")]

    mine = bug_bundle._filter_actions_for_callsign(actions, "AAL100", include_global=False)
    with_global = bug_bundle._filter_actions_for_callsign(actions, "AAL100", include_global=True)

    assert [a["StripId"] for a in mine] == ["STRIP_AAL100_ab12", "ARRIVAL_AAL100"]
    assert [a["StripId"] for a in with_global] == ["STRIP_AAL100_ab12", "ARRIVAL_AAL100", "HSTRIP_abc"]
