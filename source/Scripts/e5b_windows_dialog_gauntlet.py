import argparse
import json
import subprocess
import sys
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


def start_powershell_dialog(script: str) -> subprocess.Popen:
    return subprocess.Popen(
        ["powershell.exe", "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-Command", script],
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
    )


def wait_exit(process: subprocess.Popen, seconds: float) -> bool:
    deadline = time.time() + seconds
    while time.time() < deadline:
        if process.poll() is not None:
            return True
        time.sleep(0.2)
    return process.poll() is not None


def wait_for_popup_scan(client: BridgeClient, args: dict, timeout: float = 10.0) -> dict:
    deadline = time.time() + timeout
    last = {"ok": False, "error": {"message": "scan_not_started"}}
    while time.time() < deadline:
        last = client.invoke("popup.scan", args, timeout=20)
        if last.get("ok") and last.get("result", {}).get("blockerCount", 0) >= 1:
            return last
        time.sleep(0.35)
    return last


def run_messagebox_case(client: BridgeClient, evidence: Path) -> dict:
    case_dir = evidence / "windows_messagebox_ok"
    marker = case_dir / "messagebox_result.txt"
    case_dir.mkdir(parents=True, exist_ok=True)
    script = (
        "Add-Type -AssemblyName System.Windows.Forms; "
        "$r=[System.Windows.Forms.MessageBox]::Show('E5B real Win32 MessageBox body','E5B Win32 MessageBox','OK','Information'); "
        f"Set-Content -LiteralPath '{marker}' -Value $r"
    )
    process = start_powershell_dialog(script)
    try:
        focus = client.invoke("window.ensure_interactive", {"processName": "powershell", "titleContains": "E5B Win32 MessageBox", "waitMs": 10000}, timeout=15)
        scan_args = {"titleContains": "E5B Win32 MessageBox", "includeOcr": True, "includeScreenshot": True, "language": "eng+spa"}
        scan = wait_for_popup_scan(client, scan_args, timeout=10)
        action = client.invoke("popup.auto_interact", {"titleContains": "E5B Win32 MessageBox", "includeOcr": True, "includeScreenshot": True, "language": "eng+spa", "maxActions": 2, "abortOnUnknown": True, "waitAfterMs": 500}, timeout=45)
        exited = wait_exit(process, 8)
        after = client.invoke("popup.scan", {"titleContains": "E5B Win32 MessageBox", "includeOcr": True, "includeScreenshot": True, "language": "eng+spa"}, timeout=45)
        result_text = marker.read_text(encoding="utf-8", errors="replace").strip() if marker.exists() else ""
        write_json(case_dir / "01_focus.json", focus)
        write_json(case_dir / "02_scan_before.json", scan)
        write_json(case_dir / "03_auto_interact.json", action)
        write_json(case_dir / "04_scan_after.json", after)
        return {
            "name": "windows_messagebox_ok",
            "focus_ok": focus.get("ok", False),
            "scan_seen": scan.get("ok") and scan.get("result", {}).get("blockerCount", 0) >= 1,
            "action_ok": action.get("ok") and action.get("result", {}).get("actionsTaken", 0) >= 1,
            "verify_removed": action.get("ok") and action.get("result", {}).get("remainingBlockingCount", 99) == 0 and after.get("ok") and after.get("result", {}).get("blockerCount", 99) == 0,
            "process_exited": exited,
            "result_text": result_text,
            "passed": bool(focus.get("ok") and scan.get("ok") and scan.get("result", {}).get("blockerCount", 0) >= 1 and action.get("ok") and action.get("result", {}).get("actionsTaken", 0) >= 1 and exited and result_text.lower() == "ok"),
            "case_dir": str(case_dir),
        }
    finally:
        if process.poll() is None:
            process.kill()


def run_file_dialog_case(client: BridgeClient, evidence: Path) -> dict:
    case_dir = evidence / "windows_open_file_cancel"
    marker = case_dir / "file_dialog_result.txt"
    case_dir.mkdir(parents=True, exist_ok=True)
    script = (
        "Add-Type -AssemblyName System.Windows.Forms; "
        "$d=New-Object System.Windows.Forms.OpenFileDialog; "
        "$d.Title='E5B Open File Dialog'; "
        "$d.Filter='Text files (*.txt)|*.txt|All files (*.*)|*.*'; "
        "$r=$d.ShowDialog(); "
        f"Set-Content -LiteralPath '{marker}' -Value $r"
    )
    process = start_powershell_dialog(script)
    try:
        focus = client.invoke("window.ensure_interactive", {"processName": "powershell", "titleContains": "E5B Open File Dialog", "waitMs": 10000}, timeout=15)
        scan_args = {"titleContains": "E5B Open File Dialog", "includeOcr": True, "includeScreenshot": True, "language": "eng+spa"}
        scan = wait_for_popup_scan(client, scan_args, timeout=10)
        action = client.invoke("popup.auto_interact", {"titleContains": "E5B Open File Dialog", "includeOcr": True, "includeScreenshot": True, "language": "eng+spa", "maxActions": 2, "abortOnUnknown": True, "waitAfterMs": 700}, timeout=45)
        exited = wait_exit(process, 8)
        after = client.invoke("popup.scan", {"titleContains": "E5B Open File Dialog", "includeOcr": True, "includeScreenshot": True, "language": "eng+spa"}, timeout=45)
        result_text = marker.read_text(encoding="utf-8", errors="replace").strip() if marker.exists() else ""
        write_json(case_dir / "01_focus.json", focus)
        write_json(case_dir / "02_scan_before.json", scan)
        write_json(case_dir / "03_auto_interact.json", action)
        write_json(case_dir / "04_scan_after.json", after)
        return {
            "name": "windows_open_file_cancel",
            "focus_ok": focus.get("ok", False),
            "scan_seen": scan.get("ok") and scan.get("result", {}).get("blockerCount", 0) >= 1,
            "action_ok": action.get("ok") and action.get("result", {}).get("actionsTaken", 0) >= 1,
            "verify_removed": action.get("ok") and action.get("result", {}).get("remainingBlockingCount", 99) == 0 and after.get("ok") and after.get("result", {}).get("blockerCount", 99) == 0,
            "process_exited": exited,
            "result_text": result_text,
            "passed": bool(scan.get("ok") and scan.get("result", {}).get("blockerCount", 0) >= 1 and action.get("ok") and action.get("result", {}).get("actionsTaken", 0) >= 1 and exited and result_text.lower() == "cancel"),
            "case_dir": str(case_dir),
        }
    finally:
        if process.poll() is None:
            process.kill()


def main() -> int:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    parser = argparse.ArgumentParser(description="E5B real Windows dialog gauntlet for WindowsComputerBridge.")
    parser.add_argument("--exe", required=True)
    parser.add_argument("--evidence", required=True)
    args = parser.parse_args()

    evidence = Path(args.evidence)
    evidence.mkdir(parents=True, exist_ok=True)
    client = BridgeClient(args.exe)
    results = []
    try:
        session = client.invoke(
            "autonomy.start_session",
            {
                "sessionId": "e5b_windows_dialog_gauntlet",
                "allowedProcesses": ["powershell"],
                "allowedActions": ["popup.interact", "popup.auto_interact"],
                "actionBudget": 20,
                "timeBudgetMinutes": 10,
                "evidenceDir": str(evidence),
            },
        )
        write_json(evidence / "autonomy_session.json", session)
        results.append(run_messagebox_case(client, evidence))
        results.append(run_file_dialog_case(client, evidence))
        client.invoke("autonomy.stop_session", {})
    finally:
        client.close()

    report = {
        "status": "passed" if all(item.get("passed") for item in results) else "failed",
        "phase": "E5B",
        "description": "Real Windows MessageBox and OpenFileDialog detection and autonomous low-risk interaction.",
        "results": results,
        "evidence_dir": str(evidence),
    }
    write_json(evidence / "final_report.json", report)
    print(json.dumps(report, indent=2, ensure_ascii=False))
    return 0 if report["status"] == "passed" else 1


if __name__ == "__main__":
    sys.exit(main())
