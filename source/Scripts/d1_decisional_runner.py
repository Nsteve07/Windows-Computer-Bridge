import argparse
import json
import os
import queue
import shutil
import subprocess
import sys
import threading
import time
from datetime import datetime, timezone
from pathlib import Path


class RunnerAbort(Exception):
    pass


class BridgeClient:
    def __init__(self, exe_path):
        self.process = subprocess.Popen(
            [exe_path],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            bufsize=1,
        )
        self.message_id = 0
        self.responses = {}
        self.stderr_lines = []
        self.lock = threading.Lock()
        self.reader = threading.Thread(target=self._read_stdout, daemon=True)
        self.err_reader = threading.Thread(target=self._read_stderr, daemon=True)
        self.reader.start()
        self.err_reader.start()

    def _read_stdout(self):
        while True:
            line = self.process.stdout.readline()
            if not line:
                break
            try:
                response = json.loads(line)
            except json.JSONDecodeError:
                continue
            response_id = response.get("id")
            if response_id is not None:
                with self.lock:
                    self.responses[response_id] = response

    def _read_stderr(self):
        while True:
            line = self.process.stderr.readline()
            if not line:
                break
            self.stderr_lines.append(line.rstrip())
            self.stderr_lines = self.stderr_lines[-20:]

    def invoke(self, tool_name, args, timeout=15.0):
        self.message_id += 1
        message_id = self.message_id
        request = {
            "jsonrpc": "2.0",
            "id": message_id,
            "method": "tools/call",
            "params": {"name": tool_name, "arguments": args},
        }
        if self.process.stdin is None:
            raise RunnerAbort("Bridge stdin is unavailable.")
        self.process.stdin.write(json.dumps(request) + "\r\n")
        self.process.stdin.flush()

        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            with self.lock:
                response = self.responses.pop(message_id, None)
            if response is not None:
                return self._decode_tool_response(tool_name, response)
            if self.process.poll() is not None:
                stderr = "\n".join(self.stderr_lines)
                raise RunnerAbort(f"Bridge exited before responding to {tool_name}. stderr={stderr}")
            time.sleep(0.02)
        stderr = "\n".join(self.stderr_lines)
        raise RunnerAbort(f"Timed out waiting for {tool_name}. stderr={stderr}")

    def _decode_tool_response(self, tool_name, response):
        if "error" in response:
            raise RunnerAbort(f"{tool_name} returned JSON-RPC error: {response['error']}")
        result = response.get("result", {})
        content = result.get("content", [])
        if content and content[0].get("type") == "text":
            text = content[0].get("text", "")
            try:
                return json.loads(text)
            except json.JSONDecodeError:
                return {"raw_text": text}
        return response

    def close(self):
        if self.process.poll() is None:
            self.process.terminate()
            try:
                self.process.wait(timeout=3)
            except subprocess.TimeoutExpired:
                self.process.kill()


def utc_now():
    return datetime.now(timezone.utc).isoformat()


def load_profile(path):
    profile_path = Path(path)
    with profile_path.open("r", encoding="utf-8") as f:
        profile = json.load(f)
    profile["_profile_path"] = str(profile_path.resolve())
    return profile


def ensure_dir(path):
    target = Path(path)
    target.mkdir(parents=True, exist_ok=True)
    return target


def normalize_process(value):
    value = (value or "").strip()
    return value[:-4] if value.lower().endswith(".exe") else value


def window_matches(active_window, target):
    title = active_window.get("title", "") or ""
    process = normalize_process(active_window.get("process", "") or "")
    expected_process = normalize_process(target.get("process", "") or "")
    title_contains = target.get("title_contains", "") or ""
    process_ok = not expected_process or process.lower() == expected_process.lower()
    title_ok = not title_contains or title_contains.lower() in title.lower()
    return process_ok and title_ok


def is_within_bounds(inner, outer):
    if not valid_bbox(inner) or not valid_bbox(outer):
        return False
    ix, iy, iw, ih = [float(x) for x in inner]
    ox, oy, ow, oh = [float(x) for x in outer]
    return ix >= ox and iy >= oy and (ix + iw) <= (ox + ow) and (iy + ih) <= (oy + oh)


def valid_bbox(bbox):
    if not isinstance(bbox, list) or len(bbox) != 4:
        return False
    try:
        x, y, w, h = [float(x) for x in bbox]
    except (TypeError, ValueError):
        return False
    return w > 0 and h > 0


def selector_matches(element, selector, default_threshold):
    automation_id = selector.get("automation_id")
    if automation_id and element.get("automation_id") != automation_id:
        return False
    control_type = selector.get("type")
    if control_type and (element.get("type") or "").lower() != control_type.lower():
        return False
    text_contains = selector.get("text_contains")
    if text_contains and text_contains.lower() not in (element.get("text") or "").lower():
        return False
    source = selector.get("source")
    if source and (element.get("source") or "").lower() != source.lower():
        return False
    threshold = float(selector.get("confidence_threshold", default_threshold))
    return float(element.get("confidence", 0.0) or 0.0) >= threshold


def find_matches(elements, selector, default_threshold):
    return [el for el in elements if selector_matches(el, selector, default_threshold)]


def collect_preconditions(elements, profile):
    default_threshold = float(profile.get("confidence_threshold", 0.9))
    observed = []
    failures = []
    for precondition in profile.get("required_preconditions", []):
        matches = find_matches(elements, precondition, default_threshold)
        record = {
            "name": precondition.get("name", ""),
            "selector": public_selector(precondition),
            "matches": [element_summary(m) for m in matches],
        }
        observed.append(record)
        if precondition.get("required", True) and not matches:
            failures.append(record)
    return observed, failures


def collect_visible_text_preconditions(visible_text, profile):
    observed = []
    failures = []
    for precondition in profile.get("required_visible_text", []):
        text_contains = precondition.get("text_contains", "")
        matches = []
        for item in visible_text:
            text = item.get("text", "") or ""
            if text_contains.lower() in text.lower():
                matches.append(item)
        record = {
            "name": precondition.get("name", ""),
            "text_contains": text_contains,
            "matches": matches,
        }
        observed.append(record)
        if precondition.get("required", True) and not matches:
            failures.append(record)
    return observed, failures


def choose_target(elements, active_window, profile):
    default_threshold = float(profile.get("confidence_threshold", 0.9))
    selectors = profile.get("target_selectors", [])
    if not selectors:
        raise RunnerAbort("Profile does not define target_selectors.")

    selected_records = []
    for selector in selectors:
        matches = find_matches(elements, selector, default_threshold)
        selected_records.append({"selector": public_selector(selector), "matches": [element_summary(m) for m in matches]})
        if selector.get("required", True) and not matches:
            continue
        if len(matches) > 1 and not selector.get("allow_multiple", False):
            raise RunnerAbort(f"Ambiguous target selector '{selector.get('name', '')}' matched {len(matches)} elements.")
        if matches:
            target = sorted(matches, key=lambda el: float(el.get("confidence", 0.0) or 0.0), reverse=True)[0]
            bbox = target.get("bbox", [])
            if not valid_bbox(bbox):
                raise RunnerAbort("Target bbox is invalid.")
            if not is_within_bounds(bbox, active_window.get("bounds", [])):
                raise RunnerAbort("Target bbox is outside active_window.bounds.")
            if target.get("visible") is False:
                raise RunnerAbort("Target is not visible.")
            if target.get("enabled") is False:
                raise RunnerAbort("Target is not enabled.")
            return selector, target, selected_records

    raise RunnerAbort("No target selector matched exactly one valid element.")


def public_selector(selector):
    return {k: v for k, v in selector.items() if k not in {"reason", "expected_after_action"}}


def element_summary(element):
    return {
        "id": element.get("id", ""),
        "type": element.get("type", ""),
        "text": element.get("text", ""),
        "automation_id": element.get("automation_id", ""),
        "bbox": element.get("bbox", []),
        "enabled": element.get("enabled"),
        "visible": element.get("visible"),
        "confidence": element.get("confidence"),
        "source": element.get("source", ""),
    }


def bbox_center(bbox):
    x, y, w, h = [float(v) for v in bbox]
    return [int(round(x + (w / 2))), int(round(y + (h / 2)))]


def copy_screenshot_if_present(observe_payload, evidence_dir):
    source_path = observe_payload.get("screenshotPath") or observe_payload.get("path")
    if not source_path:
        return None
    source = Path(source_path)
    if not source.exists():
        return None
    target = evidence_dir / f"screenshot_before{source.suffix or '.png'}"
    shutil.copy2(source, target)
    return str(target)


def write_json(path, payload):
    with Path(path).open("w", encoding="utf-8") as f:
        json.dump(payload, f, indent=2, ensure_ascii=False)
        f.write("\n")


def write_steps(path, states):
    with Path(path).open("w", encoding="utf-8") as f:
        for state in states:
            f.write(json.dumps(state, ensure_ascii=False) + "\n")


def spawn_target(profile, spawn_override):
    spawn_path = spawn_override or profile.get("target", {}).get("spawn")
    if not spawn_path:
        return None
    spawn_args = profile.get("target", {}).get("spawn_args", [])
    command = [spawn_path, *spawn_args]
    return subprocess.Popen(command)


def ensure_target_visible(client, profile, spawn_override, evidence_dir):
    target = profile.get("target", {})
    if profile.get("ensure_visible", True) is False:
        return None

    args = {
        "processName": target.get("process", ""),
        "titleContains": target.get("title_contains", ""),
        "waitMs": int(float(target.get("wait_seconds", 2.0)) * 1000),
    }
    spawn_path = spawn_override or target.get("spawn")
    if spawn_path and Path(spawn_path).exists():
        args["path"] = spawn_path
    result = client.invoke("window.ensure_visible", args, timeout=max(5.0, args["waitMs"] / 1000 + 5.0))
    write_json(evidence_dir / "ensure_visible_payload.json", result)
    return result


def run_profile(exe_path, profile_path, mode, action_budget, spawn_override=None, frames_override=None, evidence_override=None):
    if mode == "live":
        raise RunnerAbort("Live mode is not authorized in D1. Run D2 with an explicit live runner after review.")
    if action_budget != 0 and mode != "live":
        raise RunnerAbort("D1 requires action_budget=0.")

    profile = load_profile(profile_path)
    evidence_dir = ensure_dir(evidence_override or profile.get("evidence_dir") or "evidence/d1_decisional")
    frames = int(frames_override or profile.get("observe_frames", 3))
    target = profile.get("target", {})

    spawned_process = None
    client = BridgeClient(exe_path)
    states = []
    started_utc = utc_now()
    try:
        spawned_process = spawn_target(profile, spawn_override)
        if spawned_process is not None:
            time.sleep(float(target.get("wait_seconds", 2.0)))

        ensure_payload = ensure_target_visible(client, profile, spawn_override, evidence_dir)
        observe_payload = client.invoke("observe", {"includeImage": False, "activeWindowOnly": True})
        screenshot_copy = copy_screenshot_if_present(observe_payload, evidence_dir)
        write_json(evidence_dir / "screenshot_before_payload.json", observe_payload)

        matching_state = None
        for _ in range(frames):
            state = client.invoke("desktop.perceive", {})
            states.append(state)
            active_window = state.get("active_window", {}) or {}
            if window_matches(active_window, target):
                matching_state = state
                break
            time.sleep(float(profile.get("frame_delay_seconds", 0.5)))

        if matching_state is None:
            last_window = (states[-1].get("active_window", {}) if states else {})
            raise RunnerAbort(f"Active window did not match profile target. last_active_window={last_window}")

        active_window = matching_state.get("active_window", {}) or {}
        ui_state = matching_state.get("state", {}) or {}
        if ui_state.get("modal") is True:
            raise RunnerAbort("Unexpected modal detected.")
        if ui_state.get("error_dialog") is True:
            raise RunnerAbort("Unexpected error dialog detected.")

        elements = matching_state.get("interactive_elements", []) or []
        preconditions, precondition_failures = collect_preconditions(elements, profile)
        if precondition_failures:
            raise RunnerAbort(f"Required preconditions failed: {precondition_failures}")
        visible_text_preconditions, visible_text_failures = collect_visible_text_preconditions(
            matching_state.get("visible_text", []) or [],
            profile,
        )
        if visible_text_failures:
            raise RunnerAbort(f"Required visible_text preconditions failed: {visible_text_failures}")

        decision = None
        selector_records = []
        if mode == "dry-run":
            selector, target_element, selector_records = choose_target(elements, active_window, profile)
            decision = {
                "action": selector.get("action", "invoke_or_click"),
                "target": element_summary(target_element),
                "center_coord_proposed": bbox_center(target_element.get("bbox", [])),
                "reason": selector.get("reason", profile.get("decision_reason", "")),
                "expected_after_action": selector.get("expected_after_action", profile.get("expected_after_action", [])),
                "will_execute": False,
            }

        result = {
            "phase": profile.get("phase", "D1"),
            "mode": "observe_only" if mode == "observe" else "dry_run_decisional",
            "profile": {
                "name": profile.get("name", ""),
                "path": profile.get("_profile_path", ""),
            },
            "started_utc": started_utc,
            "finished_utc": utc_now(),
            "action_budget": action_budget,
            "evidence": {
                "dir": str(evidence_dir.resolve()),
                "steps_jsonl": str((evidence_dir / "steps.jsonl").resolve()),
                "payload_before": str((evidence_dir / "payload_before.json").resolve()),
                "screenshot_before": screenshot_copy,
                "screenshot_before_payload": str((evidence_dir / "screenshot_before_payload.json").resolve()),
                "ensure_visible_payload": str((evidence_dir / "ensure_visible_payload.json").resolve()) if ensure_payload is not None else None,
            },
            "active_window": active_window,
            "latency_ms": matching_state.get("latency_ms", {}),
            "screen": matching_state.get("screen", {}),
            "preconditions": preconditions,
            "visible_text_preconditions": visible_text_preconditions,
            "target_selector_audit": selector_records,
            "stop_conditions": profile.get("stop_conditions", []),
            "decision": decision,
            "abort_checks_passed": True,
        }

        write_steps(evidence_dir / "steps.jsonl", states)
        write_json(evidence_dir / "payload_before.json", matching_state)
        write_json(evidence_dir / "decision_plan.json", result)
        print(json.dumps(result, indent=2, ensure_ascii=False))
        return 0
    except RunnerAbort as ex:
        failure = {
            "phase": profile.get("phase", "D1") if "profile" in locals() else "D1",
            "mode": mode,
            "started_utc": started_utc,
            "finished_utc": utc_now(),
            "abort_checks_passed": False,
            "error": str(ex),
            "states_collected": len(states),
        }
        if "evidence_dir" in locals():
            write_steps(evidence_dir / "steps.jsonl", states)
            write_json(evidence_dir / "decision_plan_failed.json", failure)
        print(json.dumps(failure, indent=2, ensure_ascii=False), file=sys.stderr)
        return 2
    finally:
        client.close()
        if spawned_process is not None and spawned_process.poll() is None:
            spawned_process.terminate()


def main():
    parser = argparse.ArgumentParser(description="Profile-driven Safe Desktop Runner for D1 dry-run decisions.")
    parser.add_argument("--exe", required=True, help="Path to WindowsComputerBridge.exe")
    parser.add_argument("--profile", required=True, help="Path to an application profile JSON")
    parser.add_argument("--mode", choices=["observe", "dry-run", "live"], default="dry-run")
    parser.add_argument("--action-budget", type=int, default=0)
    parser.add_argument("--spawn", help="Override target executable to spawn before observation")
    parser.add_argument("--frames", type=int, help="Override number of perception frames")
    parser.add_argument("--evidence-dir", help="Override evidence output directory")
    args = parser.parse_args()
    try:
        return run_profile(
            exe_path=args.exe,
            profile_path=args.profile,
            mode=args.mode,
            action_budget=args.action_budget,
            spawn_override=args.spawn,
            frames_override=args.frames,
            evidence_override=args.evidence_dir,
        )
    except RunnerAbort as ex:
        print(json.dumps({
            "phase": "D1",
            "mode": args.mode,
            "abort_checks_passed": False,
            "error": str(ex),
        }, indent=2), file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
