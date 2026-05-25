import argparse
import contextlib
import functools
import http.server
import json
import socket
import subprocess
import sys
import threading
import time
from pathlib import Path


class BridgeClient:
    def __init__(self, exe_path: str):
        self.process = subprocess.Popen(
            [exe_path],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            bufsize=1,
        )
        self.message_id = 0

    def invoke(self, tool_name: str, args: dict, timeout: float = 30.0) -> dict:
        self.message_id += 1
        request = {
            "jsonrpc": "2.0",
            "id": self.message_id,
            "method": "tools/call",
            "params": {"name": tool_name, "arguments": args},
        }
        assert self.process.stdin is not None
        assert self.process.stdout is not None
        self.process.stdin.write(json.dumps(request) + "\r\n")
        self.process.stdin.flush()

        deadline = time.time() + timeout
        while time.time() < deadline:
            line = self.process.stdout.readline()
            if not line:
                break
            try:
                response = json.loads(line)
            except json.JSONDecodeError:
                continue
            if response.get("id") != self.message_id:
                continue
            if "error" in response:
                return {"ok": False, "error": response["error"], "raw": response}
            content = response.get("result", {}).get("content", [])
            if content and content[0].get("type") == "text":
                return {"ok": True, "result": json.loads(content[0].get("text", "{}")), "raw": response}
            return {"ok": True, "result": response, "raw": response}
        return {"ok": False, "error": {"code": "timeout", "message": f"Timed out waiting for {tool_name}"}}

    def close(self) -> None:
        if self.process.poll() is None:
            self.process.terminate()
            try:
                self.process.wait(timeout=3)
            except subprocess.TimeoutExpired:
                self.process.kill()


def write_json(path: Path, payload: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(payload, indent=2, ensure_ascii=False), encoding="utf-8")


def free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


@contextlib.contextmanager
def static_server(root: Path):
    port = free_port()
    handler = functools.partial(http.server.SimpleHTTPRequestHandler, directory=str(root))
    server = http.server.ThreadingHTTPServer(("127.0.0.1", port), handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    try:
        yield port
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=3)


def browser_process_name(browser: str) -> str:
    return {
        "edge": "msedge",
        "chrome": "chrome",
        "brave": "brave",
        "firefox": "firefox",
    }.get(browser.lower(), browser.lower())


def run_notification_prompt_case(client: BridgeClient, evidence: Path, browser: str, page_url: str) -> dict:
    port = free_port()
    process_name = browser_process_name(browser)
    case_dir = evidence / f"browser_{browser}_notification_prompt"
    case_dir.mkdir(parents=True, exist_ok=True)

    start = client.invoke(
        "cdp_start_browser",
        {
            "browser": browser,
            "port": port,
            "url": page_url,
            "enableNativePrompts": True,
            "extraArgs": [
                "--disable-sync",
                "--disable-extensions",
                "--disable-save-password-bubble",
                "--disable-translate",
                "--disable-features=Translate,TranslateUI",
                "--window-size=1100,820",
            ],
        },
        timeout=30,
    )
    write_json(case_dir / "01_cdp_start_browser.json", start)
    if not start.get("ok"):
        return {"name": f"{browser}_notification_prompt", "installed": False, "passed": False, "blocked": True, "reason": "browser_start_failed", "start": start}
    browser_process_id = int(start.get("result", {}).get("processId", 0) or 0)

    time.sleep(2.0)
    focus = client.invoke("window.ensure_interactive", {"processName": process_name, "titleContains": "WCB E5", "waitMs": 8000}, timeout=15)
    write_json(case_dir / "02_focus.json", focus)

    before_scan = client.invoke("popup.scan", {"includeOcr": True, "includeScreenshot": True, "language": "eng+spa", "processName": process_name, "processId": browser_process_id, "ocrFullScreenFallback": True}, timeout=45)
    write_json(case_dir / "03_popup_scan_before_trigger.json", before_scan)

    pre_clean = client.invoke(
        "popup.auto_interact",
        {
            "includeOcr": True,
            "includeScreenshot": True,
            "language": "eng+spa",
            "processName": process_name,
            "processId": browser_process_id,
            "ocrScope": "both",
            "maxActions": 3,
            "abortOnUnknown": True,
            "waitAfterMs": 700,
        },
        timeout=60,
    )
    write_json(case_dir / "03b_popup_auto_interact_before_trigger.json", pre_clean)

    focus_after_pre_clean = client.invoke("window.ensure_interactive", {"processName": process_name, "titleContains": "WCB E5", "waitMs": 8000}, timeout=15)
    write_json(case_dir / "03c_focus_after_pre_clean.json", focus_after_pre_clean)

    click = client.invoke(
        "browser.click_selector",
        {
            "port": port,
            "targetUrlContains": "e5_notification_permission.html",
            "selector": "#ask",
            "waitAfterMs": 850,
            "abortOnUnknownPopup": False,
            "popupMaxActions": 3,
            "processName": process_name,
            "processId": browser_process_id,
            "language": "eng+spa",
        },
        timeout=30,
    )
    write_json(case_dir / "04_click_request_button.json", click)

    prompt_scan = client.invoke(
        "popup.scan",
        {"includeOcr": True, "includeScreenshot": True, "language": "eng+spa", "processName": process_name, "processId": browser_process_id, "ocrScope": "both", "ocrFullScreenFallback": True},
        timeout=60,
    )
    write_json(case_dir / "05_popup_scan_prompt.json", prompt_scan)

    action = client.invoke(
        "popup.auto_interact",
        {
            "includeOcr": True,
            "includeScreenshot": True,
            "language": "eng+spa",
            "processName": process_name,
            "processId": browser_process_id,
            "ocrScope": "both",
            "maxActions": 3,
            "abortOnUnknown": True,
            "waitAfterMs": 900,
        },
        timeout=60,
    )
    write_json(case_dir / "06_popup_auto_interact.json", action)

    after_scan = client.invoke(
        "popup.scan",
        {"includeOcr": True, "includeScreenshot": True, "language": "eng+spa", "processName": process_name, "processId": browser_process_id, "ocrScope": "both", "ocrFullScreenFallback": True},
        timeout=60,
    )
    write_json(case_dir / "07_popup_scan_after.json", after_scan)

    dom = client.invoke(
        "cdp_eval",
        {
            "port": port,
            "targetUrlContains": "e5_notification_permission.html",
            "expression": "(() => ({text: document.querySelector('#result')?.textContent || '', permission: Notification.permission}))()",
        },
        timeout=30,
    )
    write_json(case_dir / "08_dom_result.json", dom)

    # Close the browser window for this isolated profile.
    client.invoke("computer.action_batch", {"actions": [{"type": "computer.hotkey", "keys": "Alt+F4", "processName": process_name, "titleContains": "WCB E5"}]}, timeout=15)

    before_seen = before_scan.get("ok") and before_scan.get("result", {}).get("blockerCount", 0) >= 1
    prompt_seen = prompt_scan.get("ok") and prompt_scan.get("result", {}).get("blockerCount", 0) >= 1
    pre_actions = pre_clean.get("result", {}).get("actionsTaken", 0) if pre_clean.get("ok") else 0
    prompt_actions = action.get("result", {}).get("actionsTaken", 0) if action.get("ok") else 0
    action_ok = (pre_clean.get("ok") and pre_actions >= 1) or (action.get("ok") and prompt_actions >= 1)
    no_remaining_after_prompt_action = action.get("ok") and action.get("result", {}).get("remainingBlockingCount", 99) == 0
    after_scan_clear = after_scan.get("ok") and after_scan.get("result", {}).get("blockerCount", 99) == 0
    verify_removed = no_remaining_after_prompt_action and after_scan_clear
    dom_text = json.dumps(dom, ensure_ascii=False).lower()
    permission_denied = "denied" in dom_text or "default" in dom_text
    return {
        "name": f"{browser}_notification_prompt",
        "installed": True,
        "focus_ok": focus.get("ok", False),
        "focus_after_pre_clean_ok": focus_after_pre_clean.get("ok", False),
        "click_ok": click.get("ok", False),
        "real_popup_seen": bool(before_seen or prompt_seen),
        "prompt_seen_after_trigger": bool(prompt_seen),
        "pre_clean_actions": pre_actions,
        "prompt_actions": prompt_actions,
        "action_ok": bool(action_ok),
        "verify_removed": bool(verify_removed),
        "permission_denied_or_default": bool(permission_denied),
        "passed": bool(focus.get("ok") and focus_after_pre_clean.get("ok") and click.get("ok") and (before_seen or prompt_seen) and action_ok and verify_removed and permission_denied),
        "case_dir": str(case_dir),
    }


def main() -> int:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")

    parser = argparse.ArgumentParser(description="E5 real browser/system popup gauntlet for WindowsComputerBridge.")
    parser.add_argument("--exe", required=True)
    parser.add_argument("--evidence", required=True)
    parser.add_argument("--browsers", default="edge,chrome")
    parser.add_argument("--page-root", default=str(Path(__file__).resolve().parents[1] / "test_pages"))
    args = parser.parse_args()

    evidence = Path(args.evidence)
    evidence.mkdir(parents=True, exist_ok=True)
    client = BridgeClient(args.exe)
    results = []
    try:
        with static_server(Path(args.page_root)) as http_port:
            page_url = f"http://127.0.0.1:{http_port}/e5_notification_permission.html"
            write_json(evidence / "http_server.json", {"pageRoot": args.page_root, "url": page_url})
            session = client.invoke(
                "autonomy.start_session",
                {
                    "sessionId": "e5_real_browser_system_popup_gauntlet",
                    "allowedProcesses": ["msedge", "chrome", "brave", "firefox"],
                    "allowedActions": ["popup.interact", "popup.auto_interact", "browser.click_selector", "computer.hotkey", "hotkey"],
                    "actionBudget": 40,
                    "timeBudgetMinutes": 15,
                    "evidenceDir": str(evidence),
                },
            )
            write_json(evidence / "autonomy_session.json", session)
            for browser in [item.strip() for item in args.browsers.split(",") if item.strip()]:
                results.append(run_notification_prompt_case(client, evidence, browser, page_url))
            client.invoke("autonomy.stop_session", {})
    finally:
        client.close()

    report = {
        "status": "passed" if all(item.get("passed") for item in results) else "failed",
        "phase": "E5A",
        "description": "Real browser notification permission prompt detection and policy interaction.",
        "results": results,
        "evidence_dir": str(evidence),
    }
    write_json(evidence / "final_report.json", report)
    print(json.dumps(report, indent=2, ensure_ascii=False))
    return 0 if report["status"] == "passed" else 1


if __name__ == "__main__":
    sys.exit(main())
